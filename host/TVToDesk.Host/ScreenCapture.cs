using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TVToDesk.Host;

/// <summary>
/// Captures the primary desktop with GDI (BitBlt), downscales with GDI StretchBlt and
/// encodes JPEG. Bitmaps, GDI handles and the output stream are reused between frames
/// to avoid large-object-heap churn at 20-30 fps.
/// </summary>
internal sealed class ScreenCapture : IDisposable
{
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const uint SrcCopy = 0x00CC0020;
    private const uint DiNormal = 0x0003;
    private const int CursorShowing = 0x0001;
    private const int Halftone = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int CbSize;
        public int Flags;
        public IntPtr HCursor;
        public Point PtScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool FIcon;
        public int XHotspot;
        public int YHotspot;
        public IntPtr HbmMask;
        public IntPtr HbmColor;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo pci);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, out IconInfo pii);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cx, int cy, uint step, IntPtr hbrFlicker, uint flags);
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool BitBlt(IntPtr hdcDest, int x, int y, int w, int h, IntPtr hdcSrc, int sx, int sy, uint rop);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, out Point lppt);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);

    private static readonly ImageCodecInfo? JpegCodec =
        Array.Find(ImageCodecInfo.GetImageEncoders(), c => c.FormatID == ImageFormat.Jpeg.Guid);

    private readonly object _gate = new();
    private readonly MemoryStream _jpegStream = new(256 * 1024);
    private Bitmap? _fullBitmap;
    private Graphics? _fullGraphics;
    private Bitmap? _scaledBitmap;
    private Graphics? _scaledGraphics;
    private int _fullW, _fullH, _scaledW, _scaledH;
    private bool _disposed;

    public static int PrimaryWidth => Math.Max(1, GetSystemMetrics(SmCxScreen));
    public static int PrimaryHeight => Math.Max(1, GetSystemMetrics(SmCyScreen));

    public static void EnableDpiAwareness()
    {
        try
        {
            if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware();
        }
        catch
        {
            try { SetProcessDPIAware(); } catch { /* ignore */ }
        }
    }

    /// <summary>Captures the primary screen and returns a JPEG that fits within maxWidth x maxHeight.</summary>
    public byte[]? CaptureJpeg(int maxWidth, int maxHeight, int quality, bool drawCursor)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            int width = PrimaryWidth, height = PrimaryHeight;
            if (width < 2 || height < 2) return null;

            double scale = Math.Min(1.0, Math.Min((double)maxWidth / width, (double)maxHeight / height));
            int dstW = Math.Max(2, (int)Math.Round(width * scale));
            int dstH = Math.Max(2, (int)Math.Round(height * scale));
            bool needScale = dstW != width || dstH != height;

            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) throw new Win32Exception("GetDC failed");
            try
            {
                EnsureFull(width, height);
                IntPtr fullDc = _fullGraphics!.GetHdc();
                try
                {
                    if (!BitBlt(fullDc, 0, 0, width, height, screenDc, 0, 0, SrcCopy))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "BitBlt failed");
                    if (drawCursor) DrawCursor(fullDc, width, height);
                    if (needScale)
                    {
                        EnsureScaled(dstW, dstH);
                        IntPtr scaledDc = _scaledGraphics!.GetHdc();
                        try
                        {
                            SetStretchBltMode(scaledDc, Halftone);
                            SetBrushOrgEx(scaledDc, 0, 0, out _);
                            if (!StretchBlt(scaledDc, 0, 0, dstW, dstH, fullDc, 0, 0, width, height, SrcCopy))
                                throw new Win32Exception(Marshal.GetLastWin32Error(), "StretchBlt failed");
                        }
                        finally
                        {
                            _scaledGraphics.ReleaseHdc(scaledDc);
                        }
                    }
                }
                finally
                {
                    _fullGraphics.ReleaseHdc(fullDc);
                }

                Bitmap output = needScale ? _scaledBitmap! : _fullBitmap!;

                using var encoderParams = new EncoderParameters(1);
                encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Clamp(quality, 20, 95));
                _jpegStream.SetLength(0);
                _jpegStream.Position = 0;
                output.Save(_jpegStream, JpegCodec!, encoderParams);
                return _jpegStream.ToArray();
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }

    private void EnsureFull(int width, int height)
    {
        if (_fullBitmap != null && _fullW == width && _fullH == height) return;
        _fullGraphics?.Dispose();
        _fullBitmap?.Dispose();
        _fullBitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        _fullGraphics = Graphics.FromImage(_fullBitmap);
        _fullW = width;
        _fullH = height;
    }

    private void EnsureScaled(int width, int height)
    {
        if (_scaledBitmap != null && _scaledW == width && _scaledH == height) return;
        _scaledGraphics?.Dispose();
        _scaledBitmap?.Dispose();
        _scaledBitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        _scaledGraphics = Graphics.FromImage(_scaledBitmap);
        _scaledW = width;
        _scaledH = height;
    }

    private static void DrawCursor(IntPtr hdc, int width, int height)
    {
        try
        {
            var ci = new CursorInfo { CbSize = Marshal.SizeOf<CursorInfo>() };
            if (!GetCursorInfo(ref ci) || (ci.Flags & CursorShowing) == 0 || ci.HCursor == IntPtr.Zero) return;
            int x = ci.PtScreenPos.X, y = ci.PtScreenPos.Y;
            if (x < -64 || y < -64 || x > width + 64 || y > height + 64) return;
            if (!GetIconInfo(ci.HCursor, out IconInfo ii)) return;
            try
            {
                DrawIconEx(hdc, x - ii.XHotspot, y - ii.YHotspot, ci.HCursor, 0, 0, 0, IntPtr.Zero, DiNormal);
            }
            finally
            {
                if (ii.HbmMask != IntPtr.Zero) DeleteObject(ii.HbmMask);
                if (ii.HbmColor != IntPtr.Zero) DeleteObject(ii.HbmColor);
            }
        }
        catch
        {
            // Cursor rendering is best-effort; never fail a frame because of it.
        }
    }

    /// <summary>
    /// Returns the primary-screen cursor position normalized to 0..1 and whether the cursor
    /// is currently shown. Used by sessions in local-cursor mode to stream the real Windows
    /// cursor position to the TV (the cursor is not baked into the video frames there).
    /// </summary>
    public static bool TryGetCursorState(out double nx, out double ny, out bool visible)
    {
        nx = 0;
        ny = 0;
        visible = false;
        try
        {
            var ci = new CursorInfo { CbSize = Marshal.SizeOf<CursorInfo>() };
            if (!GetCursorInfo(ref ci)) return false;
            int width = PrimaryWidth, height = PrimaryHeight;
            nx = Math.Clamp(ci.PtScreenPos.X / (double)width, 0.0, 1.0);
            ny = Math.Clamp(ci.PtScreenPos.Y / (double)height, 0.0, 1.0);
            visible = (ci.Flags & CursorShowing) != 0 && ci.HCursor != IntPtr.Zero;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _fullGraphics?.Dispose(); } catch { /* ignore */ }
            try { _fullBitmap?.Dispose(); } catch { /* ignore */ }
            try { _scaledGraphics?.Dispose(); } catch { /* ignore */ }
            try { _scaledBitmap?.Dispose(); } catch { /* ignore */ }
            try { _jpegStream.Dispose(); } catch { /* ignore */ }
        }
    }
}

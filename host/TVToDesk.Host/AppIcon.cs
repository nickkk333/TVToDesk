using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TVToDesk.Host;

/// <summary>Draws the tray / window icon at runtime so no external image file is needed.</summary>
internal static class AppIcon
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon Create(bool connected, int size = 64)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            float pad = size * 0.04f;
            using (var bgPath = RoundedRect(new RectangleF(pad, pad, size - 2 * pad, size - 2 * pad), size * 0.22f))
            using (var bg = new SolidBrush(Color.FromArgb(0x1D, 0x4E, 0xD8)))
                g.FillPath(bg, bgPath);

            // Monitor screen.
            float sx = size * 0.19f, sy = size * 0.23f, sw = size * 0.62f, sh = size * 0.40f;
            using (var screen = new SolidBrush(Color.White))
                FillRounded(g, screen, new RectangleF(sx, sy, sw, sh), size * 0.05f);

            // Play triangle inside the screen.
            using (var tri = new SolidBrush(Color.FromArgb(0x1D, 0x4E, 0xD8)))
            {
                var pts = new[]
                {
                    new PointF(size * 0.42f, size * 0.33f),
                    new PointF(size * 0.42f, size * 0.53f),
                    new PointF(size * 0.59f, size * 0.43f),
                };
                g.FillPolygon(tri, pts);
            }

            // Monitor stand.
            using (var stand = new SolidBrush(Color.White))
            {
                g.FillRectangle(stand, size * 0.45f, size * 0.62f, size * 0.10f, size * 0.08f);
                FillRounded(g, stand, new RectangleF(size * 0.31f, size * 0.69f, size * 0.38f, size * 0.065f), size * 0.03f);
            }

            // Small status dot: green when a TV is connected, soft amber when idle.
            float dx = size * 0.66f, dy = size * 0.66f, ds = size * 0.26f;
            using (var ring = new SolidBrush(Color.White))
                g.FillEllipse(ring, dx - size * 0.025f, dy - size * 0.025f, ds + size * 0.05f, ds + size * 0.05f);
            using (var dot = new SolidBrush(connected ? Color.FromArgb(0x22, 0xC5, 0x5E) : Color.FromArgb(0xF5, 0x9E, 0x0B)))
                g.FillEllipse(dot, dx, dy, ds, ds);
        }

        IntPtr handle = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void FillRounded(Graphics g, Brush brush, RectangleF r, float radius)
    {
        using var path = RoundedRect(r, radius);
        g.FillPath(brush, path);
    }
}

using System.Runtime.InteropServices;

namespace TVToDesk.Host;

/// <summary>Injects mouse, keyboard and Unicode text input through SendInput.</summary>
internal sealed class InputInjector
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint MouseMove = 0x0001;
    private const int MouseLeftDown = 0x0002;
    private const int MouseLeftUp = 0x0004;
    private const int MouseRightDown = 0x0008;
    private const int MouseRightUp = 0x0010;
    private const int MouseMiddleDown = 0x0020;
    private const int MouseMiddleUp = 0x0040;
    private const int MouseXDown = 0x0080;
    private const int MouseXUp = 0x0100;
    private const uint MouseWheelFlag = 0x0800;
    private const uint MouseHWheelFlag = 0x01000;
    private const uint MouseAbsolute = 0x8000;

    private const uint KeyExtended = 0x0001;
    private const uint KeyUp = 0x0002;
    private const uint KeyUnicode = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx, Dy;
        public uint MouseData, Flags, Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk, Scan;
        public uint Flags, Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mi;
        [FieldOffset(0)] public KeyboardInput Ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    private static readonly int InputSize = Marshal.SizeOf<Input>();
    private static readonly int MouseInputSize = Marshal.SizeOf<MouseInput>();
    private static readonly int KeyInputSize = Marshal.SizeOf<KeyboardInput>();

    private readonly object _gate = new();
    private readonly HashSet<int> _keysDown = new();
    private int _buttonsDown;
    private long _lastSendFailureTicks;

    // Button flags matching the client protocol: left, right, middle, x1, x2.
    private const int BtnLeft = 1, BtnRight = 2, BtnMiddle = 4, BtnX1 = 8, BtnX2 = 16;

    public InputInjector()
    {
        if (IntPtr.Size == 8 && (InputSize != 40 || MouseInputSize != 32 || KeyInputSize != 24))
            Log.Warn($"InputInjector: unexpected struct sizes INPUT={InputSize} MOUSEINPUT={MouseInputSize} KEYBDINPUT={KeyInputSize}");
    }

    public void MouseMoveAbsolute(double nx, double ny)
    {
        nx = double.IsFinite(nx) ? Math.Clamp(nx, 0.0, 1.0) : 0.0;
        ny = double.IsFinite(ny) ? Math.Clamp(ny, 0.0, 1.0) : 0.0;
        var input = new Input
        {
            Type = InputMouse,
            U = new InputUnion
            {
                Mi = new MouseInput
                {
                    Dx = (int)Math.Round(nx * 65535.0),
                    Dy = (int)Math.Round(ny * 65535.0),
                    Flags = MouseMove | MouseAbsolute,
                },
            },
        };
        lock (_gate) SendRaw(new[] { input });
    }

    public void MouseMoveRelative(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        var input = new Input
        {
            Type = InputMouse,
            U = new InputUnion { Mi = new MouseInput { Dx = dx, Dy = dy, Flags = MouseMove } },
        };
        lock (_gate) SendRaw(new[] { input });
    }

    public void MouseButton(string button, bool down)
    {
        int bit, downFlag, upFlag;
        uint data = 0;
        switch (button.ToLowerInvariant())
        {
            case "left": bit = BtnLeft; downFlag = MouseLeftDown; upFlag = MouseLeftUp; break;
            case "right": bit = BtnRight; downFlag = MouseRightDown; upFlag = MouseRightUp; break;
            case "middle": bit = BtnMiddle; downFlag = MouseMiddleDown; upFlag = MouseMiddleUp; break;
            case "x1": bit = BtnX1; downFlag = MouseXDown; upFlag = MouseXUp; data = 1; break;
            case "x2": bit = BtnX2; downFlag = MouseXDown; upFlag = MouseXUp; data = 2; break;
            default: return;
        }

        var input = new Input
        {
            Type = InputMouse,
            U = new InputUnion { Mi = new MouseInput { MouseData = data, Flags = (uint)(down ? downFlag : upFlag) } },
        };
        lock (_gate)
        {
            if (down) _buttonsDown |= bit; else _buttonsDown &= ~bit;
            SendRaw(new[] { input });
        }
    }

    public void MouseWheel(int delta, bool horizontal)
    {
        if (delta == 0) return;
        var input = new Input
        {
            Type = InputMouse,
            U = new InputUnion
            {
                Mi = new MouseInput { MouseData = unchecked((uint)delta), Flags = horizontal ? MouseHWheelFlag : MouseWheelFlag },
            },
        };
        lock (_gate) SendRaw(new[] { input });
    }

    public void Key(int vk, bool down)
    {
        if (vk <= 0 || vk > 254) return;
        lock (_gate)
        {
            if (down) _keysDown.Add(vk); else _keysDown.Remove(vk);
            SendRaw(new[] { BuildVkInput(vk, down) });
        }
    }

    /// <summary>Types arbitrary Unicode text via KEYEVENTF_UNICODE (works for Chinese etc.).</summary>
    public void SendText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var batch = new List<Input>(128);
        foreach (char c in text)
        {
            if (c == '\r') continue;
            if (c == '\n')
            {
                batch.Add(BuildVkInput(0x0D, true));
                batch.Add(BuildVkInput(0x0D, false));
            }
            else if (c == '\t')
            {
                batch.Add(BuildVkInput(0x09, true));
                batch.Add(BuildVkInput(0x09, false));
            }
            else if (c != '\0')
            {
                batch.Add(BuildUnicodeInput(c, true));
                batch.Add(BuildUnicodeInput(c, false));
            }

            if (batch.Count >= 128)
            {
                lock (_gate) SendRaw(batch.ToArray());
                batch.Clear();
            }
        }
        if (batch.Count > 0)
        {
            lock (_gate) SendRaw(batch.ToArray());
        }
    }

    /// <summary>Releases every key/button still held, so nothing stays stuck after a disconnect.</summary>
    public void ReleaseAll()
    {
        lock (_gate)
        {
            var batch = new List<Input>();
            int buttons = _buttonsDown;
            if ((buttons & BtnLeft) != 0) batch.Add(MouseButtonInput(MouseLeftUp, 0));
            if ((buttons & BtnRight) != 0) batch.Add(MouseButtonInput(MouseRightUp, 0));
            if ((buttons & BtnMiddle) != 0) batch.Add(MouseButtonInput(MouseMiddleUp, 0));
            if ((buttons & BtnX1) != 0) batch.Add(MouseButtonInput(MouseXUp, 1));
            if ((buttons & BtnX2) != 0) batch.Add(MouseButtonInput(MouseXUp, 2));
            _buttonsDown = 0;

            foreach (int vk in _keysDown) batch.Add(BuildVkInput(vk, false));
            _keysDown.Clear();
            if (batch.Count > 0) SendRaw(batch.ToArray());
        }
    }

    private static Input MouseButtonInput(int flags, uint data) =>
        new()
        {
            Type = InputMouse,
            U = new InputUnion { Mi = new MouseInput { Flags = (uint)flags, MouseData = data } },
        };

    private static Input BuildVkInput(int vk, bool down)
    {
        ushort scan = (ushort)MapVirtualKey((uint)vk, 0);
        uint flags = IsExtendedKey(vk) ? KeyExtended : 0;
        if (!down) flags |= KeyUp;
        return new Input
        {
            Type = InputKeyboard,
            U = new InputUnion { Ki = new KeyboardInput { Vk = (ushort)vk, Scan = scan, Flags = flags } },
        };
    }

    private static Input BuildUnicodeInput(char c, bool down) =>
        new()
        {
            Type = InputKeyboard,
            U = new InputUnion
            {
                Ki = new KeyboardInput { Vk = 0, Scan = c, Flags = KeyUnicode | (down ? 0 : KeyUp) },
            },
        };

    private static bool IsExtendedKey(int vk) => vk switch
    {
        0x03 or 0x13 or 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2C or 0x2D or 0x2E => true,
        0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0xA3 or 0xA5 => true,
        0xB0 or 0xB1 or 0xB2 or 0xB3 => true,
        _ => false,
    };

    private void SendRaw(Input[] inputs)
    {
        if (inputs.Length == 0) return;
        uint sent;
        try
        {
            sent = SendInput((uint)inputs.Length, inputs, InputSize);
        }
        catch (Exception ex)
        {
            LogSendFailure("SendInput exception: " + ex.Message);
            return;
        }
        if (sent != inputs.Length)
            LogSendFailure($"SendInput sent {sent}/{inputs.Length} events (desktop may be locked or on the secure desktop)");
    }

    private void LogSendFailure(string message)
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref _lastSendFailureTicks);
        if (now - last < 5000) return;
        if (Interlocked.CompareExchange(ref _lastSendFailureTicks, now, last) == last)
            Log.Warn(message);
    }
}

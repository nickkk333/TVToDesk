using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TVToDesk.Host;

internal sealed record HostStatusSnapshot(
    bool Connected,
    string StatusText,
    string PinText,
    bool PinRequired,
    string Name,
    string Addresses,
    string Ports,
    string Audio,
    string ConfigPath,
    string LogPath);

/// <summary>
/// Small status / pairing-code window. Closing or minimizing hides it back to the tray.
/// Layout is authored in 96-DPI units and scaled manually by the system DPI so it stays
/// crisp and correctly proportioned on 125%–200% displays (point-sized fonts already scale).
/// </summary>
internal sealed class StatusForm : Form
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    private readonly TrayApplicationContext _tray;
    private readonly List<Font> _fonts = new();
    private readonly ToolTip _toolTip = new();
    private readonly Icon _formIcon;
    private readonly Bitmap _iconBitmapIdle;
    private readonly Bitmap _iconBitmapActive;
    private readonly PictureBox _iconBox;
    private readonly Font _pinFontBig;
    private readonly Font _pinFontSmall;
    private readonly float _scale;

    private readonly Label _statusDot;
    private readonly Label _statusValue;
    private readonly Label _pinValue;
    private readonly Label _pinHint;
    private readonly Label _nameValue;
    private readonly Label _ipValue;
    private readonly Label _portValue;
    private readonly Label _audioValue;
    private readonly Label _configValue;
    private readonly Label _logValue;

    private bool _allowClose;

    public StatusForm(TrayApplicationContext tray, Icon idleIcon, Icon activeIcon)
    {
        _tray = tray;
        _scale = DetectScale();
        _formIcon = (Icon)idleIcon.Clone();
        _iconBitmapIdle = idleIcon.ToBitmap();
        _iconBitmapActive = activeIcon.ToBitmap();

        Text = "TVToDesk Host " + HostServer.Version;
        Icon = _formIcon;
        AutoScaleMode = AutoScaleMode.None;
        Font = MakeFont("Microsoft YaHei UI", 9.5f);
        BackColor = Color.FromArgb(0xF1, 0xF5, 0xF9);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(Px(540), Px(636));

        _pinFontBig = MakeFont("Segoe UI", 36f, FontStyle.Bold);
        _pinFontSmall = MakeFont("Microsoft YaHei UI", 22f, FontStyle.Bold);

        // ---------------------------------------------------------------- header
        var header = new Panel { Bounds = R(0, 0, 540, 86), BackColor = Color.FromArgb(0x1E, 0x40, 0xAF) };
        Controls.Add(header);
        header.Controls.Add(new Label
        {
            Text = "TVToDesk Host",
            Font = MakeFont("Segoe UI", 19f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Location = Pt(22, 12),
        });
        header.Controls.Add(new Label
        {
            Text = "Windows 电脑端 · 局域网远程桌面",
            Font = MakeFont("Microsoft YaHei UI", 9.5f),
            ForeColor = Color.FromArgb(0xDB, 0xEA, 0xFE),
            AutoSize = true,
            Location = Pt(25, 52),
        });
        header.Controls.Add(new Label
        {
            Text = "v" + HostServer.Version,
            Font = MakeFont("Segoe UI", 10f),
            ForeColor = Color.FromArgb(0xBF, 0xDB, 0xFE),
            AutoSize = true,
            Location = Pt(420, 24),
        });
        _iconBox = new PictureBox
        {
            Image = _iconBitmapIdle,
            SizeMode = PictureBoxSizeMode.Zoom,
            Bounds = R(470, 19, 48, 48),
            BackColor = Color.Transparent,
        };
        header.Controls.Add(_iconBox);

        // ---------------------------------------------------------------- status card
        var statusCard = new Panel { Bounds = R(20, 102, 500, 78), BackColor = Color.White };
        Controls.Add(statusCard);
        _statusDot = new Label
        {
            Text = "●",
            Font = MakeFont("Segoe UI", 16f),
            ForeColor = Color.FromArgb(0xF5, 0x9E, 0x0B),
            AutoSize = true,
            Location = Pt(14, 20),
        };
        statusCard.Controls.Add(_statusDot);
        statusCard.Controls.Add(new Label
        {
            Text = "运行状态",
            Font = MakeFont("Microsoft YaHei UI", 9f),
            ForeColor = Color.FromArgb(0x64, 0x74, 0x8B),
            AutoSize = true,
            Location = Pt(46, 12),
        });
        _statusValue = new Label
        {
            Text = "运行中 · 等待电视连接",
            Font = MakeFont("Microsoft YaHei UI", 12.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(0x0F, 0x17, 0x2A),
            AutoSize = true,
            Location = Pt(46, 36),
        };
        statusCard.Controls.Add(_statusValue);

        // ---------------------------------------------------------------- pairing code card
        var pinCard = new Panel { Bounds = R(20, 190, 500, 148), BackColor = Color.FromArgb(0xEF, 0xF6, 0xFF) };
        Controls.Add(pinCard);
        pinCard.Controls.Add(new Label
        {
            Text = "配对码",
            Font = MakeFont("Microsoft YaHei UI", 9f),
            ForeColor = Color.FromArgb(0x47, 0x55, 0x69),
            AutoSize = true,
            Location = Pt(16, 12),
        });
        _pinValue = new Label
        {
            Text = "----",
            Font = _pinFontBig,
            ForeColor = Color.FromArgb(0x1D, 0x4E, 0xD8),
            AutoSize = true,
            Location = Pt(14, 24),
        };
        pinCard.Controls.Add(_pinValue);
        _pinHint = new Label
        {
            Text = "电视首次连接时输入此配对码；输入一次后会记住。",
            Font = MakeFont("Microsoft YaHei UI", 9f),
            ForeColor = Color.FromArgb(0x64, 0x74, 0x8B),
            AutoSize = true,
            Location = Pt(16, 117),
        };
        pinCard.Controls.Add(_pinHint);

        // ---------------------------------------------------------------- details card
        var detailsCard = new Panel { Bounds = R(20, 348, 500, 178), BackColor = Color.White };
        Controls.Add(detailsCard);
        string[] captions = { "电脑名称", "本机地址", "监听端口", "声音采集", "配置文件", "运行日志" };
        Label[] values = new Label[captions.Length];
        for (int i = 0; i < captions.Length; i++)
        {
            int y = 12 + i * 26;
            detailsCard.Controls.Add(new Label
            {
                Text = captions[i],
                Font = MakeFont("Microsoft YaHei UI", 9f),
                ForeColor = Color.FromArgb(0x64, 0x74, 0x8B),
                AutoSize = true,
                Location = Pt(16, y + 2),
            });
            var value = new Label
            {
                Text = "—",
                Font = MakeFont("Microsoft YaHei UI", 9.5f),
                ForeColor = Color.FromArgb(0x0F, 0x17, 0x2A),
                AutoEllipsis = true,
                Bounds = R(100, y, 384, 22),
            };
            detailsCard.Controls.Add(value);
            values[i] = value;
        }
        _nameValue = values[0];
        _ipValue = values[1];
        _portValue = values[2];
        _audioValue = values[3];
        _configValue = values[4];
        _logValue = values[5];

        // ---------------------------------------------------------------- buttons
        Button btnCopy = MakeButton("复制配对码", R(20, 538, 112, 36));
        btnCopy.Click += (_, _) => _tray.CopyPin();
        Button btnRegen = MakeButton("重新生成配对码", R(140, 538, 128, 36));
        btnRegen.Click += (_, _) => _tray.RegeneratePin();
        Button btnConfig = MakeButton("打开配置文件", R(276, 538, 118, 36));
        btnConfig.Click += (_, _) => _tray.OpenConfigFile();
        Button btnLog = MakeButton("查看日志", R(402, 538, 118, 36));
        btnLog.Click += (_, _) => _tray.OpenLogFile();

        Button btnExit = new Button
        {
            Text = "退出程序",
            Font = Font,
            Bounds = R(420, 584, 100, 34),
            BackColor = Color.FromArgb(0xFE, 0xF2, 0xF2),
            ForeColor = Color.FromArgb(0xB9, 0x1C, 0x1C),
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            TabStop = false,
        };
        btnExit.FlatAppearance.BorderColor = Color.FromArgb(0xFC, 0xA5, 0xA5);
        btnExit.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xFE, 0xE2, 0xE2);
        btnExit.Click += (_, _) => _tray.ExitApp();
        Controls.Add(btnExit);

        Controls.Add(new Label
        {
            Text = "关闭窗口后程序继续在系统托盘运行；右键托盘图标可快速操作。\n修改 host.json 后请在托盘菜单退出并重新启动程序。",
            Font = MakeFont("Microsoft YaHei UI", 8.5f),
            ForeColor = Color.FromArgb(0x64, 0x74, 0x8B),
            AutoSize = true,
            MaximumSize = new Size(Px(385), 0),
            Location = Pt(20, 583),
        });
    }

    private static float DetectScale()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi >= 72 && dpi <= 480) return dpi / 96f;
        }
        catch { /* fall through */ }
        return 1f;
    }

    private int Px(int value) => (int)Math.Round(value * _scale);
    private Point Pt(int x, int y) => new(Px(x), Px(y));
    private Rectangle R(int x, int y, int w, int h) => new(Px(x), Px(y), Px(w), Px(h));

    private Font MakeFont(string family, float size, FontStyle style = FontStyle.Regular)
    {
        var font = new Font(family, size, style);
        _fonts.Add(font);
        return font;
    }

    private Button MakeButton(string text, Rectangle bounds)
    {
        var button = new Button
        {
            Text = text,
            Font = Font,
            Bounds = bounds,
            BackColor = Color.White,
            ForeColor = Color.FromArgb(0x1E, 0x29, 0x3B),
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(0xCB, 0xD5, 0xE1);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xE2, 0xE8, 0xF0);
        Controls.Add(button);
        return button;
    }

    public void UpdateState(HostStatusSnapshot s)
    {
        if (IsDisposed) return;

        _statusDot.ForeColor = s.Connected ? Color.FromArgb(0x16, 0xA3, 0x4A) : Color.FromArgb(0xF5, 0x9E, 0x0B);
        _iconBox.Image = s.Connected ? _iconBitmapActive : _iconBitmapIdle;
        _statusValue.Text = s.StatusText;
        _statusValue.ForeColor = s.Connected ? Color.FromArgb(0x15, 0x80, 0x3D) : Color.FromArgb(0x0F, 0x17, 0x2A);

        _pinValue.Text = s.PinText;
        _pinValue.Font = s.PinRequired ? _pinFontBig : _pinFontSmall;
        _pinValue.ForeColor = s.PinRequired ? Color.FromArgb(0x1D, 0x4E, 0xD8) : Color.FromArgb(0x64, 0x74, 0x8B);
        _pinHint.Text = s.PinRequired
            ? "电视首次连接时输入此配对码；输入一次后会记住。"
            : "当前配置已关闭配对码校验（host.json 中 noPin=true）。";

        _nameValue.Text = s.Name;
        _ipValue.Text = s.Addresses;
        _portValue.Text = s.Ports;
        _audioValue.Text = s.Audio;
        _configValue.Text = s.ConfigPath;
        _logValue.Text = s.LogPath;

        _toolTip.SetToolTip(_ipValue, s.Addresses);
        _toolTip.SetToolTip(_portValue, s.Ports);
        _toolTip.SetToolTip(_audioValue, s.Audio);
        _toolTip.SetToolTip(_configValue, s.ConfigPath);
        _toolTip.SetToolTip(_logValue, s.LogPath);

        Text = $"TVToDesk Host {HostServer.Version}" + (s.Connected ? " · 正在被控制" : "");
    }

    public void CloseForExit()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized && !_allowClose)
        {
            Hide();
            WindowState = FormWindowState.Normal;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toolTip.Dispose();
            foreach (Font font in _fonts)
            {
                try { font.Dispose(); } catch { /* ignore */ }
            }
            try { _iconBitmapIdle.Dispose(); } catch { /* ignore */ }
            try { _iconBitmapActive.Dispose(); } catch { /* ignore */ }
            try { _formIcon.Dispose(); } catch { /* ignore */ }
        }
        base.Dispose(disposing);
    }
}

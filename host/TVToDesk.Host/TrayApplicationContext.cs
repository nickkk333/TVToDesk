using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TVToDesk.Host;

/// <summary>
/// Keeps TVToDesk Host resident in the Windows notification area (system tray).
/// The status window is only a view over the server; closing it hides to tray.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private const string AutoStartName = "TVToDesk Host";
    private const string AutoStartKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ShowEventName = @"Local\TVToDesk.Host.Show";

    private readonly HostConfig _config;
    private readonly HostServer _server;
    private readonly bool _showOnStart;

    private readonly Icon _iconIdle;
    private readonly Icon _iconActive;
    private readonly Font _boldFont;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly EventWaitHandle _showEvent;

    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _pinItem;
    private readonly ToolStripMenuItem _ipItem;
    private readonly ToolStripMenuItem _autoStartItem;

    private StatusForm? _window;
    private string? _lastClient;
    private bool _startupDone;
    private bool _exiting;

    public TrayApplicationContext(HostConfig config, HostServer server, bool showOnStart)
    {
        _config = config;
        _server = server;
        _showOnStart = showOnStart;

        _iconIdle = AppIcon.Create(connected: false);
        _iconActive = AppIcon.Create(connected: true);
        try { _boldFont = new Font(SystemFonts.MenuFont ?? SystemFonts.DefaultFont, FontStyle.Bold); }
        catch { _boldFont = new Font(SystemFonts.DefaultFont, FontStyle.Bold); }

        _statusItem = new ToolStripMenuItem { Enabled = false };
        _pinItem = new ToolStripMenuItem { Font = _boldFont };
        _ipItem = new ToolStripMenuItem();
        _autoStartItem = new ToolStripMenuItem("开机自动启动(&A)") { CheckOnClick = true };
        _autoStartItem.Click += OnAutoStartClicked;
        _pinItem.Click += (_, _) => CopyPin();
        _ipItem.Click += (_, _) => CopyAddresses();

        _menu = new ContextMenuStrip { ShowImageMargin = false };
        _menu.Items.Add(new ToolStripMenuItem("TVToDesk Host " + HostServer.Version) { Enabled = false, Font = _boldFont });
        _menu.Items.Add(_statusItem);
        _menu.Items.Add(_pinItem);
        _menu.Items.Add(_ipItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("显示状态窗口(&O)", null, (_, _) => ShowWindow()) { Font = _boldFont });
        _menu.Items.Add(new ToolStripMenuItem("复制配对码(&C)", null, (_, _) => CopyPin()));
        _menu.Items.Add(new ToolStripMenuItem("重新生成配对码(&R)", null, (_, _) => RegeneratePin()));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autoStartItem);
        _menu.Items.Add(new ToolStripMenuItem("打开配置文件(&F)", null, (_, _) => OpenConfigFile()));
        _menu.Items.Add(new ToolStripMenuItem("打开配置文件夹(&D)", null, (_, _) => OpenFolder(Log.DirectoryPath)));
        _menu.Items.Add(new ToolStripMenuItem("查看运行日志(&L)", null, (_, _) => OpenLogFile()));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("退出 TVToDesk Host(&X)", null, (_, _) => ExitApp()));
        _menu.Opening += (_, _) => RefreshMenu();

        _tray = new NotifyIcon
        {
            Icon = _iconIdle,
            Text = BuildTooltip(null),
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.BalloonTipClicked += (_, _) => ShowWindow();

        try { _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName); }
        catch { _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset); }

        RefreshMenu();
        RefreshTray(null);

        _timer = new System.Windows.Forms.Timer { Interval = 500 };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    // ------------------------------------------------------------------ timer / state polling

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_startupDone)
        {
            _startupDone = true;
            if (_showOnStart) ShowWindow();
            else ShowStartupBalloon();
        }

        if (_showEvent.WaitOne(0)) ShowWindow();

        HostSession? session = _server.GetActiveSession();
        string? client = session?.ClientName;
        if (!string.Equals(client, _lastClient, StringComparison.Ordinal))
        {
            _lastClient = client;
            RefreshMenu();
            RefreshTray(client);
            RefreshWindow(client);
            if (client != null)
            {
                Log.Info($"托盘状态: 电视 {client} 已连接");
                _tray.ShowBalloonTip(4000, "电视已连接", $"{client} 正在控制这台电脑。", ToolTipIcon.Info);
            }
            else if (!_exiting)
            {
                Log.Info("托盘状态: 会话结束，等待新的连接");
            }
        }
    }

    private void ShowStartupBalloon()
    {
        string pin = _config.EffectivePinRequired ? $"配对码 {_config.Pin}" : "无需配对码";
        _tray.ShowBalloonTip(6000, "TVToDesk Host 已启动",
            $"{pin}，等待电视连接。双击托盘图标可查看状态窗口。", ToolTipIcon.Info);
    }

    private string BuildTooltip(string? client)
    {
        string pin = _config.EffectivePinRequired ? "配对码 " + _config.Pin : "无需配对码";
        string text = client != null
            ? $"TVToDesk · 正在被 {client} 控制"
            : $"TVToDesk Host · {pin} · 等待连接";
        return text.Length <= 63 ? text : text[..63];
    }

    private void RefreshTray(string? client)
    {
        Icon target = client != null ? _iconActive : _iconIdle;
        if (!ReferenceEquals(_tray.Icon, target)) _tray.Icon = target;
        _tray.Text = BuildTooltip(client);
    }

    private void RefreshMenu()
    {
        string? client = _server.GetActiveSession()?.ClientName;
        _statusItem.Text = client != null
            ? $"状态: 正在被 {client} 控制"
            : "状态: 运行中 · 等待电视连接";
        _pinItem.Text = _config.EffectivePinRequired
            ? $"配对码: {_config.Pin}（点击复制）"
            : "配对码: 已关闭（无需配对码）";
        _pinItem.Enabled = _config.EffectivePinRequired;
        string ips = NetworkInfo.FormatAddresses();
        _ipItem.Text = $"本机地址: {ips}（点击复制）";
        _autoStartItem.Checked = IsAutoStartEnabled();
    }

    private HostStatusSnapshot BuildSnapshot(string? client)
    {
        string addresses = NetworkInfo.GetLocalIPv4Addresses() is { Count: > 0 } list
            ? string.Join("   ", list)
            : "未检测到局域网 IP";
        return new HostStatusSnapshot(
            Connected: client != null,
            StatusText: client != null ? $"正在被 {client} 控制" : "运行中 · 等待电视连接",
            PinText: _config.EffectivePinRequired ? _config.Pin : "已关闭",
            PinRequired: _config.EffectivePinRequired,
            Name: _config.Name,
            Addresses: addresses,
            Ports: $"UDP {_config.DiscoveryPort} 发现 · TCP {_config.ControlPort} 控制 / {_config.VideoPort} 视频 / {_config.AudioPort} 音频",
            Audio: _server.AudioAvailable ? "已就绪（WASAPI 回环，48 kHz / 16-bit / 立体声）" : "不可用（未检测到音频输出设备或已关闭）",
            ConfigPath: _config.ConfigPath,
            LogPath: Log.FilePath);
    }

    // ------------------------------------------------------------------ status window

    public void ShowWindow()
    {
        if (_exiting) return;
        if (_window == null || _window.IsDisposed)
        {
            _window = new StatusForm(this, _iconIdle, _iconActive);
        }
        string? client = _server.GetActiveSession()?.ClientName;
        _window.UpdateState(BuildSnapshot(client));
        if (!_window.Visible) _window.Show();
        if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
        _window.Activate();
        _window.BringToFront();
    }

    private void RefreshWindow(string? client)
    {
        if (_window is { IsDisposed: false }) _window.UpdateState(BuildSnapshot(client));
    }

    // ------------------------------------------------------------------ actions

    public void CopyPin()
    {
        if (!_config.EffectivePinRequired)
        {
            _tray.ShowBalloonTip(3000, "TVToDesk Host", "配对码校验已关闭，无需配对码。", ToolTipIcon.Info);
            return;
        }
        try
        {
            Clipboard.SetText(_config.Pin);
            _tray.ShowBalloonTip(2500, "TVToDesk Host", $"配对码 {_config.Pin} 已复制到剪贴板。", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            ShowBalloon("复制失败", ex.Message, ToolTipIcon.Warning);
        }
    }

    private void CopyAddresses()
    {
        List<string> ips = NetworkInfo.GetLocalIPv4Addresses();
        if (ips.Count == 0)
        {
            ShowBalloon("TVToDesk Host", "未检测到局域网 IP。", ToolTipIcon.Warning);
            return;
        }
        try
        {
            Clipboard.SetText(string.Join(", ", ips));
            ShowBalloon("TVToDesk Host", $"本机地址 {string.Join(", ", ips)} 已复制。", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            ShowBalloon("复制失败", ex.Message, ToolTipIcon.Warning);
        }
    }

    public void RegeneratePin()
    {
        const string question = "重新生成配对码？\n\n旧配对码会立即失效，已经记住旧配对码的电视需要重新输入新配对码。";
        DialogResult result = _window is { IsDisposed: false, Visible: true }
            ? MessageBox.Show(_window, question, "重新生成配对码", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
            : MessageBox.Show(question, "重新生成配对码", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (result != DialogResult.Yes) return;

        try
        {
            _config.Pin = HostConfig.GeneratePin();
            _config.NoPin = false;
            _config.Save();
        }
        catch (Exception ex)
        {
            ShowError("保存配置失败: " + ex.Message);
            return;
        }
        Log.Ok("配对码已重新生成（" + _config.Pin + "）");
        RefreshMenu();
        RefreshTray(_lastClient);
        RefreshWindow(_lastClient);
        ShowBalloon("配对码已更新", $"新配对码: {_config.Pin}。已配对的电视需要重新输入。", ToolTipIcon.Info);
    }

    private void OnAutoStartClicked(object? sender, EventArgs e)
    {
        bool enable = _autoStartItem.Checked;
        try
        {
            SetAutoStart(enable);
            Log.Info(enable ? "已开启开机自动启动" : "已关闭开机自动启动");
            ShowBalloon("TVToDesk Host", enable ? "已开启开机自动启动（登录 Windows 后自动驻留托盘）。" : "已关闭开机自动启动。", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            _autoStartItem.Checked = !enable;
            ShowError("设置开机自动启动失败: " + ex.Message);
        }
    }

    public void OpenConfigFile()
    {
        try
        {
            if (!File.Exists(_config.ConfigPath)) _config.Save();
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_config.ConfigPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError("无法打开配置文件: " + ex.Message);
        }
    }

    public void OpenLogFile()
    {
        try
        {
            Log.EnsureFile();
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Log.FilePath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError("无法打开日志文件: " + ex.Message);
        }
    }

    public void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError("无法打开文件夹: " + ex.Message);
        }
    }

    public void ShowError(string message)
    {
        if (_window is { IsDisposed: false, Visible: true })
            MessageBox.Show(_window, message, "TVToDesk Host", MessageBoxButtons.OK, MessageBoxIcon.Error);
        else
            MessageBox.Show(message, "TVToDesk Host", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void ShowBalloon(string title, string text, ToolTipIcon icon)
    {
        try { _tray.ShowBalloonTip(4000, title, text, icon); } catch { /* ignore */ }
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _timer.Stop();
        Log.Info("用户退出 TVToDesk Host");
        try { _window?.CloseForExit(); } catch { /* ignore */ }
        _tray.Visible = false;
        ExitThread();
    }

    // ------------------------------------------------------------------ auto start (HKCU Run)

    private static string? AutoStartCommand()
    {
        string? exe = Environment.ProcessPath;
        return string.IsNullOrEmpty(exe) ? null : $"\"{exe}\" --tray";
    }

    private static bool IsAutoStartEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(AutoStartKey);
            string? value = key?.GetValue(AutoStartName) as string;
            string? command = AutoStartCommand();
            return command != null && string.Equals(value, command, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void SetAutoStart(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(AutoStartKey, true);
        if (enabled)
        {
            string command = AutoStartCommand() ?? throw new InvalidOperationException("无法确定程序路径");
            key.SetValue(AutoStartName, command, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(AutoStartName, false);
        }
    }

    // ------------------------------------------------------------------ lifecycle

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _timer.Dispose(); } catch { /* ignore */ }
            try { _showEvent.Dispose(); } catch { /* ignore */ }
            try { _tray.Visible = false; _tray.Dispose(); } catch { /* ignore */ }
            try { _menu.Dispose(); } catch { /* ignore */ }
            try { _boldFont.Dispose(); } catch { /* ignore */ }
            try { _window?.Dispose(); } catch { /* ignore */ }
            try { _iconIdle.Dispose(); } catch { /* ignore */ }
            try { _iconActive.Dispose(); } catch { /* ignore */ }
        }
        base.Dispose(disposing);
    }
}

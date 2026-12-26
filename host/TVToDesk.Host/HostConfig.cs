using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TVToDesk.Host;

/// <summary>Persistent host configuration, stored as %AppData%\TVToDesk\host.json.</summary>
internal sealed class HostConfig
{
    public string Name { get; set; } = Environment.MachineName;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Pin { get; set; } = "";
    public bool NoPin { get; set; }
    public bool AudioEnabled { get; set; } = true;
    public int DiscoveryPort { get; set; } = 47820;
    public int ControlPort { get; set; } = 47821;
    public int VideoPort { get; set; } = 47822;
    public int AudioPort { get; set; } = 47823;
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 24;
    public int Quality { get; set; } = 65;

    [JsonIgnore] public string ConfigPath { get; private set; } = "";
    [JsonIgnore] public bool PinOverridden { get; private set; }
    [JsonIgnore] public bool NoPinOverridden { get; private set; }
    [JsonIgnore] private bool ResetPinRequested { get; set; }
    [JsonIgnore] public bool WasCreated { get; private set; }
    [JsonIgnore] public bool ShowWindowRequested { get; private set; }
    [JsonIgnore] public bool EffectivePinRequired => !NoPin;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TVToDesk", "host.json");

    public static HostConfig LoadOrCreate(string[] args)
    {
        string? explicitPath = GetOption(args, "--config");
        string path = explicitPath != null ? Path.GetFullPath(explicitPath) : DefaultPath;
        bool created = false;
        HostConfig cfg;

        if (File.Exists(path))
        {
            string json = File.ReadAllText(path);
            cfg = JsonSerializer.Deserialize<HostConfig>(json, ReadOptions)
                  ?? throw new InvalidOperationException($"配置文件为空或格式错误: {path}");
            cfg.ConfigPath = path;
        }
        else
        {
            cfg = new HostConfig { ConfigPath = path, Pin = GeneratePin() };
            cfg.Normalize();
            cfg.Save();
            created = true;
        }

        cfg.ApplyArgs(args);
        cfg.WasCreated = created;

        if (cfg.ResetPinRequested)
        {
            cfg.Pin = GeneratePin();
            cfg.NoPin = false;
            cfg.PinOverridden = false;
            cfg.NoPinOverridden = false;
            cfg.Normalize();
            cfg.Save();
            Log.Info("配对码已重置并写入配置文件");
        }
        else if (created && (cfg.PinOverridden || cfg.NoPinOverridden))
        {
            // On first run persist command line choices so the TV pairing stays stable.
            cfg.Normalize();
            cfg.Save();
        }

        cfg.Normalize();
        return cfg;
    }

    private void ApplyArgs(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next(string name) => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{name} 需要一个值");
            switch (a)
            {
                case "--config": i++; break;
                case "--pin":
                    Pin = Next(a);
                    NoPin = false;
                    PinOverridden = true;
                    NoPinOverridden = false;
                    break;
                case "--no-pin":
                    NoPin = true;
                    NoPinOverridden = true;
                    PinOverridden = false;
                    break;
                case "--reset-pin": ResetPinRequested = true; break;
                case "--name": Name = Next(a); break;
                case "--audio": AudioEnabled = ParseBool(Next(a), "--audio"); break;
                case "--width": Width = ParseInt(Next(a), a); break;
                case "--height": Height = ParseInt(Next(a), a); break;
                case "--fps": Fps = ParseInt(Next(a), a); break;
                case "--quality": Quality = ParseInt(Next(a), a); break;
                case "--control-port": ControlPort = ParseInt(Next(a), a); break;
                case "--video-port": VideoPort = ParseInt(Next(a), a); break;
                case "--audio-port": AudioPort = ParseInt(Next(a), a); break;
                case "--discovery-port": DiscoveryPort = ParseInt(Next(a), a); break;
                case "--console": break;               // attached console output (mainly for testing)
                case "--tray": break;                  // default: minimize to tray
                case "--minimized": break;             // alias of --tray
                case "--show": ShowWindowRequested = true; break;
                case "--help":
                case "-h":
                case "/?": break;                      // handled before HostConfig.LoadOrCreate
                default: throw new ArgumentException($"未知参数: {a}（使用 --help 查看用法）");
            }
        }
    }

    private void Normalize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? Environment.MachineName : Name.Trim();
        if (Name.Length > 48) Name = Name[..48];
        if (string.IsNullOrWhiteSpace(Id) || Id.Length < 8 || Id.Length > 64) Id = Guid.NewGuid().ToString("N");
        if (!NoPin)
        {
            Pin = (Pin ?? "").Trim();
            if (Pin.Length < 4 || Pin.Length > 8 || !Pin.All(char.IsAsciiDigit))
                throw new InvalidOperationException("配对码 pin 必须是 4-8 位数字。请修改 host.json，或使用 --reset-pin / --no-pin。");
        }

        Width = ClampEven(Width, 320, 3840);
        Height = ClampEven(Height, 240, 2160);
        Fps = Math.Clamp(Fps, 1, 60);
        Quality = Math.Clamp(Quality, 20, 95);
        foreach (int p in new[] { DiscoveryPort, ControlPort, VideoPort, AudioPort })
        {
            if (p < 1024 || p > 65535)
                throw new InvalidOperationException($"端口号 {p} 无效，必须在 1024-65535 之间。");
        }
        if (new[] { DiscoveryPort, ControlPort, VideoPort, AudioPort }.Distinct().Count() != 4)
            throw new InvalidOperationException("discoveryPort / controlPort / videoPort / audioPort 不能重复。");
    }

    public void Save()
    {
        string? dir = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, WriteOptions));
        File.Move(tmp, ConfigPath, true);
    }

    public static string GeneratePin() => RandomNumberGenerator.GetInt32(1000, 10000).ToString(CultureInfo.InvariantCulture);

    private static int ClampEven(int value, int min, int max)
    {
        value = Math.Clamp(value, min, max);
        if ((value & 1) != 0) value--;
        return value;
    }

    private static int ParseInt(string s, string name) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v : throw new ArgumentException($"{name} 需要一个整数，收到: {s}");

    private static bool ParseBool(string s, string name) => s.ToLowerInvariant() switch
    {
        "on" or "true" or "1" or "yes" => true,
        "off" or "false" or "0" or "no" => false,
        _ => throw new ArgumentException($"{name} 需要 on 或 off，收到: {s}"),
    };

    private static string? GetOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    public static bool HasHelpFlag(string[] args) =>
        args.Any(a => a is "--help" or "-h" or "/?");

    public const string HelpText = """
        TVToDesk Host - Windows 电脑端（托盘常驻的局域网远程桌面主机）

        用法: TVToDesk.exe [选项]
          双击 TVToDesk.exe 时，如果程序不在安装目录，会自动请求管理员权限并安装到
          C:\Program Files\TVToDesk，创建开始菜单/桌面快捷方式、开机自启、卸载项与
          仅限本地子网的防火墙规则，然后启动托盘常驻程序。

        安装 / 卸载:
          --install            安装到 C:\Program Files\TVToDesk（需要 UAC 管理员权限）
          -PerUser             安装到 C:\TVToDesk（当前用户，无需管理员权限）
          --uninstall          卸载（--yes 跳过确认，--remove-data 同时删除配置与日志）
          --install-dir <目录> 指定安装目录（默认 Program Files\TVToDesk 或 C:\TVToDesk）
          --no-desktop-shortcut / --no-autostart / --no-firewall / --no-launch
          --silent             安装/卸载时不显示结果对话框

        运行选项（安装后或直接从 dist 目录运行）:
          --show               启动时同时显示状态窗口（首次运行默认会显示）
          --tray               仅驻留系统托盘，不弹出窗口（默认行为）
          --console            在当前终端附加控制台输出日志（便于调试）
          --pin <4-8位数字>    本次启动使用指定配对码（首次运行会写入配置）
          --reset-pin          生成新的随机配对码并保存
          --no-pin             关闭配对码校验（仅限完全可信的局域网）
          --name <名称>        在电视上显示的电脑名称
          --audio on|off       开启/关闭声音采集（默认 on）
          --width <像素>       默认采集最大宽度（320-3840，默认 1280）
          --height <像素>      默认采集最大高度（240-2160，默认 720）
          --fps <1-60>         默认帧率（默认 24）
          --quality <20-95>    默认 JPEG 质量（默认 65）
          --config <路径>      指定配置文件（默认 %AppData%\TVToDesk\host.json）
          --control-port / --video-port / --audio-port / --discovery-port
          --help               显示本帮助

        默认端口: UDP 47820 发现 / TCP 47821 控制 / TCP 47822 视频 / TCP 47823 音频
        配置文件: %AppData%\TVToDesk\host.json    运行日志: %AppData%\TVToDesk\host.log
        卸载: Windows 设置 → 应用 → 已安装的应用 → TVToDesk Host，或运行 TVToDesk.exe --uninstall
        """;

    public static void PrintHelp() => Console.WriteLine(HelpText);
}

using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TVToDesk.Host;

internal static class Program
{
    private const string MutexName = @"Local\TVToDesk.Host";
    private const string ShowEventName = @"Local\TVToDesk.Host.Show";
    private const int StdOutputHandle = -11;
    private const uint FileTypeUnknown = 0x0000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(IntPtr hFile);

    [STAThread]
    private static int Main(string[] args)
    {
        bool consoleMode = args.Any(a => a == "--console");
        bool wantsHelp = HostConfig.HasHelpFlag(args);

        // WinExe has no console of its own. When started from a terminal with --help/--console,
        // attach to the parent console so output is visible there; otherwise stdout may be a pipe.
        bool hasConsoleOutput = false;
        if (consoleMode || wantsHelp)
        {
            hasConsoleOutput = AttachParentConsole();
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { /* no console */ }
        }

        if (wantsHelp)
        {
            if (hasConsoleOutput)
            {
                HostConfig.PrintHelp();
            }
            else
            {
                try
                {
                    MessageBox.Show(HostConfig.HelpText, "TVToDesk Host 使用说明", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch { /* ignore */ }
            }
            return 0;
        }

        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }
        catch { /* keep going with defaults */ }
        ScreenCapture.EnableDpiAwareness();

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("界面线程异常: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("未处理异常: " + e.ExceptionObject);

        // Single-file installer/uninstaller commands run before loading the host config.
        if (Installer.TryHandle(args, consoleMode && hasConsoleOutput, out int installerExitCode))
            return installerExitCode;

        HostConfig config;
        try
        {
            config = HostConfig.LoadOrCreate(args);
        }
        catch (Exception ex)
        {
            ReportFatal("配置错误", ex.Message, consoleMode);
            return 1;
        }

        // Single instance: a second launch just asks the running tray instance to show its window.
        using var mutex = new Mutex(false, MutexName);
        bool acquired = false;
        try { acquired = mutex.WaitOne(0, false); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired)
        {
            try
            {
                using EventWaitHandle show = EventWaitHandle.OpenExisting(ShowEventName);
                show.Set();
            }
            catch { /* running instance is an older build without the show event */ }
            if (consoleMode) Log.Info("TVToDesk Host 已在托盘中运行，已通知其显示状态窗口。");
            return 0;
        }

        try
        {
            using var server = new HostServer(config);
            try
            {
                server.Start();
            }
            catch (SocketException ex)
            {
                Log.Error($"无法启动服务: {ex.Message}");
                ReportFatal("无法启动服务",
                    $"{ex.Message}\n\n请检查端口 UDP {config.DiscoveryPort}、TCP {config.ControlPort}/{config.VideoPort}/{config.AudioPort} 是否被其他程序占用。",
                    consoleMode);
                return 1;
            }
            catch (Exception ex)
            {
                Log.Error("无法启动服务: " + ex.Message);
                ReportFatal("无法启动服务", ex.Message, consoleMode);
                return 1;
            }

            LogBanner(config, server);

            using var tray = new TrayApplicationContext(config, server, config.WasCreated || config.ShowWindowRequested);
            Application.Run(tray);

            Log.Info("正在停止服务…");
            server.Stop();
            Log.Info("服务已停止");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("运行失败: " + ex);
            ReportFatal("TVToDesk Host 运行失败", ex.Message, consoleMode);
            return 1;
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { /* ignore */ }
        }
    }

    private static bool AttachParentConsole()
    {
        IntPtr stdoutHandle = GetStdHandle(StdOutputHandle);
        bool stdoutUsable = stdoutHandle != IntPtr.Zero && stdoutHandle != new IntPtr(-1) &&
                            GetFileType(stdoutHandle) != FileTypeUnknown;
        if (AttachConsole(-1))
        {
            try
            {
                var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
                Console.SetOut(writer);
            }
            catch { /* keep default writer */ }
            return true;
        }
        return stdoutUsable;
    }

    private static void ReportFatal(string title, string message, bool consoleMode)
    {
        Log.Error($"{title}: {message}");
        if (consoleMode) return;
        try
        {
            MessageBox.Show(message, "TVToDesk Host - " + title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { /* ignore */ }
    }

    private static void LogBanner(HostConfig config, HostServer server)
    {
        string ips = NetworkInfo.FormatAddresses();
        string pinText = config.EffectivePinRequired ? config.Pin : "已关闭（无需配对码）";

        Log.Raw("");
        Log.Ok("TVToDesk Host " + HostServer.Version + " 已启动（托盘常驻）");
        Log.Info($"电脑名称 : {config.Name}");
        Log.Info($"本机地址 : {ips}");
        Log.Info($"配对码   : {pinText}");
        Log.Info($"端口     : UDP {config.DiscoveryPort} 发现 | TCP {config.ControlPort} 控制 | {config.VideoPort} 视频 | {config.AudioPort} 音频");
        Log.Info($"视频默认 : {config.Width}×{config.Height} @ {config.Fps} fps, JPEG 质量 {config.Quality}");
        Log.Info($"声音采集 : {(server.AudioAvailable ? "已就绪 (WASAPI 回环 → 48 kHz / 16-bit / 立体声)" : "不可用（未检测到音频输出设备或已在配置中关闭）")}");
        Log.Info($"配置文件 : {config.ConfigPath}");
        Log.Info($"运行日志 : {Log.FilePath}");
        Log.Info("托盘图标: 双击查看状态窗口与配对码；右键可复制/重置配对码、开机自启、打开日志或退出。");
        Log.Raw("");
    }
}

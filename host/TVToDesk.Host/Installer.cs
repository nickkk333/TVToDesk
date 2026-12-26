using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TVToDesk.Host;

/// <summary>
/// Single-file installer / uninstaller embedded in TVToDesk.exe.
///   TVToDesk.exe             installs to %ProgramFiles%\TVToDesk (UAC) and starts the tray host
///   TVToDesk.exe -PerUser    installs to C:\TVToDesk for the current user (no elevation)
///   TVToDesk.exe --uninstall uninstalls (add --yes / --remove-data as needed)
/// </summary>
internal static class Installer
{
    private const string ProductName = "TVToDesk Host";
    private const string ExeName = "TVToDesk.exe";
    private const string LegacyExeName = "TVToDesk.Host.exe";
    private const string AutoStartName = "TVToDesk Host";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TVToDeskHost";
    private const string FirewallGroup = "TVToDesk Host";
    private const string StartMenuShortcut = "TVToDesk Host.lnk";
    private const string UninstallShortcut = "卸载 TVToDesk Host.lnk";
    private const string DesktopShortcut = "TVToDesk Host.lnk";

    public static bool TryHandle(string[] args, bool consoleOutput, out int exitCode)
    {
        exitCode = 0;
        if (HasFlag(args, "--uninstall", "-uninstall"))
        {
            exitCode = RunUninstall(args, consoleOutput);
            return true;
        }
        if (HasFlag(args, "--install", "-install", "-PerUser", "--per-user"))
        {
            bool perUser = HasFlag(args, "-PerUser", "--per-user");
            exitCode = RunInstall(args, consoleOutput, perUser);
            return true;
        }
        // Double-clicking a downloaded TVToDesk.exe installs it (UAC) and launches the tray host.
        if (args.Length == 0 && !IsInsideDefaultInstallDir(Environment.ProcessPath))
        {
            exitCode = RunInstall(args, consoleOutput, perUser: false);
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ install

    private static int RunInstall(string[] args, bool consoleOutput, bool perUser)
    {
        bool silent = HasFlag(args, "--silent", "-silent");
        bool isAdmin = IsAdministrator();
        var ui = new Ui(consoleOutput, silent);
        try
        {
            string installDir = ResolveInstallDir(args, perUser);
            bool systemWide = IsSystemWide(installDir);
            if (systemWide && !isAdmin)
            {
                var child = new List<string>(args);
                if (!HasFlag(args, "--install", "-install")) child.Add("--install");
                return Elevate(child.ToArray(), ui, "安装");
            }

            bool noDesktop = HasFlag(args, "--no-desktop-shortcut", "-NoDesktopShortcut");
            bool noAutoStart = HasFlag(args, "--no-autostart", "-NoAutoStart");
            bool noFirewall = HasFlag(args, "--no-firewall", "-NoFirewall");
            bool noLaunch = HasFlag(args, "--no-launch", "-NoLaunch");

            ui.Line("=== TVToDesk Host 安装 ===");
            ui.Line(perUser ? "安装方式 : 当前用户（-PerUser，无需管理员权限）" : (isAdmin ? "安装方式 : 管理员（所有用户）" : "安装方式 : 当前用户"));
            ui.Line("安装目录 : " + installDir);
            string sourceExe = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定当前程序路径");

            StopRunningInstances();
            Directory.CreateDirectory(installDir);
            string targetExe = Path.Combine(installDir, ExeName);
            if (!PathsEqual(sourceExe, targetExe))
            {
                bool copied = false;
                Exception? last = null;
                for (int attempt = 1; attempt <= 6 && !copied; attempt++)
                {
                    try
                    {
                        File.Copy(sourceExe, targetExe, true);
                        copied = true;
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                        if (attempt == 6) break;
                        StopRunningInstances();
                        Thread.Sleep(600);
                    }
                }
                if (!copied) throw new InvalidOperationException("无法复制程序文件（可能仍在运行或被占用）: " + last?.Message);
            }
            RemoveLegacyFiles(installDir);
            string version = GetProductVersion(targetExe);
            ui.Line($"已复制程序 : {targetExe} ({new FileInfo(targetExe).Length / 1048576.0:N1} MB)");

            // Shortcuts (system-wide install -> all users start menu, otherwise current user)
            string startMenuDir = (systemWide && isAdmin)
                ? Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
                : Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string startMenuLnk = Path.Combine(startMenuDir, StartMenuShortcut);
            CreateShortcut(startMenuLnk, targetExe, "--show", installDir, "TVToDesk Host - 局域网远程桌面主机（显示状态窗口与配对码）");
            ui.Line("已创建开始菜单快捷方式 : " + startMenuLnk);
            string uninstallLnk = Path.Combine(startMenuDir, UninstallShortcut);
            CreateShortcut(uninstallLnk, targetExe, "--uninstall", installDir, "卸载 TVToDesk Host");
            ui.Line("已创建卸载快捷方式     : " + uninstallLnk);

            if (!noDesktop)
            {
                string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DesktopShortcut);
                CreateShortcut(desktopLnk, targetExe, "--show", installDir, "TVToDesk Host - 局域网远程桌面主机");
                ui.Line("已创建桌面快捷方式     : " + desktopLnk);
            }

            // Auto start (current user, HKCU Run; tray menu toggles the same value)
            try
            {
                using RegistryKey runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
                if (!noAutoStart)
                {
                    runKey.SetValue(AutoStartName, $"\"{targetExe}\" --tray", RegistryValueKind.String);
                    ui.Line("已设置开机自动启动     : 是（登录 Windows 后自动驻留托盘，可在托盘菜单中关闭）");
                }
                else
                {
                    runKey.DeleteValue(AutoStartName, false);
                    ui.Line("已设置开机自动启动     : 否（--no-autostart）");
                }
            }
            catch (Exception ex)
            {
                ui.Line("设置开机自启失败（不影响使用）: " + ex.Message);
            }

            // Firewall rules (local subnet only)
            if (noFirewall)
            {
                ui.Line("已跳过防火墙规则配置（--no-firewall）");
            }
            else if (!isAdmin)
            {
                ui.Line("已跳过防火墙规则配置 : 当前不是管理员，无法添加入站规则。");
                ui.Line("                         电视若无法发现/连接，请以管理员身份运行 TVToDesk.exe 重新安装，或运行 scripts\\Add-FirewallRules.ps1。");
            }
            else
            {
                if (ConfigureFirewall(removeOnly: false, out string fwMsg))
                    ui.Line("已配置防火墙规则       : " + fwMsg);
                else
                    ui.Line("添加防火墙规则失败（不影响本机安装，但电视可能无法发现/连接）: " + fwMsg);
            }

            // Add/Remove Programs entry
            try
            {
                WriteUninstallEntry(systemWide && isAdmin, targetExe, installDir, version);
                ui.Line("已注册卸载项           : Windows 设置 → 应用 → 已安装的应用 → " + ProductName);
            }
            catch (Exception ex)
            {
                ui.Line("写入卸载信息失败（不影响使用）: " + ex.Message);
            }

            // Start the tray host
            if (!noLaunch)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = targetExe,
                    Arguments = "--tray",
                    WorkingDirectory = installDir,
                    UseShellExecute = true,
                });
                ui.Line("已启动 TVToDesk Host   : 程序正在系统托盘区运行（右下角，可能需要点击 ^ 展开）。");
            }

            ui.Line("");
            ui.Line("=== 安装完成 ===");
            ui.Line("程序位置     : " + targetExe);
            ui.Line("版本         : " + version);
            ui.Line("配置文件     : " + HostConfig.DefaultPath);
            ui.Line("运行日志     : " + Log.FilePath);
            ui.Line("查看配对码   : 双击托盘图标，或右键托盘图标 → “显示状态窗口”");
            ui.Line("卸载         : Windows 设置 → 应用 → 已安装的应用 → " + ProductName + "，或运行 TVToDesk.exe --uninstall");
            ui.Finish(true, "TVToDesk Host 安装");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("安装失败: " + ex);
            ui.Line("");
            ui.Line("安装失败: " + ex.Message);
            ui.Finish(false, "TVToDesk Host 安装失败");
            return 1;
        }
    }

    // ------------------------------------------------------------------ uninstall

    private static int RunUninstall(string[] args, bool consoleOutput)
    {
        bool silent = HasFlag(args, "--silent", "-silent");
        bool yes = HasFlag(args, "--yes", "-yes") || silent;
        bool removeData = HasFlag(args, "--remove-data", "-RemoveData");
        bool isAdmin = IsAdministrator();
        var ui = new Ui(consoleOutput, silent);
        try
        {
            string installDir = ResolveUninstallDir(args);
            bool systemWide = IsSystemWide(installDir);

            if (!yes)
            {
                DialogResult answer = MessageBox.Show(
                    "确定要卸载 TVToDesk Host 吗？\n\n配置与日志默认保留，重新安装后可直接沿用配对码。",
                    "卸载 TVToDesk Host", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                {
                    ui.Line("已取消卸载。");
                    return 0;
                }
                yes = true;
            }

            if (systemWide && !isAdmin)
            {
                var child = new List<string>(args);
                if (!HasFlag(args, "--uninstall", "-uninstall")) child.Add("--uninstall");
                if (!yes) child.Add("--yes");
                return Elevate(child.ToArray(), ui, "卸载");
            }

            ui.Line("=== 卸载 TVToDesk Host ===");
            ui.Line("安装目录 : " + installDir);

            StopRunningInstances();

            // Shortcuts (remove from both common and per-user locations)
            foreach (Environment.SpecialFolder folder in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs })
            {
                foreach (string name in new[] { StartMenuShortcut, UninstallShortcut })
                    DeleteFileQuietly(Path.Combine(Environment.GetFolderPath(folder), name));
            }
            DeleteFileQuietly(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DesktopShortcut));

            // Auto start
            try
            {
                using RegistryKey? runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                if (runKey != null)
                {
                    runKey.DeleteValue(AutoStartName, false);
                    ui.Line("已移除开机自启项。");
                }
            }
            catch (Exception ex)
            {
                ui.Line("移除开机自启失败: " + ex.Message);
            }

            // Firewall rules (administrators only)
            if (isAdmin)
            {
                if (ConfigureFirewall(removeOnly: true, out string fwMsg))
                    ui.Line("已删除防火墙规则组 " + FirewallGroup + "。");
                else
                    ui.Line("删除防火墙规则失败: " + fwMsg);
            }
            else if (systemWide)
            {
                ui.Line("非管理员会话：未能删除防火墙规则组 " + FirewallGroup + "（如有）。");
            }

            // Uninstall registry entries (both hives)
            foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using RegistryKey? key = hive.OpenSubKey(UninstallKeyPath);
                    if (key != null)
                    {
                        hive.DeleteSubKeyTree(UninstallKeyPath, false);
                        ui.Line("已移除卸载项。");
                    }
                }
                catch (Exception ex)
                {
                    if (isAdmin) ui.Line("移除卸载项失败: " + ex.Message);
                }
            }

            // Install directory
            string? currentDir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
            bool runningFromInstallDir = currentDir != null && PathsEqual(currentDir, installDir);
            bool scheduleRemoval = false;
            if (Directory.Exists(installDir))
            {
                foreach (string name in new[] { LegacyExeName, "uninstall.ps1", "安装说明.txt" })
                    DeleteFileQuietly(Path.Combine(installDir, name));
                if (!runningFromInstallDir && TryDeleteDirectory(installDir))
                {
                    ui.Line("已删除安装目录: " + installDir);
                }
                else
                {
                    scheduleRemoval = true;
                    ui.Line("安装目录将在程序退出后自动删除: " + installDir);
                }
            }
            else
            {
                ui.Line("安装目录不存在，已跳过。");
            }

            // Config and logs
            string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TVToDesk");
            if (removeData)
            {
                if (Directory.Exists(dataDir))
                {
                    try
                    {
                        Directory.Delete(dataDir, true);
                        ui.Line("已删除配置与日志: " + dataDir);
                    }
                    catch (Exception ex)
                    {
                        ui.Line("删除配置目录失败: " + ex.Message);
                    }
                }
            }
            else if (Directory.Exists(dataDir))
            {
                ui.Line("已保留配置与日志: " + dataDir + "（重新安装后可直接沿用配对码）");
            }

            ui.Line("");
            ui.Line("=== 卸载完成 ===");
            ui.Finish(true, "TVToDesk Host 卸载");
            if (scheduleRemoval) ScheduleDirectoryRemoval(installDir);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("卸载失败: " + ex);
            ui.Line("");
            ui.Line("卸载失败: " + ex.Message);
            ui.Finish(false, "TVToDesk Host 卸载失败");
            return 1;
        }
    }

    // ------------------------------------------------------------------ helpers

    private static string ResolveInstallDir(string[] args, bool perUser)
    {
        string? explicitDir = GetOption(args, "--install-dir", "-InstallDir");
        string dir = explicitDir ?? (perUser ? DefaultPerUserDir() : DefaultProgramFilesDir());
        return Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string ResolveUninstallDir(string[] args)
    {
        string? explicitDir = GetOption(args, "--install-dir", "-InstallDir");
        if (!string.IsNullOrWhiteSpace(explicitDir))
            return Path.GetFullPath(explicitDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        string? registered = ReadRegisteredInstallLocation();
        if (!string.IsNullOrWhiteSpace(registered))
            return registered!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        string? exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
        if (!string.IsNullOrWhiteSpace(exeDir) &&
            (IsSystemWide(exeDir!) || PathsEqual(exeDir!, DefaultPerUserDir())))
            return exeDir!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return DefaultProgramFilesDir();
    }

    private static string? ReadRegisteredInstallLocation()
    {
        foreach (RegistryKey hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using RegistryKey? key = hive.OpenSubKey(UninstallKeyPath);
                if (key?.GetValue("InstallLocation") is string loc && !string.IsNullOrWhiteSpace(loc))
                    return loc;
            }
            catch { /* ignore */ }
        }
        return null;
    }

    private static string DefaultProgramFilesDir()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return Path.Combine(programFiles, "TVToDesk");
    }

    private static string DefaultPerUserDir()
    {
        string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))
                      ?? "C:\\";
        return Path.Combine(root, "TVToDesk");
    }

    private static bool IsInsideDefaultInstallDir(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        string? dir = Path.GetDirectoryName(Path.GetFullPath(exePath!));
        if (string.IsNullOrEmpty(dir)) return false;
        string dirTrim = dir!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (PathsEqual(dirTrim, DefaultProgramFilesDir()) || PathsEqual(dirTrim, DefaultPerUserDir())) return true;
        string? registered = ReadRegisteredInstallLocation();
        return !string.IsNullOrWhiteSpace(registered) &&
               PathsEqual(dirTrim, registered!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    private static bool IsSystemWide(string installDir)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return installDir.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAdministrator()
    {
        try
        {
            using System.Security.Principal.WindowsIdentity identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static bool PathsEqual(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string GetProductVersion(string exePath)
    {
        try
        {
            string? v = FileVersionInfo.GetVersionInfo(exePath).ProductVersion;
            if (!string.IsNullOrWhiteSpace(v)) return v!.Split('+')[0];
        }
        catch { /* ignore */ }
        return "1.0.0";
    }

    private static void RemoveLegacyFiles(string installDir)
    {
        foreach (string name in new[] { LegacyExeName, "uninstall.ps1", "安装说明.txt" })
            DeleteFileQuietly(Path.Combine(installDir, name));
    }

    private static void DeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { /* ignore */ }
    }

    private static bool TryDeleteDirectory(string dir)
    {
        for (int i = 0; i < 4; i++)
        {
            try
            {
                Directory.Delete(dir, true);
                return true;
            }
            catch
            {
                Thread.Sleep(700);
            }
        }
        return false;
    }

    private static void ScheduleDirectoryRemoval(string dir)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{dir}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),
            };
            Process.Start(psi);
        }
        catch { /* ignore */ }
    }

    private static void StopRunningInstances()
    {
        foreach (string name in new[] { "TVToDesk", "TVToDesk.Host" })
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); }
            catch { continue; }
            var others = new List<Process>();
            foreach (Process p in procs)
            {
                if (p.Id == Environment.ProcessId)
                {
                    p.Dispose();
                    continue;
                }
                others.Add(p);
            }
            if (others.Count == 0) continue;
            foreach (Process p in others)
            {
                try { if (!p.HasExited) p.CloseMainWindow(); } catch { /* ignore */ }
            }
            Thread.Sleep(500);
            foreach (Process p in others)
            {
                try { if (!p.HasExited) p.Kill(true); } catch { /* ignore */ }
            }
            for (int i = 0; i < 25; i++)
            {
                bool anyRunning = false;
                foreach (Process p in others)
                {
                    try { if (!p.HasExited) anyRunning = true; } catch { /* ignore */ }
                }
                if (!anyRunning) break;
                if (i == 5 || i == 12)
                {
                    foreach (Process p in others)
                    {
                        try { if (!p.HasExited) p.Kill(true); } catch { /* ignore */ }
                    }
                }
                Thread.Sleep(200);
            }
            foreach (Process p in others) p.Dispose();
        }
    }

    private static void CreateShortcut(string lnkPath, string targetExe, string arguments, string workingDir, string description)
    {
        string? dir = Path.GetDirectoryName(lnkPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        // WScript.Shell converts paths through the ANSI code page and breaks non-ASCII names
        // (e.g. "卸载 TVToDesk Host.lnk") on English Windows, so use the Unicode IShellLinkW API.
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(targetExe);
        link.SetArguments(arguments);
        link.SetWorkingDirectory(workingDir);
        link.SetIconLocation(targetExe, 0);
        link.SetDescription(description);
        ((IPersistFile)link).Save(lnkPath, true);
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    private static void WriteUninstallEntry(bool useMachineHive, string targetExe, string installDir, string version)
    {
        // Remove a stale entry from the other hive so Apps & features never lists two copies.
        RegistryKey staleBase = useMachineHive ? Registry.CurrentUser : Registry.LocalMachine;
        try
        {
            using RegistryKey? stale = staleBase.OpenSubKey(UninstallKeyPath, true);
            if (stale != null) staleBase.DeleteSubKeyTree(UninstallKeyPath, false);
        }
        catch { /* ignore */ }

        RegistryKey hive = useMachineHive ? Registry.LocalMachine : Registry.CurrentUser;
        using RegistryKey key = hive.CreateSubKey(UninstallKeyPath, true);
        key.SetValue("DisplayName", ProductName, RegistryValueKind.String);
        key.SetValue("DisplayVersion", version, RegistryValueKind.String);
        key.SetValue("Publisher", "TVToDesk", RegistryValueKind.String);
        key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
        key.SetValue("DisplayIcon", targetExe + ",0", RegistryValueKind.String);
        key.SetValue("UninstallString", $"\"{targetExe}\" --uninstall", RegistryValueKind.String);
        key.SetValue("QuietUninstallString", $"\"{targetExe}\" --uninstall --yes --silent", RegistryValueKind.String);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        long sizeKb = (long)Math.Ceiling(new FileInfo(targetExe).Length / 1024.0);
        key.SetValue("EstimatedSize", unchecked((int)Math.Min(int.MaxValue, sizeKb)), RegistryValueKind.DWord);
    }

    private static void ReadFirewallPorts(out int discovery, out int control, out int video, out int audio)
    {
        discovery = 47820;
        control = 47821;
        video = 47822;
        audio = 47823;
        try
        {
            if (!File.Exists(HostConfig.DefaultPath)) return;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(HostConfig.DefaultPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            int Read(string name, int fallback)
            {
                foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.Number &&
                        prop.Value.TryGetInt32(out int v) && v >= 1024 && v <= 65535)
                        return v;
                }
                return fallback;
            }
            discovery = Read("discoveryPort", discovery);
            control = Read("controlPort", control);
            video = Read("videoPort", video);
            audio = Read("audioPort", audio);
        }
        catch { /* fall back to defaults */ }
    }

    private static bool ConfigureFirewall(bool removeOnly, out string message)
    {
        message = "";
        string script;
        if (removeOnly)
        {
            script = "$g='TVToDesk Host'; " +
                     "Get-NetFirewallRule -Group $g -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue";
        }
        else
        {
            ReadFirewallPorts(out int disc, out int ctrl, out int video, out int audio);
            const string desc = "TVToDesk Host LAN remote desktop (UDP discovery / TCP control, video, audio; local subnet only).";
            script =
                "$g='TVToDesk Host'; " +
                "Get-NetFirewallRule -Group $g -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue; " +
                $"New-NetFirewallRule -DisplayName 'TVToDesk Host - Discovery (UDP)' -Group $g -Direction Inbound -Action Allow -Protocol UDP -LocalPort {disc} -Profile Any -RemoteAddress LocalSubnet -Program Any -Description '{desc}' | Out-Null; " +
                $"New-NetFirewallRule -DisplayName 'TVToDesk Host - Control (TCP)' -Group $g -Direction Inbound -Action Allow -Protocol TCP -LocalPort {ctrl} -Profile Any -RemoteAddress LocalSubnet -Program Any -Description '{desc}' | Out-Null; " +
                $"New-NetFirewallRule -DisplayName 'TVToDesk Host - Video (TCP)' -Group $g -Direction Inbound -Action Allow -Protocol TCP -LocalPort {video} -Profile Any -RemoteAddress LocalSubnet -Program Any -Description '{desc}' | Out-Null; " +
                $"New-NetFirewallRule -DisplayName 'TVToDesk Host - Audio (TCP)' -Group $g -Direction Inbound -Action Allow -Protocol TCP -LocalPort {audio} -Profile Any -RemoteAddress LocalSubnet -Program Any -Description '{desc}' | Out-Null";
            message = $"UDP {disc}，TCP {ctrl}/{video}/{audio}（仅允许本地子网访问）";
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(script);
            using Process? p = Process.Start(psi);
            if (p == null)
            {
                if (removeOnly) message = "无法启动 PowerShell";
                return false;
            }
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(20000))
            {
                try { p.Kill(true); } catch { /* ignore */ }
                message = "命令执行超时";
                return false;
            }
            if (p.ExitCode != 0)
            {
                message = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    private static int Elevate(string[] args, Ui ui, string action)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            ui.Line($"{action}失败: 无法确定当前程序路径");
            ui.Finish(false, "TVToDesk Host");
            return 1;
        }
        ui.Line($"需要管理员权限（写入 C:\\Program Files\\TVToDesk、配置防火墙与卸载项），正在请求 UAC 授权…");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = BuildArguments(args),
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.CurrentDirectory,
            };
            using Process? child = Process.Start(psi);
            if (child == null) throw new InvalidOperationException("无法启动提权进程");
            child.WaitForExit();
            return child.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            ui.Line($"未获得管理员权限，{action}已取消。可改用 -PerUser 安装到 C:\\TVToDesk（无需管理员权限）。");
            ui.Finish(false, "TVToDesk Host");
            return 1;
        }
        catch (Exception ex)
        {
            ui.Line($"请求管理员权限失败: {ex.Message}");
            ui.Finish(false, "TVToDesk Host");
            return 1;
        }
    }

    private static string BuildArguments(IEnumerable<string> args) =>
        string.Join(" ", args.Select(QuoteArgument));

    private static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && arg.All(c => !char.IsWhiteSpace(c) && c != '"')) return arg;
        var sb = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                sb.Append('\\', backslashes);
                backslashes = 0;
                sb.Append(c);
            }
        }
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    private static bool HasFlag(string[] args, params string[] names) =>
        args.Any(a => names.Any(n => string.Equals(a, n, StringComparison.OrdinalIgnoreCase)));

    private static string? GetOption(string[] args, params string[] names)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (names.Any(n => string.Equals(args[i], n, StringComparison.OrdinalIgnoreCase)))
                return args[i + 1];
        return null;
    }

    private sealed class Ui
    {
        private readonly bool _console;
        private readonly bool _silent;
        private readonly StringBuilder _log = new();

        public Ui(bool consoleOutput, bool silent)
        {
            _console = consoleOutput;
            _silent = silent;
        }

        public void Line(string text)
        {
            if (_silent) return;
            _log.AppendLine(text);
            if (_console) Console.WriteLine(text);
        }

        public void Finish(bool ok, string title)
        {
            if (_silent || _console) return;
            try
            {
                MessageBox.Show(_log.ToString().TrimEnd(), title, MessageBoxButtons.OK,
                    ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
            }
            catch { /* ignore */ }
        }
    }
}

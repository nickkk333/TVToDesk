using System.Text;

namespace TVToDesk.Host;

/// <summary>Thread-safe logger: console (when attached) + rolling file at %AppData%\TVToDesk\host.log.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private const long MaxFileBytes = 2 * 1024 * 1024;

    public static string DirectoryPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TVToDesk");

    public static string FilePath { get; } = Path.Combine(DirectoryPath, "host.log");

    public static void Info(string message) => Write(ConsoleColor.Gray, "INFO", message);
    public static void Ok(string message) => Write(ConsoleColor.Green, " OK ", message);
    public static void Warn(string message) => Write(ConsoleColor.Yellow, "WARN", message);
    public static void Error(string message) => Write(ConsoleColor.Red, "ERR ", message);

    public static void Raw(string message, ConsoleColor color = ConsoleColor.Gray)
    {
        lock (Gate)
        {
            try
            {
                Console.ForegroundColor = color;
                Console.WriteLine(message);
                Console.ResetColor();
            }
            catch
            {
                try { Console.WriteLine(message); } catch { /* no console attached */ }
            }
            AppendFile($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}");
        }
    }

    private static void Write(ConsoleColor color, string level, string message)
    {
        lock (Gate)
        {
            try
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write($"[{DateTime.Now:HH:mm:ss}] ");
                Console.ForegroundColor = color;
                Console.Write($"{level} ");
                Console.ResetColor();
                Console.WriteLine(message);
            }
            catch
            {
                try { Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {level} {message}"); } catch { /* no console attached */ }
            }
            AppendFile($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {level} {message}");
        }
    }

    private static void AppendFile(string line)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            try
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxFileBytes)
                {
                    File.Move(FilePath, FilePath + ".1", true);
                }
            }
            catch { /* rotation is best effort */ }
            File.AppendAllText(FilePath, line + Environment.NewLine, Utf8NoBom);
        }
        catch { /* logging must never crash the host */ }
    }

    /// <summary>Creates the log file if it does not exist yet so it can be opened in an editor.</summary>
    public static void EnsureFile()
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            if (!File.Exists(FilePath)) File.WriteAllText(FilePath, "", Utf8NoBom);
        }
        catch { /* ignore */ }
    }
}

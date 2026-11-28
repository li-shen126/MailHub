using System.Text;

namespace MailHub.Services;

/// <summary>极简文件日志，方便排查同步问题。</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static string? _file;

    public static void Init(string directory)
    {
        Directory.CreateDirectory(directory);
        _file = Path.Combine(directory, "mailhub.log");
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null)
        => Write("ERROR", ex is null ? message : $"{message}: {ex.GetType().Name} {ex.Message}\n{ex.StackTrace}");

    private static void Write(string level, string message)
    {
        if (_file is null) return;
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
        lock (Gate)
        {
            try
            {
                File.AppendAllText(_file, line, Encoding.UTF8);
                var info = new FileInfo(_file);
                if (info.Exists && info.Length > 2 * 1024 * 1024) File.Delete(_file);
            }
            catch
            {
                // 日志失败不影响主流程
            }
        }
    }
}

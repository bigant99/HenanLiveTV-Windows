using System.IO;
using System.Text;

namespace HenanLiveTV.Core;

/// <summary>轻量本地日志：只写本机文件，不上传，保留 7 天。</summary>
public static class Logger
{
    private static readonly object Gate = new();
    private static bool _ready;

    public static void Init()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            _ready = true;
            Cleanup();
        }
        catch
        {
            _ready = false;
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null)
    {
        var text = ex == null ? message : message + Environment.NewLine + ex;
        Write("ERROR", text);
    }

    public static void Write(string level, string message)
    {
        if (!_ready) return;
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
            lock (Gate)
            {
                File.AppendAllText(Path.Combine(AppPaths.LogDir, $"app-{DateTime.Now:yyyyMMdd}.log"), line, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    public static void SaveCrash(string detail)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            File.WriteAllText(AppPaths.CrashFile, detail, Encoding.UTF8);
        }
        catch
        {
            // 忽略
        }
    }

    /// <summary>读取并清除上次崩溃日志。</summary>
    public static string? TakeCrashLog()
    {
        try
        {
            if (!File.Exists(AppPaths.CrashFile)) return null;
            var text = File.ReadAllText(AppPaths.CrashFile, Encoding.UTF8);
            File.Delete(AppPaths.CrashFile);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    private static void Cleanup()
    {
        try
        {
            var limit = DateTime.Now.AddDays(-7);
            foreach (var file in Directory.GetFiles(AppPaths.LogDir, "app-*.log"))
            {
                if (File.GetLastWriteTime(file) < limit) File.Delete(file);
            }
        }
        catch
        {
            // 忽略
        }
    }
}

using System.IO;

namespace HenanLiveTV.Core;

/// <summary>应用数据与运行目录。用户数据全部保存在本机，不上传。</summary>
public static class AppPaths
{
    public const string AppName = "河南电视直播";

    public static string BaseDir { get; private set; } = AppContext.BaseDirectory;

    public static string DataDir { get; private set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HenanLiveTV");

    public static string LogDir => Path.Combine(DataDir, "logs");

    public static string UpdateDir => Path.Combine(DataDir, "update");

    public static string BuiltinSource => Path.Combine(BaseDir, "assets", "henan_telecom.m3u");

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");

    public static string SourcesFile => Path.Combine(DataDir, "sources.json");

    public static string LineHealthFile => Path.Combine(DataDir, "line_health.json");

    public static string PreferredFile => Path.Combine(DataDir, "preferred_lines.json");

    public static string CrashFile => Path.Combine(LogDir, "crash_last.log");

    public static void Init()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(LogDir);
            Directory.CreateDirectory(UpdateDir);
        }
        catch (Exception ex)
        {
            Logger.Error("初始化数据目录失败", ex);
        }
    }

    /// <summary>以 exe 所在目录作为安装目录（便携部署）。</summary>
    public static string InstallDir => BaseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static string ExePath => Path.Combine(InstallDir, "HenanLiveTV.exe");
}

using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HenanLiveTV.Core;

public sealed class AppSettings
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Linux; Android 12; SmartTV) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    public string UserAgent { get; set; } = DefaultUserAgent;

    /// <summary>启动后自动播放上次观看的频道。</summary>
    public bool AutoPlayLast { get; set; } = true;

    /// <summary>进入播放时全屏。</summary>
    public bool StartFullscreen { get; set; } = true;

    public bool KeyHintShown { get; set; }

    public int Volume { get; set; } = 100;

    public string LastChannelName { get; set; } = "";
    public string LastChannelGroup { get; set; } = "";
    public string LastChannelUrl { get; set; } = "";

    public double WindowWidth { get; set; } = 1180;
    public double WindowHeight { get; set; } = 760;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }

    public long LastUpdateCheck { get; set; }

    [JsonIgnore]
    public string EffectiveUserAgent =>
        string.IsNullOrWhiteSpace(UserAgent) ? DefaultUserAgent : UserAgent.Trim();
}

public static class SettingsStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                {
                    var json = File.ReadAllText(AppPaths.SettingsFile);
                    Current = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
                }
            }
            catch (Exception ex)
            {
                Logger.Error("读取设置失败，使用默认设置", ex);
                try
                {
                    File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".bad", true);
                }
                catch
                {
                    // 忽略
                }
                Current = new AppSettings();
            }
        }
    }

    public static void Save()
    {
        lock (Gate)
        {
            try
            {
                var json = JsonSerializer.Serialize(Current, Options);
                var temp = AppPaths.SettingsFile + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, AppPaths.SettingsFile, true);
            }
            catch (Exception ex)
            {
                Logger.Error("保存设置失败", ex);
            }
        }
    }

    public static void SetLastPlayed(Channel channel)
    {
        Current.LastChannelName = Clean(channel.Name);
        Current.LastChannelGroup = Clean(channel.DisplayGroup);
        Current.LastChannelUrl = Clean(channel.Url);
        Save();
    }

    /// <summary>去掉控制字符，避免损坏 JSON 与界面显示。</summary>
    private static string Clean(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var chars = value.Where(c => c >= ' ' || c == '\t').ToArray();
        return new string(chars);
    }
}

using System.IO;
using System.Text.Json;
using HenanLiveTV.Core;

namespace HenanLiveTV;

/// <summary>频道收藏，按「分组|频道名」记录，保存在本机。</summary>
public static class Favorites
{
    private static readonly object Gate = new();
    private static HashSet<string> _set = new(StringComparer.Ordinal);
    private static bool _loaded;

    private static string FilePath => Path.Combine(AppPaths.DataDir, "favorites.json");

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            var json = File.ReadAllText(FilePath);
            var list = JsonSerializer.Deserialize<List<string>>(json);
            if (list != null) _set = new HashSet<string>(list, StringComparer.Ordinal);
        }
        catch (Exception ex)
        {
            Logger.Warn("读取收藏失败：" + ex.Message);
        }
    }

    public static string Key(Channel channel) => channel.DisplayGroup + "|" + channel.Name;

    public static bool IsFavorite(Channel channel)
    {
        lock (Gate)
        {
            EnsureLoaded();
            return _set.Contains(Key(channel));
        }
    }

    /// <summary>切换收藏，返回切换后是否为收藏状态。</summary>
    public static bool Toggle(Channel channel)
    {
        lock (Gate)
        {
            EnsureLoaded();
            var key = Key(channel);
            var added = !_set.Remove(key);
            if (added) _set.Add(key);
            SaveLocked();
            return added;
        }
    }

    private static void SaveLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_set.ToList());
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, FilePath, true);
        }
        catch (Exception ex)
        {
            Logger.Warn("保存收藏失败：" + ex.Message);
        }
    }
}

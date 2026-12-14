using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HenanLiveTV.Core;

/// <summary>
/// 线路健康记录：每条地址最近一次成功 / 失败时间。
/// 切台时优先选择最近可用的线路，避开刚失败的线路。
/// </summary>
public static class LineHealth
{
    private const long RecentOkMs = 15 * 60 * 1000L;
    private const int MaxEntries = 800;
    private const int SaveThreshold = 12;

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static Dictionary<string, long[]> _map = new(StringComparer.Ordinal);
    private static bool _loaded;
    private static int _changes;

    private sealed class Entry
    {
        public long Ok { get; set; }
        public long Fail { get; set; }
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(AppPaths.LineHealthFile)) return;
            var json = File.ReadAllText(AppPaths.LineHealthFile);
            var data = JsonSerializer.Deserialize<Dictionary<string, Entry>>(json, Options);
            if (data != null)
            {
                _map = data.ToDictionary(p => p.Key, p => new[] { p.Value.Ok, p.Value.Fail },
                    StringComparer.Ordinal);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("读取线路健康记录失败：" + ex.Message);
            _map = new Dictionary<string, long[]>(StringComparer.Ordinal);
        }
    }

    public static bool IsRecentlyOk(string url)
    {
        lock (Gate)
        {
            EnsureLoaded();
            if (!_map.TryGetValue(url, out var state)) return false;
            return state[0] > 0 && state[0] >= state[1] &&
                   DateTimeOffset.Now.ToUnixTimeMilliseconds() - state[0] < RecentOkMs;
        }
    }

    public static long LastFail(string url)
    {
        lock (Gate)
        {
            EnsureLoaded();
            return _map.TryGetValue(url, out var state) ? state[1] : 0L;
        }
    }

    public static void MarkOk(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        lock (Gate)
        {
            EnsureLoaded();
            _map[url] = new[] { DateTimeOffset.Now.ToUnixTimeMilliseconds(), 0L };
            SaveLocked(force: true);
        }
    }

    public static void MarkFail(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        lock (Gate)
        {
            EnsureLoaded();
            var current = _map.TryGetValue(url, out var state) ? state : new[] { 0L, 0L };
            _map[url] = new[] { current[0], DateTimeOffset.Now.ToUnixTimeMilliseconds() };
            _changes++;
            if (_changes >= SaveThreshold) SaveLocked(force: true);
        }
    }

    private static void SaveLocked(bool force)
    {
        if (!force && _changes < SaveThreshold) return;
        try
        {
            if (_map.Count > MaxEntries)
            {
                var keep = _map.OrderByDescending(p => Math.Max(p.Value[0], p.Value[1]))
                    .Take(MaxEntries / 2)
                    .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                _map = keep;
            }

            var data = _map.ToDictionary(p => p.Key, p => new Entry { Ok = p.Value[0], Fail = p.Value[1] },
                StringComparer.Ordinal);
            var json = JsonSerializer.Serialize(data, Options);
            var temp = AppPaths.LineHealthFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, AppPaths.LineHealthFile, true);
            _changes = 0;
        }
        catch (Exception ex)
        {
            Logger.Warn("保存线路健康记录失败：" + ex.Message);
        }
    }
}

/// <summary>每个「分组|频道名」上次成功播放的地址，用于下次直接命中。</summary>
public static class PreferredLines
{
    private const int MaxEntries = 600;

    private static readonly object Gate = new();
    private static Dictionary<string, string> _map = new(StringComparer.Ordinal);
    private static bool _loaded;

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(AppPaths.PreferredFile)) return;
            var json = File.ReadAllText(AppPaths.PreferredFile);
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (data != null) _map = new Dictionary<string, string>(data, StringComparer.Ordinal);
        }
        catch (Exception ex)
        {
            Logger.Warn("读取首选线路失败：" + ex.Message);
            _map = new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    public static string Key(Channel channel) => channel.DisplayGroup + "|" + channel.Name;

    public static string? Get(string key)
    {
        lock (Gate)
        {
            EnsureLoaded();
            return _map.TryGetValue(key, out var url) && !string.IsNullOrWhiteSpace(url) ? url : null;
        }
    }

    public static void Set(string key, string url)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(url)) return;
        lock (Gate)
        {
            EnsureLoaded();
            if (_map.Count > MaxEntries)
            {
                var keep = _map.Take(MaxEntries / 2).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                _map = keep;
            }
            _map[key] = url;
            try
            {
                var json = JsonSerializer.Serialize(_map);
                var temp = AppPaths.PreferredFile + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, AppPaths.PreferredFile, true);
            }
            catch (Exception ex)
            {
                Logger.Warn("保存首选线路失败：" + ex.Message);
            }
        }
    }
}

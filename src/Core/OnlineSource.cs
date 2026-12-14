using System.IO;
using System.Text;
using System.Text.Json;

namespace HenanLiveTV.Core;

/// <summary>
/// 在线直播源：从公开仓库拉取按运营商分类（电信 / 联通 / 移动）的源清单与源文件。
/// 只读取公开的纯文本清单与列表，不上传任何数据、不携带设备标识。
/// 清单与文件均有多个镜像，主域名不可达时自动换下一个。
/// </summary>
public static class OnlineSource
{
    private const string Repo = "bigant99/HenanLiveTV-update";
    private const string Branch = "main";
    private const string RecordFile = "online_sources.json";

    public sealed class Item
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "在线源";
        public string FileName { get; set; } = "";
        public int Channels { get; set; }
        public string Updated { get; set; } = "";
        public string Note { get; set; } = "";
    }

    public static string SourcesDir => Path.Combine(AppPaths.DataDir, "sources");

    private static string[] Mirrors(string path) => new[]
    {
        $"https://raw.githubusercontent.com/{Repo}/{Branch}/{path}",
        $"https://cdn.jsdelivr.net/gh/{Repo}@{Branch}/{path}",
        $"https://ghproxy.net/https://raw.githubusercontent.com/{Repo}/{Branch}/{path}"
    };

    public static string LocalNameOf(Item item) => "online_" + item.Key + ".txt";

    public static string LocalPathOf(string fileName) => Path.Combine(SourcesDir, fileName);

    /// <summary>拉取源清单。全部镜像失败返回 null。</summary>
    public static async Task<List<Item>?> FetchManifestAsync(string userAgent,
        CancellationToken cancellationToken = default)
    {
        foreach (var url in Mirrors("sources/manifest.json"))
        {
            try
            {
                var bytes = await NetClient.FetchBytesAsync(url, userAgent, 8000, cancellationToken)
                    .ConfigureAwait(false);
                var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (!root.TryGetProperty("items", out var array) || array.ValueKind != JsonValueKind.Array)
                    continue;

                var list = new List<Item>();
                foreach (var element in array.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.Object) continue;
                    var key = ReadString(element, "key");
                    var file = ReadString(element, "file");
                    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(file)) continue;

                    var name = ReadString(element, "name");
                    list.Add(new Item
                    {
                        Key = key.Trim(),
                        Name = string.IsNullOrWhiteSpace(name) ? "在线源" : name.Trim(),
                        FileName = file.Trim(),
                        Channels = (int)ReadLong(element, "channels"),
                        Updated = ReadString(element, "updated") ?? "",
                        Note = ReadString(element, "note") ?? ""
                    });
                }

                if (list.Count > 0)
                {
                    Logger.Info("在线源清单获取成功：" + url);
                    return list;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("在线源清单失败（" + url + "）：" + ex.Message);
            }
        }
        return null;
    }

    /// <summary>下载某个在线源。全部镜像失败返回 null。</summary>
    public static async Task<string?> DownloadAsync(Item item, string userAgent,
        CancellationToken cancellationToken = default)
    {
        foreach (var url in Mirrors("sources/" + item.FileName))
        {
            try
            {
                var bytes = await NetClient.FetchBytesAsync(url, userAgent, 20000, cancellationToken)
                    .ConfigureAwait(false);
                if (bytes.Length < 64) continue;
                var text = M3uParser.DecodeBytes(bytes);
                if (string.IsNullOrWhiteSpace(text)) continue;
                // 至少要有几行像地址的内容，避免把错误页当成源
                if (!text.Contains("://", StringComparison.Ordinal)) continue;
                Logger.Info("在线源下载成功：" + url + "（" + text.Length + " 字符）");
                return text;
            }
            catch (Exception ex)
            {
                Logger.Warn("在线源下载失败（" + url + "）：" + ex.Message);
            }
        }
        return null;
    }

    public static void Save(Item item, string text)
    {
        Directory.CreateDirectory(SourcesDir);
        var target = LocalPathOf(LocalNameOf(item));
        var temp = target + ".part";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, target, true);
        SaveRecord(item);
    }

    public static bool Exists(Item item)
    {
        try
        {
            var file = LocalPathOf(LocalNameOf(item));
            return File.Exists(file) && new FileInfo(file).Length > 64;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>本机记录的该在线源更新时间（用于显示“已下载 / 更新于…”）。</summary>
    public static string LastUpdate(string key)
    {
        try
        {
            var records = ReadRecords();
            return records.TryGetValue(key, out var value) ? value : "";
        }
        catch
        {
            return "";
        }
    }

    private static void SaveRecord(Item item)
    {
        lock (Gate)
        {
            var records = ReadRecords();
            records[item.Key] = item.Updated;
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                var json = JsonSerializer.Serialize(records);
                var temp = Path.Combine(AppPaths.DataDir, RecordFile + ".tmp");
                File.WriteAllText(temp, json);
                File.Move(temp, Path.Combine(AppPaths.DataDir, RecordFile), true);
            }
            catch (Exception ex)
            {
                Logger.Warn("保存在线源记录失败：" + ex.Message);
            }
        }
    }

    private static readonly object Gate = new();

    private static Dictionary<string, string> ReadRecords()
    {
        try
        {
            var path = Path.Combine(AppPaths.DataDir, RecordFile);
            if (!File.Exists(path)) return new Dictionary<string, string>();
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ??
                   new Dictionary<string, string>();
        }
        catch
        {
            return new Dictionary<string, string>();
        }
    }

    private static string? ReadString(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static long ReadLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number))
            return number;
        return 0;
    }
}

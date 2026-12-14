using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HenanLiveTV.Core;

public sealed class SourceDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = SourceStore.KindUrl;
    public string Location { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool Builtin { get; set; }

    public string TypeLabel => Kind switch
    {
        SourceStore.KindAsset => "内置",
        SourceStore.KindUrl => "网址",
        SourceStore.KindText => "文件",
        SourceStore.KindFile => "在线",
        _ => Kind
    };
}

public sealed class SourceResult
{
    public required SourceDef Def { get; init; }
    public List<Channel> Channels { get; init; } = new();
    public string Format { get; init; } = "-";
    public string? Error { get; init; }
    public string Detail { get; init; } = "";

    public string StatusText => Error == null
        ? (Def.Enabled ? Detail : "已停用")
        : "加载失败：" + Error;
}

/// <summary>
/// 直播源仓库：内置源（assets 中的河南电信源）+ 用户自定义源。
/// 用户源保存在本机 %APPDATA%\HenanLiveTV\sources.json，不上传。
/// </summary>
public sealed class SourceStore
{
    public const string BuiltinId = "builtin_henan";
    public const string BuiltinName = "河南电信直播源";
    public const string KindAsset = "asset";
    public const string KindUrl = "url";
    public const string KindText = "text";
    public const string KindFile = "file";

    private readonly object _gate = new();
    private readonly JsonSerializerOptions _options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private sealed class SourcesFile
    {
        public bool BuiltinEnabled { get; set; } = true;
        public List<SourceDef> UserSources { get; set; } = new();
    }

    public sealed class LoadResult
    {
        public List<Channel> Channels { get; set; } = new();
        public List<SourceResult> Results { get; set; } = new();
    }

    public SourceStore()
    {
        EnsureLoaded();
    }

    private SourcesFile _file = new();
    private bool _loaded;

    private void EnsureLoaded()
    {
        lock (_gate)
        {
            if (_loaded) return;
            try
            {
                if (File.Exists(AppPaths.SourcesFile))
                {
                    var json = File.ReadAllText(AppPaths.SourcesFile);
                    _file = JsonSerializer.Deserialize<SourcesFile>(json, _options) ?? new SourcesFile();
                }
            }
            catch (Exception ex)
            {
                Logger.Error("读取自定义源失败", ex);
                _file = new SourcesFile();
            }
            _loaded = true;
        }
    }

    private void SaveLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_file, _options);
            var temp = AppPaths.SourcesFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, AppPaths.SourcesFile, true);
        }
        catch (Exception ex)
        {
            Logger.Error("保存自定义源失败", ex);
        }
    }

    public bool BuiltinEnabled
    {
        get
        {
            lock (_gate)
            {
                EnsureLoaded();
                return _file.BuiltinEnabled;
            }
        }
    }

    public void SetBuiltinEnabled(bool value)
    {
        lock (_gate)
        {
            EnsureLoaded();
            _file.BuiltinEnabled = value;
            SaveLocked();
        }
    }

    public List<SourceDef> UserSources()
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _file.UserSources.Select(Clone).ToList();
        }
    }

    private static SourceDef Clone(SourceDef s) => new()
    {
        Id = s.Id,
        Name = s.Name,
        Kind = s.Kind,
        Location = s.Location,
        Enabled = s.Enabled,
        Builtin = s.Builtin
    };

    public List<SourceDef> AllSources()
    {
        var list = new List<SourceDef>
        {
            new()
            {
                Id = BuiltinId,
                Name = BuiltinName,
                Kind = KindAsset,
                Location = AppPaths.BuiltinSource,
                Enabled = BuiltinEnabled,
                Builtin = true
            }
        };
        list.AddRange(UserSources());
        return list;
    }

    public SourceDef AddSource(string name, string kind, string location)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var def = new SourceDef
            {
                Id = "u" + DateTimeOffset.Now.ToUnixTimeMilliseconds().ToString("x"),
                Name = string.IsNullOrWhiteSpace(name) ? "自定义源" : name.Trim(),
                Kind = kind,
                Location = location,
                Enabled = true
            };
            _file.UserSources.Add(def);
            SaveLocked();
            return Clone(def);
        }
    }

    public void Update(SourceDef def)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var index = _file.UserSources.FindIndex(s => s.Id == def.Id);
            if (index < 0) return;
            _file.UserSources[index] = Clone(def);
            SaveLocked();
        }
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var target = _file.UserSources.FirstOrDefault(s => s.Id == id);
            _file.UserSources.RemoveAll(s => s.Id == id);
            SaveLocked();

            // 在线源删除时顺带清理本地文件，避免残留
            if (target != null && target.Kind == KindFile && !string.IsNullOrWhiteSpace(target.Location))
            {
                try
                               {
                    var path = OnlineSource.LocalPathOf(target.Location);
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception ex)
                {
                    Logger.Warn("删除在线源文件失败：" + ex.Message);
                }
            }
        }
    }

    public bool Rename(string id, string name)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var item = _file.UserSources.FirstOrDefault(s => s.Id == id);
            if (item == null) return false;
            item.Name = string.IsNullOrWhiteSpace(name) ? "自定义源" : name.Trim();
            SaveLocked();
            return true;
        }
    }

    /// <summary>
    /// 新增或更新一个在线源（下载后保存在数据目录）。已存在时保留开关状态。
    /// </summary>
    public SourceDef UpsertFileSource(string id, string name, string fileName)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var index = _file.UserSources.FindIndex(s => s.Id == id);
            if (index >= 0)
            {
                var old = _file.UserSources[index];
                old.Name = string.IsNullOrWhiteSpace(name) ? old.Name : name.Trim();
                old.Kind = KindFile;
                old.Location = fileName;
                SaveLocked();
                return Clone(old);
            }

            var def = new SourceDef
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(name) ? "在线源" : name.Trim(),
                Kind = KindFile,
                Location = fileName,
                Enabled = true
            };
            _file.UserSources.Add(def);
            SaveLocked();
            return Clone(def);
        }
    }

    public async Task<LoadResult> LoadAllAsync(string userAgent, CancellationToken cancellationToken = default)
    {
        var defs = AllSources();
        var result = new LoadResult();

        // 保持源顺序，同时并发拉取，减少等待
        var tasks = defs.Select(def => LoadOneAsync(def, userAgent, cancellationToken)).ToArray();
        var loaded = await Task.WhenAll(tasks).ConfigureAwait(false);

        foreach (var item in loaded)
        {
            result.Results.Add(item);
            result.Channels.AddRange(item.Channels);
        }
        return result;
    }

    public async Task<SourceResult> LoadOneAsync(SourceDef def, string userAgent,
        CancellationToken cancellationToken = default)
    {
        if (!def.Enabled)
        {
            return new SourceResult { Def = def, Format = "-", Error = null, Detail = "已停用" };
        }

        try
        {
            byte[] bytes = def.Kind switch
            {
                KindAsset => await File.ReadAllBytesAsync(def.Location, cancellationToken).ConfigureAwait(false),
                KindText => Encoding.UTF8.GetBytes(def.Location),
                KindFile => await File.ReadAllBytesAsync(OnlineSource.LocalPathOf(def.Location), cancellationToken)
                    .ConfigureAwait(false),
                _ => await NetClient.FetchBytesAsync(def.Location, userAgent, 10000, cancellationToken)
                    .ConfigureAwait(false)
            };

            var text = M3uParser.DecodeBytes(bytes);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new SourceResult { Def = def, Format = "-", Error = "内容为空", Detail = "内容为空" };
            }

            var parsed = M3uParser.Parse(text, def.Name, def.Id);
            if (parsed.Channels.Count == 0)
            {
                return new SourceResult
                {
                    Def = def,
                    Format = parsed.Format,
                    Error = "未解析到频道",
                    Detail = parsed.Issues.FirstOrDefault() ?? "无法识别的格式"
                };
            }

            return new SourceResult
            {
                Def = def,
                Channels = parsed.Channels,
                Format = parsed.Format,
                Error = null,
                Detail = parsed.Channels.Count + " 个频道"
            };
        }
        catch (Exception ex)
        {
            var msg = NetClient.FriendlyError(ex);
            Logger.Warn($"源 {def.Name} 加载失败：{msg}");
            return new SourceResult { Def = def, Format = "-", Error = msg, Detail = msg };
        }
    }
}

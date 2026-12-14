namespace HenanLiveTV.Core;

/// <summary>一个可播放的频道条目。同名同分组的多条记录视为同一台标的多条线路。</summary>
public sealed record Channel(string Name, string Url, string Group, string SourceId, string? Logo = null)
{
    public string DisplayGroup => string.IsNullOrWhiteSpace(Group) ? "未分组" : Group;
}

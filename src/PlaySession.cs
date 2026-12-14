using HenanLiveTV.Core;

namespace HenanLiveTV;

/// <summary>主界面与播放页之间传递当前频道列表。</summary>
public static class PlaySession
{
    public static List<Channel> AllChannels { get; set; } = new();
    public static List<Channel> Channels { get; set; } = new();
    public static int Index { get; set; }
}

/// <summary>频道列表项：界面展示用的轻量包装。</summary>
public sealed class ChannelRow
{
    public required Channel Channel { get; init; }
    public string Name => Channel.Name;
    public string GroupLabel => Channel.DisplayGroup;
    public string Detail { get; init; } = "";
    public bool IsFavorite { get; init; }
    public bool IsCurrent { get; init; }
    public string Url => Channel.Url;
}

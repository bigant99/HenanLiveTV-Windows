using LibVLCSharp.Shared;

namespace HenanLiveTV.Core;

/// <summary>LibVLC 播放引擎封装：处理 HLS/FLV/MP4/RTSP/RTMP 等直播流。</summary>
public sealed class VlcEngine : IDisposable
{
    private LibVLC? _libVlc;
    private MediaPlayer? _player;
    private bool _disposed;
    private volatile bool _suppressEvents;

    public event Action? Playing;
    public event Action? Buffering;
    public event Action<string>? Failed;
    public event Action? EndReached;

    public VlcEngine(string userAgent, int networkCachingMs = 1500)
    {
        LibVLCSharp.Shared.Core.Initialize();

        var ua = string.IsNullOrWhiteSpace(userAgent) ? "HenanLiveTV/1.0" : userAgent;
        _libVlc = new LibVLC(
            "--no-video-title-show",
            "--no-snapshot-preview",
            "--quiet",
            "--avcodec-hw=any",
            "--network-caching=" + Math.Clamp(networkCachingMs, 300, 10000),
            "--live-caching=" + Math.Clamp(networkCachingMs, 300, 10000),
            "--http-user-agent=" + ua
        );

        _player = new MediaPlayer(_libVlc);
        _player.EncounteredError += (_, _) =>
        {
            if (!_suppressEvents) Failed?.Invoke("无法播放该线路（连接失败、地址失效或格式不支持）");
        };
        _player.EndReached += (_, _) =>
        {
            if (!_suppressEvents) EndReached?.Invoke();
        };
        _player.Playing += (_, _) =>
        {
            if (!_suppressEvents) Playing?.Invoke();
        };
        _player.Buffering += (_, e) =>
        {
            if (!_suppressEvents && e.Cache < 100) Buffering?.Invoke();
        };
    }

    public MediaPlayer? Player => _player;

    public int Volume
    {
        get => _player?.Volume ?? 100;
        set
        {
            if (_player != null) _player.Volume = Math.Clamp(value, 0, 130);
        }
    }

    public void Play(string url)
    {
        if (_player == null || _libVlc == null) return;
        _suppressEvents = true;
        try
        {
            _player.Stop();
        }
        catch
        {
            // 忽略停止异常
        }
        _suppressEvents = false;

        try
        {
            using var media = new Media(_libVlc, url, FromType.FromLocation);
            _player.Play(media);
        }
        catch (Exception ex)
        {
            Logger.Error("VLC 播放失败：" + url, ex);
            Failed?.Invoke("播放器无法打开该地址");
        }
    }

    public void Stop()
    {
        if (_player == null) return;
        _suppressEvents = true;
        try
        {
            _player.Stop();
        }
        catch
        {
            // 忽略
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _player?.Stop();
        }
        catch
        {
            // 忽略
        }
        _player?.Dispose();
        _player = null;
        _libVlc?.Dispose();
        _libVlc = null;
    }
}

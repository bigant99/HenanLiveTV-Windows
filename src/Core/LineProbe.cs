using System.Net;
using System.Net.Http;

namespace HenanLiveTV.Core;

/// <summary>
/// 线路可用性探测：对同一台标的多个地址并发发起轻量请求，返回最先响应的可用地址。
/// 非 http(s) 地址（udp/rtp 等）不做探测，直接视为可用。
/// </summary>
public static class LineProbe
{
    public static async Task<string?> ProbeFirstAsync(IReadOnlyList<string> urls, string userAgent, int timeoutMs)
    {
        var targets = urls.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().ToList();
        if (targets.Count == 0) return null;

        var nonHttp = targets.FirstOrDefault(u => !u.StartsWith("http", StringComparison.OrdinalIgnoreCase));
        if (nonHttp != null) return nonHttp;

        using var cts = new CancellationTokenSource();
        var pending = new List<Task<string?>>();
        foreach (var url in targets)
        {
            pending.Add(ProbeAsync(url, userAgent, timeoutMs, cts.Token));
        }

        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs + 800);
        try
        {
            while (pending.Count > 0)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) break;

                var delay = Task.Delay(remaining, cts.Token);
                var finished = await Task.WhenAny(pending.Cast<Task>().Append(delay)).ConfigureAwait(false);
                if (finished is not Task<string?> probe || !pending.Remove(probe)) break;

                if (await probe.ConfigureAwait(false) is { } url)
                {
                    cts.Cancel();
                    return url;
                }
            }
        }
        finally
        {
            cts.Cancel();
        }
        return null;
    }

    private static async Task<string?> ProbeAsync(string url, string userAgent, int timeoutMs,
        CancellationToken outer)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        cts.CancelAfter(timeoutMs);
        try
        {
            var code = await SendAsync(url, userAgent, "HEAD", null, cts.Token).ConfigureAwait(false);
            if (code is 405 or 403 or 400 or 501)
            {
                code = await SendAsync(url, userAgent, "GET", "bytes=0-0", cts.Token).ConfigureAwait(false);
            }
            return code is >= 200 and < 400 ? url : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<int> SendAsync(string url, string userAgent, string method, string? range,
        CancellationToken token)
    {
        using var request = NetClient.CreateRequest(url, userAgent, method);
        if (range != null) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
        using var response = await NetClient.Http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        return (int)response.StatusCode;
    }
}

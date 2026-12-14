using System.IO;
using System.Net;
using System.Net.Http;

namespace HenanLiveTV.Core;

/// <summary>极简 HTTP 客户端：只用于拉取用户填写的直播源与更新清单。</summary>
public static class NetClient
{
    private const int MaxBytes = 8 * 1024 * 1024;

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            UseCookies = false
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public static HttpClient Http => Client;

    public static HttpRequestMessage CreateRequest(string url, string? userAgent, string method = "GET")
    {
        var request = new HttpRequestMessage(new HttpMethod(method), Normalize(url));
        if (!string.IsNullOrWhiteSpace(userAgent))
        {
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        return request;
    }

    public static async Task<byte[]> FetchBytesAsync(string url, string userAgent, int timeoutMs = 10000,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeoutMs);
        using var request = CreateRequest(url, userAgent);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cts.Token).ConfigureAwait(false);
            if (read <= 0) break;
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBytes) break;
        }
        return buffer.ToArray();
    }

    public static string Normalize(string url)
    {
        var text = url.Trim();
        return text.Contains("://", StringComparison.Ordinal) ? text : "http://" + text;
    }

    public static string FriendlyError(Exception ex)
    {
        return ex switch
        {
            TaskCanceledException => "连接超时",
            OperationCanceledException => "连接超时",
            HttpRequestException http when http.StatusCode != null => "HTTP " + (int)http.StatusCode,
            HttpRequestException http when http.InnerException is System.Net.Sockets.SocketException sock =>
                sock.SocketErrorCode switch
                {
                    System.Net.Sockets.SocketError.HostNotFound => "域名解析失败",
                    System.Net.Sockets.SocketError.ConnectionRefused => "无法建立连接",
                    System.Net.Sockets.SocketError.TimedOut => "连接超时",
                    _ => "网络错误：" + sock.SocketErrorCode
                },
            FileNotFoundException => "文件不存在或无权限",
            UnauthorizedAccessException => "没有读取权限",
            _ => string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message.Truncate(80)
        };
    }

    private static string Truncate(this string value, int max)
    {
        return value.Length <= max ? value : value[..max];
    }
}

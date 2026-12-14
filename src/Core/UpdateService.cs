using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HenanLiveTV.Core;

/// <summary>
/// 自动升级：从公开更新仓库读取 update.json，提示新版本；
/// 下载 zip 后校验 SHA-256，再由独立脚本在当前进程退出后替换文件并重启。
/// </summary>
public static class UpdateService
{
    private static readonly string[] Mirrors =
    {
        "https://raw.githubusercontent.com/bigant99/HenanLiveTV-Windows-update/main/update.json",
        "https://cdn.jsdelivr.net/gh/bigant99/HenanLiveTV-Windows-update@main/update.json",
        "https://ghproxy.net/https://raw.githubusercontent.com/bigant99/HenanLiveTV-Windows-update/main/update.json"
    };

    public sealed class UpdateInfo
    {
        public string Version { get; set; } = "";
        public string Notes { get; set; } = "";
        public long Size { get; set; }
        public string Sha256 { get; set; } = "";
        public List<string> Urls { get; set; } = new();
    }

    public static Version CurrentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);

    public static string CurrentVersionName
    {
        get
        {
            var v = CurrentVersion;
            return $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}";
        }
    }

    public static string SizeText(long size) => size <= 0 ? "未知大小" : $"{size / 1048576.0:F1} MB";

    public static async Task<UpdateInfo?> CheckAsync(string userAgent, CancellationToken cancellationToken = default)
    {
        foreach (var mirror in Mirrors)
        {
            try
            {
                var bytes = await NetClient.FetchBytesAsync(mirror, userAgent, 6000, cancellationToken)
                    .ConfigureAwait(false);
                var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                var version = ReadString(root, "version") ?? ReadString(root, "versionName");
                if (string.IsNullOrWhiteSpace(version) || !Version.TryParse(NormalizeVersion(version), out _))
                    continue;

                var info = new UpdateInfo
                {
                    Version = version,
                    Notes = ReadString(root, "notes") ?? ReadString(root, "changelog") ?? "",
                    Size = ReadLong(root, "size"),
                    Sha256 = ReadString(root, "sha256") ?? ""
                };

                foreach (var name in new[] { "downloadUrls", "urls", "zipUrls" })
                {
                    if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (var item in array.EnumerateArray())
                    {
                        var url = item.GetString();
                        if (!string.IsNullOrWhiteSpace(url)) info.Urls.Add(url);
                    }
                    if (info.Urls.Count > 0) break;
                }

                if (info.Urls.Count > 0) return info;
            }
            catch (Exception ex)
            {
                Logger.Warn("检查更新失败（" + mirror + "）：" + ex.Message);
            }
        }
        return null;
    }

    public static bool IsNewer(UpdateInfo info)
    {
        return Version.TryParse(NormalizeVersion(info.Version), out var remote) &&
               remote > CurrentVersion;
    }

    public static async Task<string> DownloadAsync(UpdateInfo info, string userAgent,
        IProgress<int>? progress, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(AppPaths.UpdateDir);
        var safeVersion = new string(info.Version.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_')
            .ToArray());
        var target = Path.Combine(AppPaths.UpdateDir, $"HenanLiveTV-Windows-{safeVersion}.zip");

        var lastError = "下载失败，请检查网络";
        foreach (var url in info.Urls)
        {
            var temp = target + ".part";
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
                await DownloadToFileAsync(url, userAgent, temp, info.Size, progress, cancellationToken)
                    .ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(info.Sha256))
                {
                    var actual = await Sha256Async(temp, cancellationToken).ConfigureAwait(false);
                    if (!actual.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(temp);
                        lastError = "更新包校验失败，已丢弃";
                        continue;
                    }
                }

                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                return target;
            }
            catch (Exception ex)
            {
                lastError = ex.Message.Truncate(100);
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch
                {
                    // 忽略
                }
            }
        }
        throw new IOException(lastError);
    }

    private static async Task DownloadToFileAsync(string url, string userAgent, string file, long total,
        IProgress<int>? progress, CancellationToken cancellationToken)
    {
        using var request = NetClient.CreateRequest(url, userAgent);
        using var response = await NetClient.Http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");

        var length = total > 0 ? total : (response.Content.Headers.ContentLength ?? -1);
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = File.Create(file);
        var buffer = new byte[64 * 1024];
        long written = 0;
        var lastPercent = -1;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            written += read;
            if (length > 0)
            {
                var percent = (int)Math.Clamp(written * 100 / length, 0, 100);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress?.Report(percent);
                }
            }
        }
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (length > 0 && written != length) throw new IOException("文件大小不一致");
        if (written < 1024 * 1024) throw new IOException("更新包不完整");
    }

    private static async Task<string> Sha256Async(string file, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(file);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// 解压更新包并生成替换脚本。调用方随后应立即退出应用。
    /// </summary>
    public static (bool Ok, string Message) ApplyUpdate(string zipPath)
    {
        var installDir = AppPaths.InstallDir;
        try
        {
            var probe = Path.Combine(installDir, ".write_probe");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
        }
        catch (Exception)
        {
            return (false, "安装目录没有写入权限。请把程序放到可写目录，或以管理员身份运行后再更新。");
        }

        try
        {
            var staging = Path.Combine(AppPaths.UpdateDir, "staging-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            ZipFile.ExtractToDirectory(zipPath, staging, true);

            var newExe = Path.Combine(staging, "HenanLiveTV.exe");
            if (!File.Exists(newExe))
            {
                return (false, "更新包内容不完整（缺少 HenanLiveTV.exe）。");
            }

            var script = BuildApplyScript(staging, installDir);
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + encoded,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);
            return (true, "更新脚本已启动，程序将自动关闭并完成替换。");
        }
        catch (Exception ex)
        {
            Logger.Error("启动更新失败", ex);
            return (false, "更新失败：" + ex.Message);
        }
    }

    private static string BuildApplyScript(string source, string target)
    {
        static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
        var exe = Path.Combine(target, "HenanLiveTV.exe");

        return $$"""
            $ErrorActionPreference = 'SilentlyContinue'
            $targetPid = {{Environment.ProcessId}}
            $src = {{Quote(source)}}
            $dst = {{Quote(target)}}
            $exe = {{Quote(exe)}}
            for ($i = 0; $i -lt 90; $i++) {
                if (-not (Get-Process -Id $targetPid)) { break }
                Start-Sleep -Milliseconds 500
            }
            Start-Sleep -Milliseconds 700
            robocopy $src $dst /E /IS /IT /NFL /NDL /NJH /NJS /NP | Out-Null
            Start-Process -FilePath $exe
            Start-Sleep -Seconds 2
            Remove-Item $src -Recurse -Force
            """;
    }

    private static string NormalizeVersion(string version)
    {
        var text = version.Trim().TrimStart('v', 'V');
        var parts = text.Split('.');
        while (parts.Length < 3) text += ".0";
        return text;
    }

    private static string? ReadString(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static long ReadLong(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number)) return number;
        return 0;
    }

    private static string Truncate(this string value, int max)
    {
        return value.Length <= max ? value : value[..max];
    }
}

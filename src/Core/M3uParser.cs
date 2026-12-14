using System.Text;
using System.Text.RegularExpressions;

namespace HenanLiveTV.Core;

/// <summary>
/// 直播源解析器：兼容 M3U/M3U8 与常见 TXT 列表。
///
/// TXT 支持：
///   1) 台名,地址
///   2) 台名|地址1|地址2|地址3   —— 同一台标多条线路
///   3) [分组名] / #GROUP:分组名 —— 单独一行，后续频道归入该分组
///
/// M3U 支持 #EXTM3U、#EXTINF 属性（tvg-name、group-title）、#EXTGRP。
/// 编码自动识别：严格 UTF-8 优先，失败回退 GB18030（GBK）。
/// </summary>
public static class M3uParser
{
    public sealed class ParseResult
    {
        public List<Channel> Channels { get; } = new();
        public string Format { get; set; } = "未知";
        public List<string> Issues { get; } = new();
    }

    private static readonly string[] Schemes =
    {
        "http://", "https://", "rtmp://", "rtmps://", "rtsp://",
        "rtp://", "udp://", "igmp://", "rtp2httpd://", "p3p://"
    };

    private static readonly Regex IpUrl = new(@"^\d{1,3}(\.\d{1,3}){3}(:\d+)?(/.*)?$", RegexOptions.Compiled);
    private static readonly Regex AttrRegex = new("([A-Za-z0-9_-]+)=\"([^\"]*)\"", RegexOptions.Compiled);

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly UTF8Encoding LooseUtf8 = new(false, false);

    public static ParseResult Parse(string raw, string defaultGroup, string sourceId)
    {
        var result = new ParseResult();
        var text = Normalize(raw);
        if (string.IsNullOrWhiteSpace(text))
        {
            result.Format = "空内容";
            result.Issues.Add("内容为空");
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? pendingName = null;
        string? pendingLogo = null;
        string? pendingGroup = null;
        string? sectionGroup = null;
        var m3uCount = 0;
        var txtCount = 0;
        var multiCount = 0;
        var autoIndex = 0;

        void Put(string name, string url, string groupName, string? logo)
        {
            var key = name + "|" + url;
            if (seen.Add(key)) result.Channels.Add(new Channel(name, url, groupName, sourceId, logo));
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase)) continue;

            if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                m3uCount++;
                var head = line.Split(',')[0];
                var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in AttrRegex.Matches(head))
                {
                    attrs[m.Groups[1].Value] = m.Groups[2].Value;
                }

                var tail = line.Contains(',') ? line[(line.LastIndexOf(',') + 1)..].Trim() : "";
                var name = string.IsNullOrWhiteSpace(tail) && attrs.TryGetValue("tvg-name", out var tv)
                    ? tv.Trim()
                    : tail;
                pendingName = string.IsNullOrWhiteSpace(name) ? null : name;
                pendingLogo = attrs.TryGetValue("tvg-logo", out var logo) && !string.IsNullOrWhiteSpace(logo)
                    ? logo
                    : null;
                pendingGroup = attrs.TryGetValue("group-title", out var grp) && !string.IsNullOrWhiteSpace(grp)
                    ? grp.Trim()
                    : null;
                continue;
            }

            if (line.StartsWith("#EXTGRP", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("#GROUP", StringComparison.OrdinalIgnoreCase))
            {
                var value = line.Contains(':') ? line[(line.IndexOf(':') + 1)..].Trim() : "";
                sectionGroup = string.IsNullOrWhiteSpace(value) ? null : value;
                continue;
            }

            if (line.StartsWith("#", StringComparison.Ordinal)) continue;

            if (line.Length > 2 && line[0] == '[' && line[^1] == ']')
            {
                var value = line[1..^1].Trim();
                sectionGroup = string.IsNullOrWhiteSpace(value) ? null : value;
                continue;
            }

            var activeGroup = pendingGroup ?? sectionGroup ?? defaultGroup;

            // 一行多线路：台名|地址1|地址2，也兼容 台名,地址1|地址2
            if (!LooksLikeUrl(line) && line.Contains('|'))
            {
                string name;
                IEnumerable<string> urlParts;
                var sep = FindSeparator(line);
                if (sep != null)
                {
                    // 形如「台名,地址1|地址2」：逗号左侧是台名，右侧按竖线再拆
                    name = line[..sep.Value].Trim().Replace('\u3000', ' ');
                    urlParts = line[(sep.Value + 1)..].Split('|');
                }
                else
                {
                    var parts = line.Split('|');
                    name = parts.Length > 0 ? parts[0] : "";
                    urlParts = parts.Skip(1);
                }

                var urls = urlParts.Select(u => u.Trim())
                    .Where(LooksLikeUrl)
                    .Select(NormalizeUrl)
                    .Where(IsSupportedUrl)
                    .ToList();
                if (!string.IsNullOrEmpty(name) && urls.Count > 0)
                {
                    foreach (var url in urls) Put(name, url, activeGroup, pendingLogo);
                    multiCount++;
                    pendingName = pendingLogo = pendingGroup = null;
                    continue;
                }
            }

            string? targetUrl = null;
            string? txtName = null;
            var fromTxt = false;

            if (LooksLikeUrl(line))
            {
                targetUrl = NormalizeUrl(line);
            }
            else
            {
                var sep = FindSeparator(line);
                if (sep != null)
                {
                    var left = line[..sep.Value].Trim().Replace('\u3000', ' ');
                    var right = line[(sep.Value + 1)..].Trim();
                    if (left.Length > 0 && LooksLikeUrl(right))
                    {
                        txtName = left;
                        targetUrl = NormalizeUrl(right);
                        fromTxt = true;
                    }
                }
            }

            if (targetUrl == null)
            {
                result.Issues.Add("无法识别的行：" + Truncate(line, 60));
                pendingName = pendingLogo = pendingGroup = null;
                continue;
            }

            if (!IsSupportedUrl(targetUrl))
            {
                result.Issues.Add("不支持的地址：" + Truncate(targetUrl, 60));
                pendingName = pendingLogo = pendingGroup = null;
                continue;
            }

            var finalName = (txtName ?? pendingName ?? "").Trim();
            if (finalName.Length == 0) finalName = "频道 " + (++autoIndex);
            if (fromTxt) txtCount++;

            Put(finalName, targetUrl, activeGroup, pendingLogo);
            pendingName = pendingLogo = pendingGroup = null;
        }

        result.Format = multiCount > 0
            ? "多线路列表"
            : m3uCount > 0 && txtCount > 0
                ? "混合列表"
                : m3uCount > 0
                    ? "M3U"
                    : txtCount > 0
                        ? "TXT"
                        : result.Channels.Count > 0 ? "地址列表" : "未知";

        return result;
    }

    /// <summary>按字节解码：UTF-8 与 GB18030 各解一次，按可读性择优。</summary>
    public static string DecodeBytes(byte[] bytes)
    {
        if (bytes.Length == 0) return "";

        string? utf8 = null;
        try
        {
            utf8 = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 不是合法 UTF-8，继续尝试 GB18030
        }

        string gb;
        try
        {
            var encoding = CodePagesEncodingProvider.Instance.GetEncoding(54936);
            gb = encoding != null ? encoding.GetString(bytes) : LooseUtf8.GetString(bytes);
        }
        catch
        {
            gb = LooseUtf8.GetString(bytes);
        }

        if (utf8 == null) return gb;
        if (utf8.Length == 0) return gb;

        // GBK 字节有时恰好也是合法 UTF-8，需要按常用字命中率判断哪个结果更像正文
        var scoreUtf8 = Readability(utf8);
        var scoreGb = Readability(gb);
        return scoreGb > scoreUtf8 + 0.12 ? gb : utf8;
    }

    private const string CommonChars =
        "的一是在不了有和人这中大为上个国我以要他时来用们生到作地于出就分对成会可主发年动同工也能下过子说产种面而方后多定行学法所民得经十三之进着等部度家电力里如水化高自二理起小物现实加量都两体制机当使点从业本去把性好应开它合还因由其些然前外天政四日那社义事平形相全表间样与关各重新线内数正心反你明看原又么利比或但质气第向道命此变条只没结解问意建月公无系军很情者最立代想已通并提直题党程展五果料象员革位入常文总次品式活设及管特件长求老头基资边流路级少图山统接知较将组见计别她手角期根论运农指几九区强放决西被干做必战先回则任取据处队南给色光门即保治北造百规热领七海口东导器压志世金增争济阶油思术极交受联什认六共权收证改清己美再采转更单风切打白教速花带安场身车例真务具万每目至达走积示议声报斗完类八离华名确才科张信马节话米整空元况今集温传土许步群广石记需段研界拉林律叫且究观越织装影算低持音众书布复容儿须际商非验连断深难近矿千周委素技备半办青省列习响约支般史感劳便团往酸历市克何除消构府称太准精值号率族维划选标写存候毛亲快效斯院查江型眼王按格养易置派层片始却专状育厂京识适属圆包火住调满县局照参红细引听该铁价严龙飞河源播视频道卫视体育戏曲少儿农业科教都市民生法制影视剧场综艺新闻综合公共购物纪录国际中文电影音乐赛事";

    private static double Readability(string text)
    {
        var cjk = 0;
        var common = 0;
        var bad = 0;
        foreach (var ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF')
            {
                cjk++;
                if (CommonChars.IndexOf(ch) >= 0) common++;
            }
            else if (ch == '\uFFFD')
            {
                bad += 6;
            }
            else if (ch < ' ' && ch != '\n' && ch != '\r' && ch != '\t')
            {
                bad += 3;
            }
        }

        if (cjk == 0) return bad == 0 ? 1.0 : 0.0;
        return (double)common / cjk - bad * 0.02;
    }

    private static string Normalize(string raw)
    {
        var text = raw;
        if (text.StartsWith('\uFEFF')) text = text[1..];
        text = text.Replace("\u00EF\u00BB\u00BF", "");
        return text.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    public static bool LooksLikeUrl(string value)
    {
        var lower = value.Trim().ToLowerInvariant();
        if (Schemes.Any(s => lower.StartsWith(s, StringComparison.Ordinal))) return true;
        return IpUrl.IsMatch(value.Trim());
    }

    public static string NormalizeUrl(string url)
    {
        var text = url.Trim();
        if (text.Contains("://", StringComparison.Ordinal)) return text;
        return IpUrl.IsMatch(text) ? "http://" + text : text;
    }

    private static bool IsSupportedUrl(string url)
    {
        if (!LooksLikeUrl(url)) return false;
        var lower = url.ToLowerInvariant();
        return !(lower.EndsWith(".jpg") || lower.EndsWith(".png") ||
                 lower.EndsWith(".gif") || lower.EndsWith(".webp"));
    }

    /// <summary>取最后一个使右侧成为地址的逗号。</summary>
    private static int? FindSeparator(string line)
    {
        int? best = null;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] != ',') continue;
            if (i == 0) continue;
            var right = line[(i + 1)..].Trim();
            if (right.Length > 0 && LooksLikeUrl(right)) best = i;
        }
        return best;
    }

    private static string Truncate(string value, int max)
    {
        return value.Length <= max ? value : value[..max];
    }
}

using System.Text;

namespace HenanLiveTV.Core;

/// <summary>频道列表导出与源模板。</summary>
public static class ExportTemplates
{
    private static string Stamp => DateTime.Now.ToString("yyyyMMdd_HHmm");
    private static string ReadableTime => DateTime.Now.ToString("yyyy-MM-dd HH:mm");

    public static string FileNameM3u() => "河南电视直播_频道_" + Stamp + ".m3u";
    public static string FileNameTxt() => "河南电视直播_频道_" + Stamp + ".txt";
    public static string FileNameM3uTemplate() => "河南电视直播_源模板_" + Stamp + ".m3u";
    public static string FileNameTxtTemplate() => "河南电视直播_源模板_" + Stamp + ".txt";

    public static string BuildM3u(IReadOnlyList<Channel> channels)
    {
        var sb = new StringBuilder();
        sb.Append("#EXTM3U\n");
        sb.Append("# 河南电视直播 导出的频道列表，共 ").Append(channels.Count).Append(" 个\n");
        sb.Append("# 导出时间：").Append(ReadableTime).Append('\n');
        foreach (var c in channels)
        {
            var safeName = c.Name.Replace("\"", " ");
            var safeGroup = (string.IsNullOrWhiteSpace(c.Group) ? "未分组" : c.Group).Replace("\"", " ");
            sb.Append("#EXTINF:-1 tvg-name=\"").Append(safeName)
                .Append("\" group-title=\"").Append(safeGroup)
                .Append("\",").Append(c.Name).Append('\n');
            sb.Append(c.Url).Append('\n');
        }
        return sb.ToString();
    }

    public static string BuildTxt(IReadOnlyList<Channel> channels)
    {
        var sb = new StringBuilder();
        sb.Append("# 河南电视直播 频道文件\n");
        sb.Append("# 一行一个台标：台名|线路1|线路2...；[分组名] 单独一行表示后续频道归属\n");
        var entries = channels.Select(c => c.DisplayGroup + "|" + c.Name).Distinct().Count();
        sb.Append("# 共 ").Append(entries).Append(" 个台标，导出时间：").Append(ReadableTime).Append("\n\n");

        var grouped = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal);
        foreach (var c in channels)
        {
            if (!grouped.TryGetValue(c.DisplayGroup, out var names))
            {
                names = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                grouped[c.DisplayGroup] = names;
            }
            if (!names.TryGetValue(c.Name, out var urls))
            {
                urls = new List<string>();
                names[c.Name] = urls;
            }
            urls.Add(c.Url);
        }

        foreach (var (group, names) in grouped)
        {
            sb.Append('[').Append(group.Replace('|', ' ')).Append("]\n");
            foreach (var (name, urls) in names)
            {
                var safeName = name.Replace('|', ' ').Replace('\n', ' ');
                var safeUrls = urls.Where(u => !u.Contains('|')).Distinct().ToList();
                if (safeUrls.Count == 0) continue;
                sb.Append(safeName).Append('|').Append(string.Join("|", safeUrls)).Append('\n');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public static string TxtTemplate() => """
        # ============================================================
        #  河南电视直播 · 自定义源模板（TXT）
        # ============================================================
        # 三种写法，可混合使用：
        #   1) 台名,地址
        #   2) 台名|地址1|地址2|地址3   ← 推荐：一个台标多条线路
        #   3) [分组名] 单独一行，后续频道都归入该分组
        #
        # 导入后，同一台标的多条线路会自动合并：
        #   · 切台时优先使用上次成功的线路
        #   · 线路失败会自动切换，并记住新的可用线路
        #
        # 保存为 UTF-8 编码的 .txt，在「源管理 → 导入本地文件」导入。
        #
        # ---------- 示例（可删掉换成自己的内容） ----------
        [央视]
        CCTV1|http://123.160.30.16:6610/PLTV1/40/index.m3u8?icpid=dxrm1
        CCTV2,http://123.160.30.16:6610/PLTV1/60/index.m3u8?icpid=dxrm1
        [河南本地]
        河南卫视|http://123.160.30.16:6610/PLTV1/580/index.m3u8?icpid=dxrm1|http://example.com/hntv.m3u8
        #
        # ---------- 请从这里开始填写 ----------

        """;

    public static string M3uTemplate() => """
        #EXTM3U
        # ============================================================
        #  河南电视直播 · 自定义源模板（M3U）
        # ============================================================
        # 使用说明：
        #   · 每个频道由两行组成：#EXTINF 描述行 + 直播地址行；
        #   · tvg-name 是频道名称，group-title 是分组名称；
        #   · 保存为 UTF-8 编码的 .m3u 文件后，在「源管理 → 导入本地文件」导入；
        #   · 同一频道可写多段（多个地址），播放失败会自动切换备用线路。
        #
        # ---------- 示例（可直接删掉） ----------
        #EXTINF:-1 tvg-name="CCTV1" group-title="自定义",CCTV1
        http://123.160.30.16:6610/PLTV1/40/index.m3u8?icpid=dxrm1
        #EXTINF:-1 tvg-name="河南卫视" group-title="自定义",河南卫视
        http://123.160.30.16:6610/PLTV1/580/index.m3u8?icpid=dxrm1
        #
        # ---------- 请从这里开始填写 ----------

        """;
}

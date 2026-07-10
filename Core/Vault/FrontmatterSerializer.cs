using System.Globalization;
using System.Text;
using DailyReportAgent.Core.Models;

namespace DailyReportAgent.Core.Vault;

/// <summary>
/// SPEC §5.2：frontmatter 读写。字段与顺序固定，手写解析（字段结构简单且固定，
/// 避免引入 YAML 依赖后行为不可控；顺序、格式逐字符可控）。
/// </summary>
public static class FrontmatterSerializer
{
    public static string Serialize(ReportDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"date: {doc.Date:yyyy-MM-dd}");
        sb.AppendLine($"status: {doc.Status.ToFrontmatter()}");
        sb.AppendLine($"sent_at: {(doc.SentAt is null ? "null" : doc.SentAt.Value.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture))}");
        sb.AppendLine($"today_commits: {doc.TodayCommits}");
        sb.AppendLine($"week_commits: {doc.WeekCommits}");
        sb.AppendLine($"collect_failed: [{string.Join(", ", doc.CollectFailed)}]");
        sb.AppendLine("---");
        sb.AppendLine();
        sb.Append(doc.Body);
        return sb.ToString();
    }

    /// <summary>解析失败返回 null（SPEC §5.2：损坏文件不猜状态）。</summary>
    public static ReportDocument? Parse(string fileContent)
    {
        var normalized = fileContent.Replace("\r\n", "\n");
        if (!normalized.StartsWith("---\n")) return null;
        var end = normalized.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        if (end < 0) return null;

        var header = normalized[4..end];
        var body = normalized[(end + 5)..].TrimStart('\n');

        var doc = new ReportDocument { Body = body };
        var seen = new HashSet<string>();

        foreach (var line in header.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var idx = line.IndexOf(':');
            if (idx <= 0) return null;
            var key = line[..idx].Trim();
            var val = line[(idx + 1)..].Trim();
            seen.Add(key);

            switch (key)
            {
                case "date":
                    if (!DateOnly.TryParseExact(val, "yyyy-MM-dd", out var d)) return null;
                    doc.Date = d;
                    break;
                case "status":
                    var st = ReportStatusExtensions.ParseFrontmatter(val);
                    if (st is null) return null;
                    doc.Status = st.Value;
                    break;
                case "sent_at":
                    if (val == "null") doc.SentAt = null;
                    else if (DateTime.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.None, out var sa)) doc.SentAt = sa;
                    else return null;
                    break;
                case "today_commits":
                    if (!int.TryParse(val, out var tc)) return null;
                    doc.TodayCommits = tc;
                    break;
                case "week_commits":
                    if (!int.TryParse(val, out var wc)) return null;
                    doc.WeekCommits = wc;
                    break;
                case "collect_failed":
                    if (!val.StartsWith('[') || !val.EndsWith(']')) return null;
                    var inner = val[1..^1].Trim();
                    doc.CollectFailed = inner.Length == 0
                        ? new List<string>()
                        : inner.Split(',').Select(s => s.Trim()).ToList();
                    break;
                default:
                    return null; // 未知字段视为损坏
            }
        }

        // 六个字段全部必填
        var required = new[] { "date", "status", "sent_at", "today_commits", "week_commits", "collect_failed" };
        return required.All(seen.Contains) ? doc : null;
    }
}

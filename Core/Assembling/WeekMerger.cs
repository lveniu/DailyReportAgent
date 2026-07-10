using System.Text;
using System.Text.RegularExpressions;

namespace DailyReportAgent.Core.Assembling;

/// <summary>
/// 【本周】跨日叠加合并（用户规则 2026-07）：
/// 当周已有日报时，新生成的本周条目与旧日报的本周条目合并——
/// 同工单新内容覆盖旧行；旧有而新无的行保留（人工编辑/无今日提交的条目不丢）；
/// 新增工单追加到末尾；合并后统一重排序号。纯函数，可单测。
/// </summary>
public static class WeekMerger
{
    private static readonly Regex TicketRx = new(@"[A-Z]+-\d+", RegexOptions.Compiled);
    private static readonly Regex NumberedRx = new(@"^\d+【", RegexOptions.Compiled);

    /// <summary>
    /// 把 newBody 中【本周】章节与 oldBody 的对应章节合并，返回替换后的 newBody。
    /// 任一方缺少该章节时原样返回 newBody。weekTitle 为章节标题字面（如【本周】）。
    /// </summary>
    public static string MergeWeekSection(string oldBody, string newBody, string weekTitle)
    {
        var oldLines = ExtractSection(oldBody, weekTitle);
        var newLines = ExtractSection(newBody, weekTitle);
        if (oldLines is null || newLines is null) return newBody;

        var merged = Merge(oldLines, newLines);
        return ReplaceSection(newBody, weekTitle, merged);
    }

    /// <summary>合并规则核心：旧序保留，同工单覆盖，新工单追加，非工单行去重保留。</summary>
    internal static List<string> Merge(List<string> oldLines, List<string> newLines)
    {
        var newByTicket = new Dictionary<string, string>();
        var newNonTicket = new List<string>();
        foreach (var line in newLines)
        {
            var t = TicketOf(line);
            if (t is not null) newByTicket[t] = line;
            else newNonTicket.Add(line);
        }

        var result = new List<string>();
        var usedTickets = new HashSet<string>();
        var seenText = new HashSet<string>();

        foreach (var line in oldLines)
        {
            var t = TicketOf(line);
            if (t is not null && newByTicket.TryGetValue(t, out var replacement))
            {
                result.Add(replacement);   // 同任务覆盖
                usedTickets.Add(t);
            }
            else
            {
                result.Add(line);          // 旧行保留（人工编辑不丢）
            }
            seenText.Add(Normalize(result[^1]));
        }

        // 新增工单追加
        foreach (var line in newLines)
        {
            var t = TicketOf(line);
            if (t is not null && !usedTickets.Contains(t) && !oldLines.Any(l => TicketOf(l) == t))
            {
                if (seenText.Add(Normalize(line))) result.Add(line);
            }
        }
        // 新的非工单行（常驻项等）：文本级去重后追加
        foreach (var line in newNonTicket)
        {
            if (seenText.Add(Normalize(line))) result.Add(line);
        }

        return Renumber(result);
    }

    /// <summary>抽取章节行：标题行之后到首个空行/下一章节（【 或 ## 开头）为止；找不到标题返回 null。</summary>
    internal static List<string>? ExtractSection(string body, string title)
    {
        var lines = body.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.Trim() == title);
        if (start < 0) return null;

        var result = new List<string>();
        for (var i = start + 1; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            if (line.Length == 0) break;                                  // 空行 = 章节结束
            if (line.StartsWith("【") || line.StartsWith("## ")) break;   // 下一章节
            result.Add(line);
        }
        return result;
    }

    private static string ReplaceSection(string body, string title, List<string> mergedLines)
    {
        var lines = body.Replace("\r\n", "\n").Split('\n').ToList();
        var start = lines.FindIndex(l => l.Trim() == title);
        var end = start + 1;
        while (end < lines.Count)
        {
            var line = lines[end].TrimEnd();
            if (line.Length == 0 || line.StartsWith("【") || line.StartsWith("## ")) break;
            end++;
        }
        lines.RemoveRange(start + 1, end - start - 1);
        lines.InsertRange(start + 1, mergedLines);

        var sb = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            sb.Append(lines[i]);
            if (i < lines.Count - 1) sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>带序号条目按出现顺序重排为 1..n；非序号行不动。</summary>
    internal static List<string> Renumber(List<string> lines)
    {
        var no = 1;
        var result = new List<string>();
        foreach (var line in lines)
        {
            if (NumberedRx.IsMatch(line))
                result.Add(no++ + line[line.IndexOf('【')..]);
            else
                result.Add(line);
        }
        return result;
    }

    private static string? TicketOf(string line)
    {
        var m = TicketRx.Match(line);
        return m.Success ? m.Value : null;
    }

    /// <summary>文本级去重键：去序号前缀 + 去空白。</summary>
    private static string Normalize(string line)
    {
        var s = NumberedRx.IsMatch(line) ? line[line.IndexOf('【')..] : line;
        return s.Trim();
    }
}

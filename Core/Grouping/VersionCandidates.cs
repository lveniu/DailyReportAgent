using System.Text.RegularExpressions;
using DailyReportAgent.Core.Models;

namespace DailyReportAgent.Core.Grouping;

/// <summary>
/// 周进度版本候选：从近 N 日提交标题提取（项目前缀, 版本号）对。
/// 示例："【需求】WLZQ-34735【0.3.1.0】…" → (WLZQ, 0.3.1.0)。确定性代码，不经 LLM。
/// </summary>
public static class VersionCandidates
{
    private static readonly Regex TicketRegex = new(@"(?<prefix>[A-Z]+)-\d+", RegexOptions.Compiled);
    private static readonly Regex VersionRegex = new(@"【(?<ver>\d+(\.\d+)+)】", RegexOptions.Compiled);

    /// <summary>
    /// 提取候选：同一条 message 中第一个工单前缀 + 第一个版本号成对；缺任一则跳过该条。
    /// 去重；排序：前缀升序，同前缀内版本号按数值段降序（新版本在前）。
    /// </summary>
    public static List<(string Prefix, string Version)> Extract(IEnumerable<CommitEntry> entries) =>
        ExtractDetailed(entries).Select(c => (c.Prefix, c.Version)).ToList();

    /// <summary>候选 + 该版本涉及的工单号清单（如 ["WLZQ-34735", …]，按出现顺序去重）。
    /// 工单号用于自动定位 tb 迭代 ID：任务体自带 sprintId 字段，查到任一工单即可反推映射。</summary>
    public static List<(string Prefix, string Version, List<string> Tickets)> ExtractDetailed(
        IEnumerable<CommitEntry> entries)
    {
        var tickets = new Dictionary<(string, string), List<string>>();
        foreach (var e in entries)
        {
            var tm = TicketRegex.Match(e.Message);
            var vm = VersionRegex.Match(e.Message);
            if (!tm.Success || !vm.Success) continue;
            var key = (tm.Groups["prefix"].Value, vm.Groups["ver"].Value);
            if (!tickets.TryGetValue(key, out var list))
                tickets[key] = list = new List<string>();
            if (!list.Contains(tm.Value)) list.Add(tm.Value);
        }
        return tickets
            .OrderBy(kv => kv.Key.Item1, StringComparer.Ordinal)
            .ThenByDescending(kv => SortKey(kv.Key.Item2), StringComparer.Ordinal)
            .Select(kv => (kv.Key.Item1, kv.Key.Item2, kv.Value))
            .ToList();
    }

    /// <summary>版本号数值感知排序键："0.3.10.0" &gt; "0.3.2.0"（每段左补零到 6 位）。</summary>
    internal static string SortKey(string version) =>
        string.Join(".", version.Split('.').Select(s => s.PadLeft(6, '0')));
}

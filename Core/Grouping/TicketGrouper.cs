using System.Text.RegularExpressions;
using DailyReportAgent.Core.Models;

namespace DailyReportAgent.Core.Grouping;

/// <summary>SPEC §3.5：工单聚合。纯函数，确定性代码，不经 LLM。</summary>
public static class TicketGrouper
{
    private static readonly Regex TicketRegex = new(@"[A-Z]+-\d+", RegexOptions.Compiled);
    private static readonly Regex VersionRegex = new(@"【(\d+(\.\d+)+)】", RegexOptions.Compiled);
    private static readonly Regex FixRegex = new(@"fix|修复|bug", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static List<TicketGroup> Group(IReadOnlyList<CommitEntry> entries)
    {
        if (entries.Count == 0) return new List<TicketGroup>();   // 规则 5

        var buckets = new Dictionary<string, List<CommitEntry>>();
        foreach (var e in entries)
        {
            var m = TicketRegex.Match(e.Message);                  // 规则 1：第一个匹配
            var key = m.Success ? m.Value : TicketGroup.OtherTicketId;
            if (!buckets.TryGetValue(key, out var list))
                buckets[key] = list = new List<CommitEntry>();
            list.Add(e);
        }

        var groups = new List<TicketGroup>();
        foreach (var (ticketId, commits) in buckets)
        {
            var ordered = commits.OrderBy(c => c.Timestamp).ToList();   // 规则 4：组内升序

            // 规则 2：组内任一 commit 命中 fix|修复|bug → 修复
            var entryType = ordered.Any(c => FixRegex.IsMatch(c.Message)) ? "修复" : "需求";

            // 规则 3：组内最先出现的非空版本号
            string? version = null;
            foreach (var c in ordered)
            {
                var vm = VersionRegex.Match(c.Message);
                if (vm.Success) { version = vm.Groups[1].Value; break; }
            }

            groups.Add(new TicketGroup(ticketId, entryType, version, ordered));
        }

        // 规则 4：组列表按组内最早 Timestamp 升序，OTHER 固定最后
        return groups
            .OrderBy(g => g.TicketId == TicketGroup.OtherTicketId ? 1 : 0)
            .ThenBy(g => g.Commits[0].Timestamp)
            .ToList();
    }
}

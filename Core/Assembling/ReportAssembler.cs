using System.Text;
using DailyReportAgent.Core.Models;

namespace DailyReportAgent.Core.Assembling;

/// <summary>SPEC §5.1：报告装配。纯函数，字面模板，确定性代码。</summary>
public static class ReportAssembler
{
    public const string NoCommitLine = "今日无提交记录，请手动补充。";

    /// <summary>默认结构（今日/本周/预警）拼装，保持既有契约。</summary>
    public static string Assemble(
        DateOnly date,
        IReadOnlyList<TicketGroup> today,
        IReadOnlyList<TicketGroup> week,
        IReadOnlyDictionary<string, string> todaySummaries,
        IReadOnlyDictionary<string, string> weekSummaries,
        IReadOnlyList<string> standingItems)
        => Assemble(date, today, week, todaySummaries, weekSummaries, standingItems,
            AppConfig.ReportTemplateConfig.DefaultSections());

    /// <summary>配置化章节拼装（无 tb 状态：全部【进行中】）。</summary>
    public static string Assemble(
        DateOnly date,
        IReadOnlyList<TicketGroup> today,
        IReadOnlyList<TicketGroup> week,
        IReadOnlyDictionary<string, string> todaySummaries,
        IReadOnlyDictionary<string, string> weekSummaries,
        IReadOnlyList<string> standingItems,
        IReadOnlyList<AppConfig.ReportSection> sections)
        => Assemble(date, today, week, todaySummaries, weekSummaries, standingItems, sections,
            new Dictionary<string, string>());

    /// <summary>
    /// 配置化章节拼装 + 工单状态标签。statusLabels: 工单号 → 【完成】/【进行中】（来自 tb API）；
    /// 缺失的工单固定【进行中】。结构仍为确定性代码。
    /// </summary>
    public static string Assemble(
        DateOnly date,
        IReadOnlyList<TicketGroup> today,
        IReadOnlyList<TicketGroup> week,
        IReadOnlyDictionary<string, string> todaySummaries,
        IReadOnlyDictionary<string, string> weekSummaries,
        IReadOnlyList<string> standingItems,
        IReadOnlyList<AppConfig.ReportSection> sections,
        IReadOnlyDictionary<string, string> statusLabels,
        IReadOnlyList<TicketGroup>? yesterday = null,
        IReadOnlyDictionary<string, string>? titleLabels = null,
        IReadOnlyDictionary<string, string>? prefixDisplay = null)
    {
        var enabled = sections.Where(s => s.Enabled).ToList();
        var sb = new StringBuilder();

        for (var i = 0; i < enabled.Count; i++)
        {
            var sec = enabled[i];
            var title = string.IsNullOrWhiteSpace(sec.Title) ? DefaultTitle(sec.Kind) : sec.Title.Trim();

            switch (sec.Kind)
            {
                case AppConfig.SectionKind.Today:
                    sb.AppendLine(title);
                    sb.AppendLine();
                    if (today.Count == 0)
                        sb.AppendLine(NoCommitLine);              // 规则 4：固定 fallback
                    else
                        AppendEntries(sb, today, todaySummaries, statusLabels, titleLabels, prefixDisplay); // 规则 2/3
                    sb.AppendLine();
                    break;

                case AppConfig.SectionKind.Yesterday:
                    // 用户规则：昨日无提交时整节省略；有则同今日排版（昨日工单 ⊆ 本周，复用周摘要）
                    if (yesterday is null || yesterday.Count == 0) break;
                    sb.AppendLine(title);
                    sb.AppendLine();
                    AppendEntries(sb, yesterday, weekSummaries, statusLabels, titleLabels, prefixDisplay);
                    sb.AppendLine();
                    break;

                case AppConfig.SectionKind.Week:
                    // 用户规则：本周紧凑排版——标题后不空行，条目连续
                    sb.AppendLine(title);
                    if (week.Count > 0)
                        AppendEntries(sb, week, weekSummaries, statusLabels, titleLabels, prefixDisplay);   // 规则 5：空则只列常驻项
                    foreach (var item in standingItems)           // 规则 6：原样、无序号、无状态
                        sb.AppendLine(item);
                    sb.AppendLine();
                    break;

                case AppConfig.SectionKind.Alert:
                    // 用户规则：内容为"无"时整节省略（人工需要预警时在预览区自行补写）
                    break;
            }
        }

        return sb.ToString().TrimEnd();   // 统一去尾部空行，末章节无论哪种类型行为一致
    }

    private static string DefaultTitle(AppConfig.SectionKind kind) => kind switch
    {
        AppConfig.SectionKind.Today => "【今日】",
        AppConfig.SectionKind.Yesterday => "【昨日】",
        AppConfig.SectionKind.Week => "【本周】",
        AppConfig.SectionKind.Alert => "【需协调/预警】",
        _ => "【其他】",
    };

    private static void AppendEntries(StringBuilder sb, IReadOnlyList<TicketGroup> groups,
        IReadOnlyDictionary<string, string> summaries,
        IReadOnlyDictionary<string, string> statusLabels,
        IReadOnlyDictionary<string, string>? titleLabels = null,
        IReadOnlyDictionary<string, string>? prefixDisplay = null)
    {
        // 用户规则（2026-07）：条目按工单前缀简单分类——同前缀相邻（首现顺序），OTHER 殿后；
        // 前缀配置了显示名时，工单号后注 (显示名)，如 YSMW-872(QT05)。
        var ordered = OrderByPrefix(groups);
        var no = 1;
        foreach (var g in ordered)
        {
            var summary = summaries[g.TicketId];      // 规则 7：F2 契约保证 key 一致
            // 状态标签：tb API 判定优先；查不到/未启用固定【进行中】（不猜测）
            var status = statusLabels.TryGetValue(g.TicketId, out var s) ? s : "【进行中】";
            if (g.TicketId == TicketGroup.OtherTicketId)
            {
                // 规则 2：OTHER 组条目行
                sb.AppendLine($"{no}【其他】{summary} {status}");
            }
            else
            {
                var versionSeg = g.Version is null ? "" : $"【{g.Version}】";
                // 前缀显示名注记（紧跟工单号，不破坏 [A-Z]+-\d+ 的工单匹配——WeekMerger 依赖）
                var dispSeg = prefixDisplay is not null
                              && prefixDisplay.TryGetValue(PrefixOf(g.TicketId), out var dn)
                              && dn.Length > 0 ? $"({dn})" : "";
                // tb 任务标题（如【技能】技能显示三期优化）注入在版本号与 AI 说明之间
                var titleSeg = titleLabels is not null && titleLabels.TryGetValue(g.TicketId, out var tt)
                               && tt.Length > 0 ? tt + " " : "";
                sb.AppendLine($"{no}【{g.EntryType}】{g.TicketId}{dispSeg}{versionSeg} {titleSeg}{summary} {status}");
            }
            no++;
        }
    }

    /// <summary>按前缀分类：同前缀相邻（按首次出现的前缀顺序），组内保持原序，OTHER 殿后。</summary>
    internal static List<TicketGroup> OrderByPrefix(IReadOnlyList<TicketGroup> groups)
    {
        var prefixOrder = new List<string>();
        foreach (var g in groups)
        {
            var p = PrefixOf(g.TicketId);
            if (p != TicketGroup.OtherTicketId && !prefixOrder.Contains(p)) prefixOrder.Add(p);
        }
        return groups
            .Select((g, idx) => (g, idx))
            .OrderBy(x => x.g.TicketId == TicketGroup.OtherTicketId
                ? int.MaxValue
                : prefixOrder.IndexOf(PrefixOf(x.g.TicketId)))
            .ThenBy(x => x.idx)                       // 稳定排序：组内原序
            .Select(x => x.g)
            .ToList();
    }

    private static string PrefixOf(string ticketId)
    {
        var dash = ticketId.IndexOf('-');
        return dash <= 0 ? ticketId : ticketId[..dash];
    }

    /// <summary>SPEC §5.2 规则 4：附录（周范围原始提交），按仓库分组，无编造无遗漏。</summary>
    public static string BuildAppendix(IReadOnlyList<CollectResult> weekResults)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## 附：原始提交（本周范围）");
        foreach (var r in weekResults)
        {
            if (!r.Success)
            {
                sb.AppendLine($"### {r.RepoName} (采集失败: {r.FailReason})");
                continue;
            }
            sb.AppendLine($"### {r.RepoName} ({r.Entries.Count})");
            foreach (var e in r.Entries)
                sb.AppendLine($"- {e.Revision} {FirstLine(e.Message)}");
        }
        return sb.ToString().TrimEnd();
    }

    private static string FirstLine(string s)
    {
        var i = s.IndexOf('\n');
        return (i < 0 ? s : s[..i]).Trim();
    }
}

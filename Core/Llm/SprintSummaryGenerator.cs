using System.Text;
using System.Text.RegularExpressions;
using DailyReportAgent.Core.Tb;

namespace DailyReportAgent.Core.Llm;

/// <summary>
/// 周进度「版本总结」生成（LLM 只负责这一段，其余全部确定性拼装）。
/// 事实层校验（S5）：总结中出现的工单号必须存在于本次统计的单子集合内——防编造；
/// 违规重试 1 次，仍违规则回退为固定 fallback 文案（不阻塞周进度产出）。
/// 措辞口径：统一用"风险"，禁止"延期"（dueDate 无人维护，延期不可判定）。
/// </summary>
public class SprintSummaryGenerator
{
    private static readonly Regex TicketRegex = new(@"[A-Z]+-\d+", RegexOptions.Compiled);

    private readonly ILlmClient _llm;
    public SprintSummaryGenerator(ILlmClient llm) => _llm = llm;

    public async Task<string> GenerateAsync(SprintProgressReport report, CancellationToken ct = default)
    {
        var known = report.Items.Select(i => i.TicketId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var user = BuildUserPrompt(report);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            string raw;
            try { raw = await _llm.CompleteAsync(SystemPrompt, user, ct); }
            catch { break; }   // LLM 不可用 → fallback

            var text = raw.Trim();
            if (Validate(text, known)) return text;
        }
        return Fallback(report);
    }

    internal const string SystemPrompt =
        "你是研发版本进度分析助手。根据给定的版本统计事实，写 3-5 句中文版本总结。\n" +
        "硬性规则（违反即废弃重写）：\n" +
        "1. 只能引用输入中出现的工单号、数字和事实，禁止编造任何数字、日期或工单；\n" +
        "2. 措辞统一用「风险」，禁止出现「延期」二字（截止日期数据缺失，延期不可判定）；\n" +
        "3. 结构：整体完成情况 1-2 句 + 主要风险 1-2 句 + 收尾建议 1 句；\n" +
        "4. 只输出总结正文，不要标题、序号、markdown 标记。";

    internal static string BuildUserPrompt(SprintProgressReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"版本：{r.VersionName}，任务完成 {r.Done}/{r.Total}（{r.Percent}%）。");
        var risks = r.RiskItems.ToList();
        sb.AppendLine($"风险单子 {risks.Count} 个：");
        foreach (var i in risks)
            sb.AppendLine($"- {i.TicketId} {i.Title}（{i.Risk}；未完成岗位：{string.Join("、", i.PendingStations)}）");
        var undone = r.Items.Count(x => !x.IsDone);
        sb.AppendLine($"未完成总单共 {undone} 个。");
        return sb.ToString();
    }

    /// <summary>总结中的工单号必须全部在已知集合内；且不得出现「延期」。</summary>
    internal static bool Validate(string text, IReadOnlySet<string> knownTickets)
    {
        if (text.Length == 0 || text.Contains("延期")) return false;
        foreach (Match m in TicketRegex.Matches(text))
            if (!knownTickets.Contains(m.Value)) return false;
        return true;
    }

    /// <summary>固定 fallback（一字不差，禁止 LLM 发挥）：只含确定性统计。</summary>
    internal static string Fallback(SprintProgressReport r) =>
        $"版本 {r.VersionName} 任务完成 {r.Done}/{r.Total}（{r.Percent}%），" +
        $"存在风险单子 {r.RiskItems.Count()} 个，详见下方清单。（AI 总结生成失败，本段为自动统计）";
}

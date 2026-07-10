using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DailyReportAgent.Core.Models;

namespace DailyReportAgent.Core.Llm;

/// <summary>SPEC §4：唯一允许抛异常的功能。</summary>
public class ReportGenerationException : Exception
{
    public ReportGenerationException(string message) : base(message) { }
}

/// <summary>SPEC §4：LLM 生成进展摘要（工单号 → 一句话），机器校验 + 重试 1 次。</summary>
public class ReportGenerator
{
    private static readonly Regex PercentRegex = new(@"\d+%", RegexOptions.Compiled);

    /// <summary>说明目标长度：超过则确定性截断（提示词也以此约束模型）。</summary>
    internal const int SoftMaxValueLength = 60;

    /// <summary>硬上限：超过视为模型失控，判校验失败触发重试。</summary>
    internal const int HardMaxValueLength = 120;

    private readonly ILlmClient _llm;
    private readonly string _personaPrompt;

    /// <param name="personaPrompt">人设提示词（多选叠加后的文本），空串表示无人设。只影响措辞风格，硬性规则不受其影响。</param>
    public ReportGenerator(ILlmClient llm, string personaPrompt = "")
    {
        _llm = llm;
        _personaPrompt = personaPrompt?.Trim() ?? "";
    }

    private const string BasePrompt =
        "你是团队日报助手。根据每个工单下的 SVN/Git 提交记录（含提交消息、变更文件、代码差异），为每个工单归纳一句进展说明。\n" +
        "你的输出只是条目中的「进展说明」一段；工单号、版本号、tb 任务标题、状态标签（如【进行中】【完成】【后端完成】）都由程序拼装，不要在说明里重复它们。";

    private const string HardRules =
        "硬性规则（优先级最高，与任何风格要求冲突时以本节为准）：\n" +
        "1. 只输出一个 JSON 对象，key 为工单号（与输入完全一致，不多不少），value 为进展说明；不要输出任何其他文字、不要用 markdown 代码块包裹。\n" +
        "2. 每条说明必须基于该工单的真实提交内容归纳，禁止推测未提交的工作。\n" +
        "3. 每条说明为单行中文短句，不超过 60 字。\n" +
        "4. 禁止输出百分比进度（如 50%），禁止出现【完成】【后端完成】等状态标签字样——状态由程序依据 Teambition 判定后拼装。";

    /// <summary>默认语气示例：仅在未选人设时附加（避免与人设风格互相拉扯）。</summary>
    private const string DefaultToneRule =
        "\n5. 语气与团队日报一致，例如：配合前端联调 / 待联调 / 字段迁移已提交 / 修复并自测。";

    /// <summary>人设夹在基础职责与硬性规则之间：风格可变，护栏最后压轴。</summary>
    internal string SystemPrompt =>
        string.IsNullOrEmpty(_personaPrompt)
            ? BasePrompt + "\n" + HardRules + DefaultToneRule
            : BasePrompt +
              "\n＝＝ 汇报风格（重要：每条说明都必须按以下风格整句重写，禁止输出与默认风格雷同的句子；风格不得违反硬性规则） ＝＝\n" +
              _personaPrompt +
              "\n＝＝ 风格要求结束 ＝＝\n" + HardRules;

    public async Task<Dictionary<string, string>> SummarizeAsync(
        string scope, IReadOnlyList<TicketGroup> groups, CancellationToken ct = default)
    {
        if (groups.Count == 0) return new Dictionary<string, string>(); // 契约：空组跳过调用

        var userPrompt = BuildUserPrompt(scope, groups);
        var expectedKeys = groups.Select(g => g.TicketId).ToHashSet();

        string? lastError = null;
        for (var attempt = 0; attempt < 2; attempt++)  // 首次 + 重试 1 次
        {
            var raw = await _llm.CompleteAsync(SystemPrompt, userPrompt, ct);
            var (ok, result, error) = Validate(raw, expectedKeys);
            if (ok) return result!;
            lastError = error;
        }

        throw new ReportGenerationException($"LLM 输出校验失败（已重试）: {lastError}");
    }

    /// <summary>单个提交在提示词中最多列出的变更文件数（防上下文膨胀）。</summary>
    internal const int MaxChangedPathsPerCommit = 8;

    internal static string BuildUserPrompt(string scope, IReadOnlyList<TicketGroup> groups)
    {
        var scopeText = scope == "today" ? "今日" : "本周";
        var sb = new StringBuilder();
        sb.AppendLine($"以下是{scopeText}的提交记录，按工单分组。请为每个工单输出一句进展说明。");
        sb.AppendLine("提交消息笼统时（如\"代码已提交\"），依据代码差异和变更文件归纳出这次改动实际做了什么（核心逻辑、涉及模块），写成一句具体的说明；仍禁止编造差异之外的内容。");
        foreach (var g in groups)
        {
            sb.AppendLine($"### 工单 {g.TicketId}");
            foreach (var c in g.Commits)
            {
                sb.AppendLine($"- [{c.RepoName}] {FirstLine(c.Message)}");
                if (c.Changes.Count > 0)
                {
                    var shown = c.Changes.Take(MaxChangedPathsPerCommit)
                        .Select(p => Path.GetFileName(p.TrimEnd('/')) is { Length: > 0 } f ? f : p);
                    var suffix = c.Changes.Count > MaxChangedPathsPerCommit
                        ? $" 等{c.Changes.Count}个文件" : "";
                    sb.AppendLine($"  变更文件: {string.Join(", ", shown)}{suffix}");
                }
                if (!string.IsNullOrEmpty(c.DiffText))
                {
                    sb.AppendLine("  代码差异（+新增 -删除，已压缩）:");
                    sb.AppendLine("  ```");
                    foreach (var line in c.DiffText.Split('\n'))
                        sb.AppendLine("  " + line.TrimEnd('\r'));
                    sb.AppendLine("  ```");
                }
            }
        }
        return sb.ToString();
    }

    /// <summary>SPEC §4 输出条件 1–4。</summary>
    internal static (bool Ok, Dictionary<string, string>? Result, string? Error) Validate(
        string raw, IReadOnlySet<string> expectedKeys)
    {
        // 容错：剥掉模型可能加的 ```json 围栏（条件 1 的解析前置步骤，不放宽其余条件）
        var text = StripCodeFence(raw.Trim());

        Dictionary<string, string>? dict;
        try
        {
            dict = JsonSerializer.Deserialize<Dictionary<string, string>>(text);
        }
        catch (JsonException e)
        {
            return (false, null, "not a JSON object: " + e.Message);
        }
        if (dict is null) return (false, null, "null JSON");

        // 条件 2：key 集合完全相等
        if (!dict.Keys.ToHashSet().SetEquals(expectedKeys))
            return (false, null, $"key mismatch: got [{string.Join(",", dict.Keys)}], expect [{string.Join(",", expectedKeys)}]");

        // 条件 3/4：非空、单行、长度宽容带、无百分比、无【完成】
        // 长度策略：目标 60 字（提示词约束）；60<len<=120 视为轻微超标，确定性截断收尾（不值得整单打挂）；
        // 超过 120 说明模型完全失控，才判失败重试。
        foreach (var (k, v) in dict)
        {
            if (string.IsNullOrWhiteSpace(v)) return (false, null, $"empty value for {k}");
            if (v.Contains('\n')) return (false, null, $"multiline value for {k}");
            if (v.Length > HardMaxValueLength) return (false, null, $"value too long for {k} ({v.Length})");
            if (PercentRegex.IsMatch(v)) return (false, null, $"percentage forbidden in {k}");
            if (v.Contains("【完成】")) return (false, null, $"【完成】 forbidden in {k}");
        }

        // 通过校验后统一做软截断（先验规则全过，截断不会破坏禁词约束——截断只删字不增字）
        foreach (var k in dict.Keys.ToList())
            if (dict[k].Length > SoftMaxValueLength)
                dict[k] = dict[k][..(SoftMaxValueLength - 1)].TrimEnd('，', '。', '、', '；', '：', ' ') + "…";

        return (true, dict, null);
    }

    internal static string StripCodeFence(string s)
    {
        if (!s.StartsWith("```")) return s;
        var firstNewline = s.IndexOf('\n');
        if (firstNewline < 0) return s;
        var inner = s[(firstNewline + 1)..];
        var fenceEnd = inner.LastIndexOf("```", StringComparison.Ordinal);
        return fenceEnd < 0 ? inner.Trim() : inner[..fenceEnd].Trim();
    }

    private static string FirstLine(string s)
    {
        var i = s.IndexOf('\n');
        return (i < 0 ? s : s[..i]).Trim();
    }
}

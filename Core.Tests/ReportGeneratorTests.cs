using DailyReportAgent.Core.Llm;
using DailyReportAgent.Core.Models;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>SPEC §4 输出条件 1–4、重试 1 次、空组跳过。</summary>
public class ReportGeneratorTests
{
    private class FakeLlm : ILlmClient
    {
        private readonly Queue<string> _responses;
        public int CallCount { get; private set; }
        public FakeLlm(params string[] responses) => _responses = new Queue<string>(responses);
        public Task<string> CompleteAsync(string sys, string user, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(_responses.Dequeue());
        }
    }

    private static List<TicketGroup> Groups(params string[] ids) =>
        ids.Select(id => new TicketGroup(id, "需求", null, new List<CommitEntry>
        {
            new("repo", "r1", "u", $"{id} msg", DateTime.Now)
        })).ToList();

    [Fact] // 正常：一次通过
    public async Task Summarize_ValidJson_Passes()
    {
        var llm = new FakeLlm("""{"YSMW-1":"配合前端联调"}""");
        var result = await new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1"));
        Assert.Equal("配合前端联调", result["YSMW-1"]);
        Assert.Equal(1, llm.CallCount);
    }

    [Fact] // 容错：代码块围栏剥离后合法
    public async Task Summarize_CodeFenced_Stripped()
    {
        var llm = new FakeLlm("```json\n{\"YSMW-1\":\"字段迁移已提交\"}\n```");
        var result = await new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1"));
        Assert.Equal("字段迁移已提交", result["YSMW-1"]);
    }

    [Fact] // 条件 2：缺 key → 重试 → 第二次成功
    public async Task Summarize_MissingKey_RetriesOnce()
    {
        var llm = new FakeLlm(
            """{"YSMW-1":"ok"}""",                          // 缺 YSMW-2
            """{"YSMW-1":"ok","YSMW-2":"ok2"}""");
        var result = await new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1", "YSMW-2"));
        Assert.Equal(2, llm.CallCount);
        Assert.Equal("ok2", result["YSMW-2"]);
    }

    [Fact] // 条件 2：多 key 也算失败；重试仍败 → 抛异常
    public async Task Summarize_ExtraKey_FailsAfterRetry()
    {
        var llm = new FakeLlm(
            """{"YSMW-1":"ok","HACK-9":"x"}""",
            """{"YSMW-1":"ok","HACK-9":"x"}""");
        await Assert.ThrowsAsync<ReportGenerationException>(
            () => new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1")));
        Assert.Equal(2, llm.CallCount);
    }

    [Fact] // 条件 4：百分比禁止
    public async Task Summarize_Percentage_Rejected()
    {
        var llm = new FakeLlm(
            """{"YSMW-1":"进度 50% 完成一半"}""",
            """{"YSMW-1":"进度 50% 完成一半"}""");
        await Assert.ThrowsAsync<ReportGenerationException>(
            () => new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1")));
    }

    [Fact] // 条件 4：【完成】禁止
    public async Task Summarize_DoneMarker_Rejected()
    {
        var llm = new FakeLlm(
            """{"YSMW-1":"邮件优化【完成】"}""",
            """{"YSMW-1":"邮件优化【完成】"}""");
        await Assert.ThrowsAsync<ReportGenerationException>(
            () => new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1")));
    }

    [Fact] // 条件 1：非 JSON → 重试后仍败抛异常
    public async Task Summarize_NotJson_Fails()
    {
        var llm = new FakeLlm("今天做了很多事", "还是不是JSON");
        await Assert.ThrowsAsync<ReportGenerationException>(
            () => new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1")));
    }

    [Fact] // 长度宽容带：61~120 字自动截断到 60 字（尾部加省略号），不判失败
    public async Task Summarize_SlightlyLong_TruncatedNotRejected()
    {
        var longVal = new string('长', 71);   // 实际线上失败案例的长度
        var llm = new FakeLlm($$"""{"YSMW-1":"{{longVal}}"}""");
        var result = await new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1"));
        Assert.Equal(ReportGenerator.SoftMaxValueLength, result["YSMW-1"].Length);
        Assert.EndsWith("…", result["YSMW-1"]);
        Assert.Equal(1, llm.CallCount);       // 一次通过，未触发重试
    }

    [Fact] // 硬上限：超过 120 字视为失控，仍拒绝
    public async Task Summarize_WayTooLong_Rejected()
    {
        var longVal = new string('长', ReportGenerator.HardMaxValueLength + 1);
        var llm = new FakeLlm(
            $$"""{"YSMW-1":"{{longVal}}"}""",
            $$"""{"YSMW-1":"{{longVal}}"}""");
        await Assert.ThrowsAsync<ReportGenerationException>(
            () => new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1")));
    }

    [Fact] // 截断不破坏禁词校验：百分比/【完成】在截断前已拒绝（先验后截）
    public async Task Summarize_TruncationAfterForbiddenChecks()
    {
        // 68 字且含百分比：应因百分比失败，而不是被截断放行
        var v = new string('长', 60) + "已完成50%的部分";
        var llm = new FakeLlm($$"""{"YSMW-1":"{{v}}"}""", $$"""{"YSMW-1":"{{v}}"}""");
        await Assert.ThrowsAsync<ReportGenerationException>(
            () => new ReportGenerator(llm).SummarizeAsync("today", Groups("YSMW-1")));
    }

    [Fact] // 契约：空组跳过调用，返回空字典
    public async Task Summarize_EmptyGroups_SkipsLlm()
    {
        var llm = new FakeLlm();
        var result = await new ReportGenerator(llm).SummarizeAsync("today", new List<TicketGroup>());
        Assert.Empty(result);
        Assert.Equal(0, llm.CallCount);
    }

    [Fact] // 用户提示词：变更文件列入（只取文件名），超限截断标注总数，无文件时不出现该行
    public void BuildUserPrompt_IncludesChangedFiles()
    {
        var manyFiles = Enumerable.Range(1, 12).Select(i => $"src/mod{i}.erl").ToList();
        var groups = new List<TicketGroup>
        {
            new("YSMW-872", "需求", null, new List<CommitEntry>
            {
                new("repo", "r1", "u", "提交代码", DateTime.Now,
                    new List<string> { "/trunk/src/skill_panel.erl", "/trunk/proto/skill.proto" }),
                new("repo", "r2", "u", "无文件提交", DateTime.Now),
                new("repo", "r3", "u", "大提交", DateTime.Now, manyFiles),
            }),
        };

        var prompt = ReportGenerator.BuildUserPrompt("today", groups);

        Assert.Contains("变更文件: skill_panel.erl, skill.proto", prompt);
        Assert.Contains("等12个文件", prompt);                       // 超过 8 个截断标注
        Assert.DoesNotContain("mod9.erl", prompt);                    // 第 9 个起不列出
        // r2 无文件：该提交行后不应跟"变更文件:"（检查行数：仅 2 个提交带变更行）
        Assert.Equal(2, prompt.Split('\n').Count(l => l.TrimStart().StartsWith("变更文件:")));
    }

    [Fact] // 人设注入：风格段夹在职责与硬性规则之间；无人设时用默认语气示例、不出现风格段
    public void SystemPrompt_PersonaInjection()
    {
        var noPersona = new ReportGenerator(new FakeLlm());
        Assert.DoesNotContain("汇报风格", noPersona.SystemPrompt);
        Assert.Contains("硬性规则", noPersona.SystemPrompt);
        Assert.Contains("语气与团队日报一致", noPersona.SystemPrompt);   // 默认语气示例仅无人设时出现

        var withPersona = new ReportGenerator(new FakeLlm(), "【向上汇报风格】只讲结果与价值");
        var sp = withPersona.SystemPrompt;
        Assert.Contains("汇报风格", sp);
        Assert.Contains("整句重写", sp);                                  // 强指令：要求重写而非微调
        Assert.Contains("只讲结果与价值", sp);
        Assert.DoesNotContain("语气与团队日报一致", sp);                  // 默认语气示例让位于人设
        // 注意：风格段标题也含"硬性规则"字样，锚点用规则段的完整起始串
        Assert.True(sp.IndexOf("硬性规则（优先级最高", StringComparison.Ordinal) > sp.IndexOf("只讲结果与价值", StringComparison.Ordinal),
            "硬性规则必须在人设之后压轴");
    }

    [Fact] // 人设不破坏输出校验：违规输出照样被拒
    public async Task Persona_DoesNotBypassValidation()
    {
        var llm = new FakeLlm(
            """{"YSMW-1":"进度50%"}""",
            """{"YSMW-1":"进度50%"}""");
        await Assert.ThrowsAsync<ReportGenerationException>(
            () => new ReportGenerator(llm, "- 措辞夸张").SummarizeAsync("today", Groups("YSMW-1")));
    }
}

using DailyReportAgent.Core.Llm;
using DailyReportAgent.Core.Tb;
using Xunit;

namespace DailyReportAgent.Core.Tests;

public class SprintProgressTests
{
    private static readonly DateTime Now = new(2026, 7, 9, 12, 0, 0);

    private static SprintTask Top(string uid, string title, bool done, string taskId,
        string module = "基础功能", DateTime? created = null) =>
        new(uid, title, done, taskId, "", module, created ?? Now.AddDays(-30));

    private static SprintTask Sub(string uid, string title, bool done, string parentId) =>
        new(uid, title, done, $"t{uid}", parentId, "", Now.AddDays(-30));

    // ===== 风险规则（设计稿三条，逐条锁定）=====

    [Fact]
    public void Risk_AllSubsDone_IsPendingClose()
    {
        var top = Top("100", "【技能】优化", done: false, "p1");
        var subs = new[] { Sub("101", "开发阶段：前端开发", true, "p1"), Sub("102", "测试阶段：执行测试", true, "p1") };
        Assert.Equal("待关单", SprintProgressBuilder.ComputeRisk(top, subs, 2, Now));
    }

    [Fact]
    public void Risk_DevDoneButAcceptancePending_IsStalled()
    {
        var top = Top("100", "【技能】优化", done: false, "p1");
        var subs = new[]
        {
            Sub("101", "开发阶段：前端开发", true, "p1"),
            Sub("102", "验收阶段：UI验收", false, "p1"),
        };
        Assert.Equal("收尾停滞", SprintProgressBuilder.ComputeRisk(top, subs, 1, Now));
    }

    [Fact]
    public void Risk_NoSubDoneAndOld_IsNotStarted_ButRecentIsNot()
    {
        var subs = new[] { Sub("101", "开发阶段：前端开发", false, "p1") };
        var old = Top("100", "【技能】优化", done: false, "p1", created: Now.AddDays(-8));
        Assert.Equal("未启动", SprintProgressBuilder.ComputeRisk(old, subs, 0, Now));
        var recent = Top("100", "【技能】优化", done: false, "p1", created: Now.AddDays(-3));
        Assert.Null(SprintProgressBuilder.ComputeRisk(recent, subs, 0, Now));
    }

    [Fact]
    public void Risk_DoneTop_HasNoRisk()
    {
        var top = Top("100", "【技能】优化", done: true, "p1");
        Assert.Null(SprintProgressBuilder.ComputeRisk(top, Array.Empty<SprintTask>(), 0, Now));
    }

    // ===== 聚合（岗位归属按层级字段，完成率按迭代全量口径）=====

    [Fact]
    public void Build_AggregatesSubsByParentAndCountsAll()
    {
        var tasks = new List<SprintTask>
        {
            Top("872", "【技能】技能显示三期优化和埋点", false, "p872"),
            Sub("873", "需求阶段：需求审核", true, "p872"),
            Sub("881", "验收阶段：UI验收", false, "p872"),
            Sub("883", "测试阶段：制作人验收", false, "p872"),
            Top("900", "【邮件】邮件二期", true, "p900"),
        };
        var r = SprintProgressBuilder.Build(tasks, "YSMW", "QT05", "0.0.1.0", Now);

        Assert.Equal(5, r.Total);                    // 完成率口径 = 迭代内全部任务（与 7b 的 783/528 一致）
        Assert.Equal(2, r.Done);
        Assert.Equal(2, r.Items.Count);              // 顶层单只有 2 个
        var t872 = r.Items.Single(i => i.TicketId == "YSMW-872");
        Assert.Equal(1, t872.SubDone);
        Assert.Equal(3, t872.SubTotal);
        Assert.Equal(new[] { "验收", "测试" }, t872.PendingStations);   // ExtractStage 去"阶段"字
    }

    // ===== 正文拼装（逐字符锁定关键行；D22 模块分组；D23 全文含清单）=====

    [Fact]
    public void BuildBody_ContainsHeaderRiskAndGroupedUndone()
    {
        var tasks = new List<SprintTask>
        {
            Top("872", "技能优化", false, "p872", module: "基础功能"),
            Sub("881", "验收阶段：UI验收", false, "p872"),
            Sub("876", "开发阶段：前端开发", true, "p872"),
            Top("911", "邮件二期", false, "p911", module: ""),
        };
        var r = SprintProgressBuilder.Build(tasks, "YSMW", "QT05", "0.0.1.0", Now);
        var body = SprintProgressBuilder.BuildBody(r, "本周整体推进正常。");

        Assert.Contains("【版本进度】0.0.1.0（QT05）  完成 1/4（25%）", body);
        Assert.Contains("【版本总结】\n本周整体推进正常。", body.Replace("\r\n", "\n"));
        Assert.Contains("1 YSMW-872 技能优化 — 未完成岗位：验收 [收尾停滞]", body);
        Assert.Contains("基础功能：\n  YSMW-872 技能优化（1/2）", body.Replace("\r\n", "\n"));
        Assert.Contains("其他：\n  YSMW-911 邮件二期（0/0）", body.Replace("\r\n", "\n"));   // 空模块归"其他"
    }

    // ===== 解析（真实响应形态：uniqueId 数字、customfields commongroup、ancestorIds）=====

    [Fact]
    public void ParseSprintTasks_ReadsModuleParentAndCreated()
    {
        const string json = """
        {"code":200,"result":[
          {"uniqueId":872,"content":"【技能】优化","isDone":false,"id":"p872","created":"2026-07-01T08:00:00.000Z",
           "customfields":[{"cfId":"x","type":"commongroup","value":[{"title":"基础功能"}]},{"cfId":"y","type":"rtf","value":[]}]},
          {"uniqueId":881,"content":"验收阶段：UI验收","isDone":false,"id":"t881","ancestorIds":["p872"]},
          {"content":"no uniqueId, skipped"}
        ]}
        """;
        var tasks = SprintProgressBuilder.ParseSprintTasks(json);
        Assert.Equal(2, tasks.Count);
        Assert.Equal("基础功能", tasks[0].Module);
        Assert.Equal("p872", tasks[1].ParentId);
        Assert.NotNull(tasks[0].Created);
    }

    // ===== LLM 总结校验（事实层：工单号白名单 + 禁"延期"）=====

    [Fact]
    public void SummaryValidate_RejectsUnknownTicketAndYanqi()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "YSMW-872" };
        Assert.True(SprintSummaryGenerator.Validate("YSMW-872 存在收尾风险。", known));
        Assert.False(SprintSummaryGenerator.Validate("YSMW-999 有风险。", known));      // 编造工单
        Assert.False(SprintSummaryGenerator.Validate("YSMW-872 可能延期。", known));    // 禁词
        Assert.False(SprintSummaryGenerator.Validate("", known));
    }

    private class FakeLlm : ILlmClient
    {
        private readonly Queue<string> _replies;
        public int Calls;
        public FakeLlm(params string[] replies) => _replies = new Queue<string>(replies);
        public Task<string> CompleteAsync(string s, string u, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(_replies.Count > 0 ? _replies.Dequeue() : "");
        }
    }

    [Fact]
    public async Task SummaryGenerator_RetriesOnceThenFallsBack()
    {
        var tasks = new List<SprintTask> { Top("872", "技能优化", false, "p872") };
        var report = SprintProgressBuilder.Build(tasks, "YSMW", "QT05", "0.0.1.0", Now);

        // 两次都违规（编造工单）→ fallback 固定文案
        var llm = new FakeLlm("WLZQ-1 有风险", "WLZQ-2 有风险");
        var text = await new SprintSummaryGenerator(llm).GenerateAsync(report);
        Assert.Equal(2, llm.Calls);
        Assert.Equal(SprintSummaryGenerator.Fallback(report), text);

        // 首次合规 → 直接采纳，只调一次
        var llm2 = new FakeLlm("版本推进正常，YSMW-872 需关注收尾。");
        var text2 = await new SprintSummaryGenerator(llm2).GenerateAsync(report);
        Assert.Equal(1, llm2.Calls);
        Assert.Contains("YSMW-872", text2);
    }
}

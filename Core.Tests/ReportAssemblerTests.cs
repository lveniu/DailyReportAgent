using DailyReportAgent.Core.Assembling;
using DailyReportAgent.Core.Models;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>SPEC §5.1 规则 1–7，逐字符比对。</summary>
public class ReportAssemblerTests
{
    private static readonly DateOnly D = new(2026, 7, 3);

    private static TicketGroup G(string id, string type, string? ver) =>
        new(id, type, ver, new List<CommitEntry> { new("repo", "r1", "u", "m", DateTime.Now) });

    [Fact] // 规则 1/2/3/6：完整装配逐字符比对
    public void Assemble_FullLayout_ExactMatch()
    {
        var today = new List<TicketGroup> { G("WLZQ-30886", "需求", "0.3.1.0") };
        var week = new List<TicketGroup>
        {
            G("WLZQ-30886", "需求", "0.3.1.0"),
            G("YSMW-756", "修复", null),
        };
        var todaySum = new Dictionary<string, string> { ["WLZQ-30886"] = "待联调" };
        var weekSum = new Dictionary<string, string>
        {
            ["WLZQ-30886"] = "副本镜头规则优化",
            ["YSMW-756"] = "改名后场景名不更新修复",
        };
        var standing = new List<string> { "AI 工作流使用对话trace分析整理，技能、工作流优化" };

        // 用户规则（2026-07）：本周标题后不空行；"需协调/预警"为"无"时整节省略
        var expected =
            "【今日】\n" +
            "\n" +
            "1【需求】WLZQ-30886【0.3.1.0】 待联调 【进行中】\n" +
            "\n" +
            "【本周】\n" +
            "1【需求】WLZQ-30886【0.3.1.0】 副本镜头规则优化 【进行中】\n" +
            "2【修复】YSMW-756 改名后场景名不更新修复 【进行中】\n" +
            "AI 工作流使用对话trace分析整理，技能、工作流优化";

        var actual = ReportAssembler.Assemble(D, today, week, todaySum, weekSum, standing)
            .Replace("\r\n", "\n");
        Assert.Equal(expected, actual);
    }

    [Fact] // 规则 4：today 空 → 固定行
    public void Assemble_EmptyToday_FixedLine()
    {
        var body = ReportAssembler.Assemble(D,
            new List<TicketGroup>(), new List<TicketGroup>(),
            new Dictionary<string, string>(), new Dictionary<string, string>(),
            new List<string>());
        Assert.Contains(ReportAssembler.NoCommitLine, body);
    }

    [Fact] // 规则 5：week 空 → 本周章节只列常驻项
    public void Assemble_EmptyWeek_OnlyStandingItems()
    {
        var body = ReportAssembler.Assemble(D,
            new List<TicketGroup>(), new List<TicketGroup>(),
            new Dictionary<string, string>(), new Dictionary<string, string>(),
            new List<string> { "常驻项A" }).Replace("\r\n", "\n");
        Assert.Contains("【本周】\n常驻项A", body);   // 紧凑排版：标题后不空行
    }

    [Fact] // 规则 2：OTHER 组条目行
    public void Assemble_OtherGroup_Format()
    {
        var today = new List<TicketGroup> { G(TicketGroup.OtherTicketId, "需求", null) };
        var sums = new Dictionary<string, string> { [TicketGroup.OtherTicketId] = "杂项提交整理" };
        var body = ReportAssembler.Assemble(D, today, new List<TicketGroup>(), sums,
            new Dictionary<string, string>(), new List<string>());
        Assert.Contains("1【其他】杂项提交整理 【进行中】", body);
    }

    [Fact] // 配置化：自定义标题 + 排序 + 关闭章节
    public void Assemble_CustomSections_TitleOrderToggle()
    {
        var today = new List<TicketGroup> { G("YSMW-1", "需求", null) };
        var sums = new Dictionary<string, string> { ["YSMW-1"] = "推进中" };
        var sections = new List<AppConfig.ReportSection>
        {
            new() { Kind = AppConfig.SectionKind.Week, Title = "【本周汇总】", Enabled = false },  // 关闭
            new() { Kind = AppConfig.SectionKind.Alert, Title = "【风险】", Enabled = true },      // 预警"无"整节省略
            new() { Kind = AppConfig.SectionKind.Today, Title = "【今日主攻】", Enabled = true },  // 改标题
        };

        var body = ReportAssembler.Assemble(D, today, new List<TicketGroup>(), sums,
            new Dictionary<string, string>(), new List<string>(), sections).Replace("\r\n", "\n");

        var expected =
            "【今日主攻】\n" +
            "\n" +
            "1【需求】YSMW-1 推进中 【进行中】";
        Assert.Equal(expected, body);
    }

    [Fact] // 配置化：全部关闭 → 空正文；空标题回退默认标题
    public void Assemble_SectionEdgeCases()
    {
        var none = ReportAssembler.Assemble(D,
            new List<TicketGroup>(), new List<TicketGroup>(),
            new Dictionary<string, string>(), new Dictionary<string, string>(),
            new List<string>(),
            new List<AppConfig.ReportSection>
            {
                new() { Kind = AppConfig.SectionKind.Today, Enabled = false },
            });
        Assert.Equal("", none);

        var blankTitle = ReportAssembler.Assemble(D,
            new List<TicketGroup>(), new List<TicketGroup>(),
            new Dictionary<string, string>(), new Dictionary<string, string>(),
            new List<string>(),
            new List<AppConfig.ReportSection>
            {
                new() { Kind = AppConfig.SectionKind.Today, Title = "  ", Enabled = true },
            }).Replace("\r\n", "\n");
        Assert.StartsWith("【今日】", blankTitle);
    }

    [Fact] // tb 状态标签：命中的用 API 判定，未命中固定【进行中】
    public void Assemble_StatusLabels_FromTb()
    {
        var today = new List<TicketGroup>
        {
            G("YSMW-1", "需求", null),
            G("YSMW-2", "需求", null),
        };
        var sums = new Dictionary<string, string> { ["YSMW-1"] = "a", ["YSMW-2"] = "b" };
        var labels = new Dictionary<string, string> { ["YSMW-1"] = "【完成】" };  // YSMW-2 查不到

        var body = ReportAssembler.Assemble(D, today, new List<TicketGroup>(), sums,
            new Dictionary<string, string>(), new List<string>(),
            AppConfig.ReportTemplateConfig.DefaultSections(), labels).Replace("\r\n", "\n");

        Assert.Contains("1【需求】YSMW-1 a 【完成】", body);
        Assert.Contains("2【需求】YSMW-2 b 【进行中】", body);
    }

    [Fact] // tb 标题注入：位于版本号与 AI 说明之间；无标题的工单格式不变
    public void Assemble_TitleLabels_Injected()
    {
        var today = new List<TicketGroup>
        {
            G2("YSMW-872", "需求", "0.0.1.0"),
            G2("YSMW-999", "需求", "0.0.1.0"),
        };
        var sums = new Dictionary<string, string> { ["YSMW-872"] = "新增技能解锁条件校验逻辑", ["YSMW-999"] = "x" };
        var titles = new Dictionary<string, string> { ["YSMW-872"] = "【技能】技能显示三期优化" };

        var body = ReportAssembler.Assemble(D, today, new List<TicketGroup>(),
            sums, new Dictionary<string, string>(), new List<string>(),
            AppConfig.ReportTemplateConfig.DefaultSections(),
            new Dictionary<string, string>(), null, titles).Replace("\r\n", "\n");

        Assert.Contains("1【需求】YSMW-872【0.0.1.0】 【技能】技能显示三期优化 新增技能解锁条件校验逻辑 【进行中】", body);
        Assert.Contains("2【需求】YSMW-999【0.0.1.0】 x 【进行中】", body);   // 无标题不受影响
    }

    [Fact] // 【昨日】章节：有提交则同今日排版；无提交整节省略
    public void Assemble_YesterdaySection()
    {
        var sections = new List<AppConfig.ReportSection>
        {
            new() { Kind = AppConfig.SectionKind.Today, Title = "【今日】", Enabled = true },
            new() { Kind = AppConfig.SectionKind.Yesterday, Title = "【昨日】", Enabled = true },
        };
        var today = new List<TicketGroup> { G2("A-1", "需求", null) };
        var yest = new List<TicketGroup> { G2("B-2", "需求", null) };
        var todaySums = new Dictionary<string, string> { ["A-1"] = "t" };
        var weekSums = new Dictionary<string, string> { ["B-2"] = "y" };

        var withYest = ReportAssembler.Assemble(D, today, new List<TicketGroup>(),
            todaySums, weekSums, new List<string>(), sections,
            new Dictionary<string, string>(), yest).Replace("\r\n", "\n");
        Assert.Contains("【昨日】\n\n1【需求】B-2 y 【进行中】", withYest);

        var noYest = ReportAssembler.Assemble(D, today, new List<TicketGroup>(),
            todaySums, weekSums, new List<string>(), sections,
            new Dictionary<string, string>(), new List<TicketGroup>()).Replace("\r\n", "\n");
        Assert.DoesNotContain("【昨日】", noYest);   // 空 → 整节省略
    }

    private static TicketGroup G2(string id, string type, string? ver) => G(id, type, ver);

    [Fact] // 配置化：默认章节等价于旧版三段结构（回归锚）
    public void Assemble_DefaultSections_MatchesLegacy()
    {
        var today = new List<TicketGroup> { G("A-1", "需求", null) };
        var sums = new Dictionary<string, string> { ["A-1"] = "x" };
        var legacy = ReportAssembler.Assemble(D, today, new List<TicketGroup>(), sums,
            new Dictionary<string, string>(), new List<string> { "常驻" });
        var viaConfig = ReportAssembler.Assemble(D, today, new List<TicketGroup>(), sums,
            new Dictionary<string, string>(), new List<string> { "常驻" },
            AppConfig.ReportTemplateConfig.DefaultSections());
        Assert.Equal(legacy, viaConfig);
    }

    [Fact] // 用户规则（2026-07）：条目按工单前缀分类——同前缀相邻、首现顺序、OTHER 殿后、组内原序
    public void OrderByPrefix_GroupsAdjacent_OtherLast()
    {
        var groups = new List<TicketGroup>
        {
            G(TicketGroup.OtherTicketId, "其他", null),   // OTHER 应殿后
            G("WLZQ-1", "需求", null),
            G("YSMW-2", "需求", null),
            G("WLZQ-3", "需求", null),
            G("YSMW-4", "需求", null),
        };
        var ordered = ReportAssembler.OrderByPrefix(groups).Select(g => g.TicketId).ToList();
        Assert.Equal(new[] { "WLZQ-1", "WLZQ-3", "YSMW-2", "YSMW-4", TicketGroup.OtherTicketId }, ordered);
    }

    [Fact] // 用户规则（2026-07）：前缀显示名注记 YSMW-872(QT05)；未配置的前缀不注
    public void Assemble_PrefixDisplayName_Annotated()
    {
        var week = new List<TicketGroup> { G("YSMW-872", "需求", "0.0.1.0"), G("ABCD-1", "需求", null) };
        var sums = new Dictionary<string, string> { ["YSMW-872"] = "x", ["ABCD-1"] = "y" };
        var sections = new List<AppConfig.ReportSection>
        {
            new() { Kind = AppConfig.SectionKind.Week, Title = "【本周】", Enabled = true },
        };
        var body = ReportAssembler.Assemble(D, new List<TicketGroup>(), week,
            new Dictionary<string, string>(), sums, new List<string>(), sections,
            new Dictionary<string, string>(), null, null,
            new Dictionary<string, string> { ["YSMW"] = "QT05" }).Replace("\r\n", "\n");
        Assert.Contains("1【需求】YSMW-872(QT05)【0.0.1.0】 x 【进行中】", body);
        Assert.Contains("2【需求】ABCD-1 y 【进行中】", body);   // 未配置显示名 → 原样
    }

    [Fact] // 显示名注记不破坏 WeekMerger 的工单识别（合并按工单号仍能覆盖）
    public void PrefixDisplay_DoesNotBreakWeekMerge()
    {
        var oldLines = new List<string> { "1【需求】YSMW-872(QT05)【0.0.1.0】 旧说明 【进行中】" };
        var newLines = new List<string> { "1【需求】YSMW-872(QT05)【0.0.1.0】 新说明 【后端完成】/【需求阶段-验收】" };
        var merged = WeekMerger.Merge(oldLines, newLines);
        Assert.Single(merged);
        Assert.Contains("新说明", merged[0]);   // 同工单覆盖生效
    }

    [Fact] // §5.2 规则 4：附录按仓库分组、失败仓库标注
    public void BuildAppendix_GroupsByRepo_MarksFailed()
    {
        var results = new List<CollectResult>
        {
            CollectResult.Ok("project-a", new List<CommitEntry>
            {
                new("project-a", "r12340", "u", "WLZQ-34794 修复月源水晶回滚问题\n详细说明", DateTime.Now),
            }),
            CollectResult.Fail("project-b", "timeout"),
        };

        var appendix = ReportAssembler.BuildAppendix(results).Replace("\r\n", "\n");
        Assert.Contains("## 附：原始提交（本周范围）", appendix);
        Assert.Contains("### project-a (1)", appendix);
        Assert.Contains("- r12340 WLZQ-34794 修复月源水晶回滚问题", appendix);
        Assert.DoesNotContain("详细说明", appendix);          // 只取首行
        Assert.Contains("### project-b (采集失败: timeout)", appendix);
    }
}

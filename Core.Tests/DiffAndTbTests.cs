using DailyReportAgent.Core;
using DailyReportAgent.Core.Collectors;
using DailyReportAgent.Core.Models;
using DailyReportAgent.Core.Tb;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>Diff 压缩与 Teambition 状态判定的契约测试。</summary>
public class DiffAndTbTests
{
    // ---- DiffFetcher.CompressDiff ----

    [Fact] // 保留 +/- 行与文件头，丢弃上下文与 @@ 行
    public void CompressDiff_KeepsChangeLinesOnly()
    {
        var raw = string.Join('\n', new[]
        {
            "Index: src/skill_panel.erl",
            "===================================================================",
            "--- src/skill_panel.erl\t(revision 100)",
            "+++ src/skill_panel.erl\t(revision 101)",
            "@@ -10,4 +10,5 @@",
            " context line",
            "-old_line(X) -> X.",
            "+new_line(X) -> X + 1.",
            "+added_line() -> ok.",
            " another context",
        });

        var compressed = DiffFetcher.CompressDiff(raw);

        Assert.Contains("Index: src/skill_panel.erl", compressed);
        Assert.Contains("-old_line(X) -> X.", compressed);
        Assert.Contains("+new_line(X) -> X + 1.", compressed);
        Assert.DoesNotContain("context line", compressed);
        Assert.DoesNotContain("@@", compressed);
        Assert.DoesNotContain("====", compressed);
    }

    [Fact] // 超限截断并标注；空输入返回空串
    public void CompressDiff_TruncatesAndHandlesEmpty()
    {
        var longDiff = string.Join('\n',
            Enumerable.Range(0, 200).Select(i => $"+line_{i}_padding_padding_padding_padding"));
        var compressed = DiffFetcher.CompressDiff(longDiff);
        Assert.True(compressed.Length <= DiffFetcher.MaxDiffCharsPerCommit + 50);
        Assert.Contains("(diff 已截断)", compressed);

        Assert.Equal("", DiffFetcher.CompressDiff(""));
        Assert.Equal("", DiffFetcher.CompressDiff("   "));
    }

    // ---- TbClient 解析与路由 ----

    [Fact] // uniqueId 精确匹配（数字/字符串两种形态）；无匹配返回 null
    public void ParseTaskStatus_MatchesUniqueId()
    {
        var json = """
        {"result":[
            {"uniqueId":871,"isDone":false,"progress":40,"content":"别的任务"},
            {"uniqueId":872,"isDone":true,"progress":100,"content":"技能显示三期"}
        ]}
        """;
        var hit = TbClient.ParseTaskStatus(json, "872");
        Assert.NotNull(hit);
        Assert.True(hit!.IsDone);
        Assert.Equal(100, hit.Progress);
        Assert.Equal("技能显示三期", hit.Title);   // content → 标题

        // content 缺失 → 标题空串
        var noTitle = TbClient.ParseTaskStatus("""{"result":[{"uniqueId":1,"isDone":false}]}""", "1");
        Assert.Equal("", noTitle!.Title);
    }

    [Fact] // ParseAllTasks：全量索引 uniqueId→状态；缺 uniqueId 跳过
    public void ParseAllTasks_IndexesByUniqueId()
    {
        var json = """
            {"result":[
              {"uniqueId":34794,"isDone":false,"content":"回滚月源水晶"},
              {"uniqueId":"872","isDone":true,"progress":100,"content":"技能三期"},
              {"isDone":false}
            ],"nextPageToken":"tok123"}
            """;
        var map = TbClient.ParseAllTasks(json);
        Assert.Equal(2, map.Count);
        Assert.False(map["34794"].IsDone);
        Assert.True(map["872"].IsDone);
        Assert.Equal("技能三期", map["872"].Title);
        Assert.Equal("tok123", TbClient.ParseNextPageToken(json));

        Assert.Null(TbClient.ParseNextPageToken("""{"result":[]}"""));
        Assert.Null(TbClient.ParseNextPageToken("""{"result":[],"nextPageToken":""}"""));
    }

    [Fact] // FindMemberId：name/nickname 精确匹配显示名 → userId；找不到 null
    public void FindMemberId_MatchesDisplayName()
    {
        var json = """
            {"result":[
              {"userId":"u1","name":"张三"},
              {"userId":"u2","name":"yutaoyuan","nickname":"余涛源"},
              {"id":"u3","name":"李四"}
            ]}
            """;
        Assert.Equal("u2", TbClient.FindMemberId(json, "余涛源"));    // nickname 命中
        Assert.Equal("u2", TbClient.FindMemberId(json, "yutaoyuan")); // name 命中
        Assert.Equal("u3", TbClient.FindMemberId(json, "李四"));      // 退回 id 字段
        Assert.Null(TbClient.FindMemberId(json, "王五"));             // 不存在
        Assert.Null(TbClient.FindMemberId("""{"code":403}""", "张三")); // 无 result

        // 诊断串包含成员名
        Assert.Contains("张三", TbClient.DescribeMembers(json));
    }

    [Fact] // ComputeSubLabel：总单/子单分层状态（872/1005 场景，用 tb 原生层级字段判定）
    public void ComputeSubLabel_HierarchyRules()
    {
        var parent = new TbTaskStatus(false, 0, "【技能】技能显示三期优化", TaskId: "T872");
        var doneKid = new TbTaskStatus(true, 100, "【后端】技能显示三期优化", TaskId: "T1005", ParentId: "T872");
        var pendKid = new TbTaskStatus(false, 0, "【前端】技能显示三期优化", TaskId: "T1006", ParentId: "T872");
        var stranger = new TbTaskStatus(true, 100, "无关任务", TaskId: "T9", ParentId: "T8");

        // 总单未完成 + 有完成子单 + 有未完成子单 →【子单完成】/【需求单{阶段}】（阶段取【tag】）
        Assert.Equal("【后端完成】/【需求阶段-前端】",
            TbClient.ComputeSubLabel(parent, new[] { parent, doneKid, pendKid, stranger }));

        // 子单全部完成 → 只有【子单完成】
        Assert.Equal("【后端完成】",
            TbClient.ComputeSubLabel(parent, new[] { parent, doneKid, stranger }));

        // 子单全未完成 → null（照常【进行中】）
        Assert.Null(TbClient.ComputeSubLabel(parent, new[] { parent, pendKid }));

        // 无子单 → null；总单已完成 → null（照常【完成】）
        Assert.Null(TbClient.ComputeSubLabel(parent, new[] { parent, stranger }));
        Assert.Null(TbClient.ComputeSubLabel(parent with { IsDone = true },
            new[] { parent, doneKid }));

        // 未完成子单标题无【tag】无冒号 → 阶段取前 8 字
        var noTagKid = pendKid with { Title = "联调与验收进行中" };
        Assert.Equal("【后端完成】/【需求阶段-联调与验收进行中】",
            TbClient.ComputeSubLabel(parent, new[] { parent, doneKid, noTagKid }));
    }

    [Fact] // ExtractStage：QT05 诊断实测子单标题为"美术阶段：UI设计"式（冒号分隔，非【tag】式）
    public void ExtractStage_Qt05RealTitles()
    {
        // 诊断输出的真实子单标题（#875/#876/#882）
        Assert.Equal("美术", TbClient.ExtractStage("美术阶段：UI设计"));
        Assert.Equal("开发", TbClient.ExtractStage("开发阶段：前端开发"));
        Assert.Equal("测试", TbClient.ExtractStage("测试阶段：执行测试"));
        // 冒号前无"阶段"后缀 → 原样保留；半角冒号同样适用
        Assert.Equal("联调", TbClient.ExtractStage("联调：与前端对接"));
        Assert.Equal("验收", TbClient.ExtractStage("验收:制作人验收"));
        // 【tag】式回退；无任何结构回退前 8 字
        Assert.Equal("前端", TbClient.ExtractStage("【前端】技能显示"));
        Assert.Equal("自由文本标题超过", TbClient.ExtractStage("自由文本标题超过八个字"));

        // 端到端：QT05 真实结构 → 第一个未完成子单是"美术阶段：UI设计"
        var parent = new TbTaskStatus(false, 0, "【技能】技能显示三期优化", TaskId: "T872");
        var kids = new[]
        {
            new TbTaskStatus(true, 100, "需求阶段：需求审核", TaskId: "T873", ParentId: "T872"),
            new TbTaskStatus(true, 100, "需求阶段：版本排期", TaskId: "T874", ParentId: "T872"),
            new TbTaskStatus(false, 0, "美术阶段：UI设计", TaskId: "T875", ParentId: "T872"),
            new TbTaskStatus(false, 0, "开发阶段：前端开发", TaskId: "T876", ParentId: "T872"),
        };
        Assert.Equal("【后端完成】/【需求阶段-美术】",
            TbClient.ComputeSubLabel(parent, kids.Prepend(parent)));
    }

    [Fact] // ParseAllTasks：层级字段提取（parentTaskId 优先，缺失取 ancestorIds 末项）
    public void ParseAllTasks_ExtractsHierarchy()
    {
        var json = """
            {"result":[
              {"uniqueId":872,"content":"总单","isDone":false,"id":"T872","ancestorIds":[]},
              {"uniqueId":1005,"content":"子单A","isDone":true,"id":"T1005","parentTaskId":"T872","executorId":"u1"},
              {"uniqueId":1006,"content":"子单B","isDone":false,"id":"T1006","ancestorIds":["Troot","T872"]}
            ]}
            """;
        var map = TbClient.ParseAllTasks(json);
        Assert.Equal("", map["872"].ParentId);
        Assert.Equal("T872", map["1005"].ParentId);      // parentTaskId 直取
        Assert.Equal("T872", map["1006"].ParentId);      // ancestorIds 末项 = 直接父级
        Assert.Equal("u1", map["1005"].ExecutorId);
        Assert.Equal("T872", map["872"].TaskId);
    }

    [Fact] // ExtractBizError：HTTP 200 内嵌业务错误识别（诊断脚本实测的 403 未安装场景）
    public void ExtractBizError_DetectsEmbedded403()
    {
        // 真实响应样本（tb_diag.py 在用户环境实测抓到）
        var b403 = """{"requestId":"9d2d35ba","traceId":"","code":403,"errorCode":"00003","errorMessage":"应用在该企业未安装或该应用不存在。","result":null}""";
        var err = TbClient.ExtractBizError(b403);
        Assert.NotNull(err);
        Assert.Contains("403", err);
        Assert.Contains("00003", err);
        Assert.Contains("应用在该企业未安装", err);

        // 正常响应 / code=200 / 无 code 字段 / 非对象 / 非 JSON → 均视为无业务错误
        Assert.Null(TbClient.ExtractBizError("""{"result":[{"uniqueId":1}]}"""));
        Assert.Null(TbClient.ExtractBizError("""{"code":200,"result":[]}"""));
        Assert.Null(TbClient.ExtractBizError("""[1,2,3]"""));
        Assert.Null(TbClient.ExtractBizError("not json"));
    }

    [Fact] // DescribeResult：诊断概况含条数与 uniqueId 样本；异常输入不抛
    public void DescribeResult_Diagnostics()
    {
        var json = """{"result":[{"uniqueId":871},{"uniqueId":"872"}]}""";
        var d = TbClient.DescribeResult(json);
        Assert.Contains("2 tasks returned", d);
        Assert.Contains("871", d);
        Assert.Contains("872", d);

        Assert.StartsWith("no result array", TbClient.DescribeResult("""{"code":403}"""));
        Assert.StartsWith("unparsable", TbClient.DescribeResult("<html>gateway error</html>"));

        var strJson = """{"result":[{"uniqueId":"872","isDone":false,"progress":60}]}""";
        var strHit = TbClient.ParseTaskStatus(strJson, "872");
        Assert.NotNull(strHit);
        Assert.False(strHit!.IsDone);

        Assert.Null(TbClient.ParseTaskStatus(json, "999"));
        Assert.Null(TbClient.ParseTaskStatus("""{"result":[]}""", "872"));
        Assert.Null(TbClient.ParseTaskStatus("{}", "872"));
    }

    [Fact] // 工单前缀提取
    public void TicketPrefix_Extraction()
    {
        Assert.Equal("YSMW", TbClient.TicketPrefix("YSMW-872"));
        Assert.Equal("WLZQ", TbClient.TicketPrefix("WLZQ-34700"));
        Assert.Equal("NODASH", TbClient.TicketPrefix("NODASH"));
    }

    [Fact] // 未启用/无项目时返回空结果，不发请求
    public async Task QueryStatus_DisabledOrEmpty_ReturnsEmpty()
    {
        var disabled = new TbClient(new AppConfig.TbConfig { Enabled = false });
        var r1 = await disabled.QueryStatusAsync(new[] { "YSMW-1" });
        Assert.Empty(r1);

        var noProjects = new TbClient(new AppConfig.TbConfig { Enabled = true });
        var r2 = await noProjects.QueryStatusAsync(new[] { "YSMW-1" });
        Assert.Empty(r2);
    }

    [Fact] // 前缀无匹配项目 → 跳过并记警告
    public async Task QueryStatus_UnknownPrefix_WarnsAndSkips()
    {
        var cfg = new AppConfig.TbConfig { Enabled = true };
        cfg.Projects.Add(new AppConfig.TbProjectConfig { Prefix = "YSMW", AppId = "a", ProjectId = "p", TenantId = "t" });
        var client = new TbClient(cfg);

        var r = await client.QueryStatusAsync(new[] { "WLZQ-34700" });
        Assert.Empty(r);
        Assert.Contains(client.Warnings, w => w.Contains("WLZQ"));
    }

    [Fact] // 自动定位迭代：按 uniqueId 精确匹配并取任务体 sprintId
    public void ExtractSprintId_MatchesUniqueIdAndReadsSprint()
    {
        const string json = """
            {"code":200,"result":[
              {"uniqueId":34735,"content":"a","sprintId":"695f6fa51a55336811a12f0c"},
              {"uniqueId":999,"content":"b","sprintId":"other000000000000000000"}
            ]}
            """;
        Assert.Equal("695f6fa51a55336811a12f0c", TbClient.ExtractSprintId(json, "34735"));
        Assert.Equal("other000000000000000000", TbClient.ExtractSprintId(json, "999"));
        Assert.Null(TbClient.ExtractSprintId(json, "888"));            // 无此工单
    }

    [Fact] // 任务无 sprintId 字段/为空 → null（不误取别的任务的值）
    public void ExtractSprintId_MissingOrEmptySprint_ReturnsNull()
    {
        Assert.Null(TbClient.ExtractSprintId(
            """{"code":200,"result":[{"uniqueId":1,"content":"x"}]}""", "1"));
        Assert.Null(TbClient.ExtractSprintId(
            """{"code":200,"result":[{"uniqueId":1,"sprintId":""}]}""", "1"));
        Assert.Null(TbClient.ExtractSprintId("""{"code":200}""", "1"));   // 无 result
    }
}

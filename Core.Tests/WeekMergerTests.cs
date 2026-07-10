using DailyReportAgent.Core.Assembling;
using Xunit;

namespace DailyReportAgent.Core.Tests;

public class WeekMergerTests
{
    [Fact] // 同工单覆盖 + 新工单追加 + 重排序号
    public void Merge_OverwriteSameTicket_AppendNew_Renumber()
    {
        var old_ = new List<string>
        {
            "1【需求】WLZQ-34700【0.3.1.0】 旧说明 【进行中】",
            "2【需求】YSMW-872【0.0.1.0】 旧技能说明 【进行中】",
        };
        var new_ = new List<string>
        {
            "1【需求】YSMW-872【0.0.1.0】 新技能说明 【完成】",   // 同工单 → 覆盖
            "2【需求】YSMW-999【0.0.1.0】 全新工单 【进行中】",   // 新 → 追加
        };

        var merged = WeekMerger.Merge(old_, new_);

        Assert.Equal(new[]
        {
            "1【需求】WLZQ-34700【0.3.1.0】 旧说明 【进行中】",   // 旧行保留
            "2【需求】YSMW-872【0.0.1.0】 新技能说明 【完成】",   // 覆盖，位置不变
            "3【需求】YSMW-999【0.0.1.0】 全新工单 【进行中】",   // 追加并重排序号
        }, merged);
    }

    [Fact] // 人工编辑的非工单行保留；新常驻项去重
    public void Merge_KeepsManualLines_DedupsStanding()
    {
        var old_ = new List<string>
        {
            "1【需求】A-1 x 【进行中】",
            "AI 工作流优化（85%）",           // 人工改过的常驻项
        };
        var new_ = new List<string>
        {
            "1【需求】A-1 y 【进行中】",
            "AI 工作流优化（85%）",           // 相同文本 → 去重
            "新常驻项",                        // 新文本 → 追加
        };

        var merged = WeekMerger.Merge(old_, new_);

        Assert.Equal(new[]
        {
            "1【需求】A-1 y 【进行中】",
            "AI 工作流优化（85%）",
            "新常驻项",
        }, merged);
    }

    [Fact] // 整体合并：只动【本周】章节，其余章节原样
    public void MergeWeekSection_OnlyTouchesWeek()
    {
        var oldBody = "【今日】\n\n1【需求】A-1 旧今日 【进行中】\n\n【本周】\n1【需求】A-1 旧周 【进行中】\n2【需求】B-2 上周边角 【进行中】";
        var newBody = "【今日】\n\n1【需求】A-1 新今日 【进行中】\n\n【本周】\n1【需求】A-1 新周 【完成】";

        var merged = WeekMerger.MergeWeekSection(oldBody, newBody, "【本周】");

        Assert.Contains("1【需求】A-1 新今日 【进行中】", merged);   // 今日用新
        Assert.Contains("1【需求】A-1 新周 【完成】", merged);       // 同工单覆盖
        Assert.Contains("2【需求】B-2 上周边角 【进行中】", merged); // 旧行保留
        Assert.DoesNotContain("旧周", merged);
    }

    [Fact] // 边界：旧正文无【本周】章节（新的一周第一天）→ 原样返回新正文
    public void MergeWeekSection_NoOldSection_ReturnsNew()
    {
        var oldBody = "【今日】\n\n1【需求】A-1 x 【进行中】";
        var newBody = "【本周】\n1【需求】A-1 y 【进行中】";
        Assert.Equal(newBody, WeekMerger.MergeWeekSection(oldBody, newBody, "【本周】"));
    }

    [Fact] // 章节提取：空行/下一章节/## 附录 终止
    public void ExtractSection_Boundaries()
    {
        var body = "【本周】\nline1\nline2\n\n【需协调/预警】无";
        Assert.Equal(new[] { "line1", "line2" }, WeekMerger.ExtractSection(body, "【本周】"));
        Assert.Null(WeekMerger.ExtractSection(body, "【不存在】"));

        var body2 = "【本周】\nline1\n## 附：原始提交";
        Assert.Equal(new[] { "line1" }, WeekMerger.ExtractSection(body2, "【本周】"));
    }
}

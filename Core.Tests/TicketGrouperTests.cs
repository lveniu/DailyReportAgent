using DailyReportAgent.Core.Grouping;
using DailyReportAgent.Core.Models;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>SPEC §3.5 规则 1–5。</summary>
public class TicketGrouperTests
{
    private static CommitEntry C(string rev, string msg, int hour, int day = 1) =>
        new("repo", rev, "u", msg, new DateTime(2026, 7, day, hour, 0, 0));

    [Fact] // 规则 1：第一个工单号匹配；无匹配归 OTHER
    public void Group_ExtractsFirstTicketId_NoMatchGoesOther()
    {
        var groups = TicketGrouper.Group(new[]
        {
            C("r1", "WLZQ-34794 YSMW-1 修改", 9),   // 取第一个
            C("r2", "没有工单号的杂项提交", 10),
        });

        Assert.Equal(2, groups.Count);
        Assert.Equal("WLZQ-34794", groups[0].TicketId);
        Assert.Equal(TicketGroup.OtherTicketId, groups[1].TicketId);
    }

    [Fact] // 规则 2：组内任一命中 fix|修复|bug（忽略大小写）→ 修复
    public void Group_EntryType_FixDetection()
    {
        var groups = TicketGrouper.Group(new[]
        {
            C("r1", "YSMW-756 改名后场景名不更新", 9),
            C("r2", "YSMW-756 Fix 场景名刷新", 10),
            C("r3", "YSMW-911 邮件二期优化", 11),
        });

        Assert.Equal("修复", groups.Single(g => g.TicketId == "YSMW-756").EntryType);
        Assert.Equal("需求", groups.Single(g => g.TicketId == "YSMW-911").EntryType);
    }

    [Fact] // 规则 3：最先出现的非空版本号；无 → null
    public void Group_Version_FirstNonEmpty()
    {
        var groups = TicketGrouper.Group(new[]
        {
            C("r1", "WLZQ-30886 无版本提交", 9),
            C("r2", "WLZQ-30886【0.3.1.0】副本镜头", 10),
            C("r3", "YSMW-969 无版本", 11),
        });

        Assert.Equal("0.3.1.0", groups.Single(g => g.TicketId == "WLZQ-30886").Version);
        Assert.Null(groups.Single(g => g.TicketId == "YSMW-969").Version);
    }

    [Fact] // 规则 4：组内升序；组列表按最早提交升序；OTHER 固定最后
    public void Group_Ordering()
    {
        var groups = TicketGrouper.Group(new[]
        {
            C("r5", "无工单号最早", 6),
            C("r2", "YSMW-2 second", 9),
            C("r3", "YSMW-1 first-later", 12),
            C("r1", "YSMW-1 first-early", 8),
        });

        Assert.Equal(new[] { "YSMW-1", "YSMW-2", TicketGroup.OtherTicketId },
            groups.Select(g => g.TicketId).ToArray());
        Assert.Equal(new[] { "r1", "r3" }, groups[0].Commits.Select(c => c.Revision).ToArray());
    }

    [Fact] // 规则 5：空输入 → 空输出
    public void Group_Empty_ReturnsEmpty()
    {
        Assert.Empty(TicketGrouper.Group(Array.Empty<CommitEntry>()));
    }
}

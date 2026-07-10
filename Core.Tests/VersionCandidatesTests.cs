using DailyReportAgent.Core.Grouping;
using DailyReportAgent.Core.Models;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>周进度版本候选：从近30日提交标题提取（前缀, 版本）对的契约。</summary>
public class VersionCandidatesTests
{
    private static CommitEntry E(string msg) =>
        new("repo", "r1", "a", msg, new DateTime(2026, 7, 1, 10, 0, 0));

    [Fact]
    public void Extract_UserSampleFormat_YieldsPrefixVersionPair()
    {
        // 用户给的真实格式：【需求】WLZQ-34735【0.3.1.0】…
        var r = VersionCandidates.Extract(new[] { E("【需求】WLZQ-34735【0.3.1.0】修复月源水晶") });
        Assert.Single(r);
        Assert.Equal(("WLZQ", "0.3.1.0"), r[0]);
    }

    [Fact]
    public void Extract_DedupAndMissingPartsSkipped()
    {
        var r = VersionCandidates.Extract(new[]
        {
            E("【需求】WLZQ-34735【0.3.1.0】a"),
            E("【需求】WLZQ-30886【0.3.1.0】b"),   // 同前缀同版本 → 去重
            E("【需求】YSMW-872【0.0.1.0】c"),
            E("no ticket 【0.9.9.9】"),            // 无工单号 → 跳过
            E("【修复】WLZQ-1 no version"),        // 无版本号 → 跳过
        });
        Assert.Equal(2, r.Count);
        Assert.Contains(("WLZQ", "0.3.1.0"), r);
        Assert.Contains(("YSMW", "0.0.1.0"), r);
    }

    [Fact]
    public void Extract_OrderPrefixAscThenVersionDesc_NumericAware()
    {
        var r = VersionCandidates.Extract(new[]
        {
            E("【需求】YSMW-1【0.0.1.0】"),
            E("【需求】WLZQ-2【0.3.2.0】"),
            E("【需求】WLZQ-3【0.3.10.0】"),   // 数值感知：0.3.10.0 > 0.3.2.0
        });
        Assert.Equal(new[] { ("WLZQ", "0.3.10.0"), ("WLZQ", "0.3.2.0"), ("YSMW", "0.0.1.0") }, r);
    }

    [Fact]
    public void Extract_Empty_ReturnsEmpty()
    {
        Assert.Empty(VersionCandidates.Extract(Array.Empty<CommitEntry>()));
    }

    [Fact]
    public void ExtractDetailed_CollectsTicketsPerVersion_DedupKeepsOrder()
    {
        var r = VersionCandidates.ExtractDetailed(new[]
        {
            E("【需求】WLZQ-34735【0.3.1.0】a"),
            E("【需求】WLZQ-30886【0.3.1.0】b"),
            E("【需求】WLZQ-34735【0.3.1.0】重复提交"),   // 同工单去重
            E("【需求】YSMW-872【0.0.1.0】c"),
        });
        Assert.Equal(2, r.Count);
        var wlzq = r.Single(c => c.Prefix == "WLZQ");
        Assert.Equal(new[] { "WLZQ-34735", "WLZQ-30886" }, wlzq.Tickets);   // 按出现顺序
        Assert.Equal(new[] { "YSMW-872" }, r.Single(c => c.Prefix == "YSMW").Tickets);
    }
}

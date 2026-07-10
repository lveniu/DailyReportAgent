using DailyReportAgent.Core;
using DailyReportAgent.Core.Collectors;
using DailyReportAgent.Core.Models;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>SVN 采集契约：输出条件与错误分支。FakeSvnClient 打桩，不碰真实 svn。</summary>
public class SvnCollectorTests
{
    private class FakeSvnClient : ISvnClient
    {
        public Func<(int, string, string)>? OnLog;
        public Func<int, (int, string, string)>? OnDiff;
        public string? CapturedUser;
        public string? CapturedPassword;
        public bool Detect() => true;
        public (int, string, string) Log(string p, DateOnly f, DateOnly t, int timeout, string username = "", string password = "")
        {
            CapturedUser = username;
            CapturedPassword = password;
            return OnLog!.Invoke();
        }
        public (int, string, string) Diff(string p, int rev, int timeout, string username = "", string password = "")
            => OnDiff?.Invoke(rev) ?? (1, "", "no diff stub");
    }

    private static readonly AppConfig.SvnRepoConfig Repo = new() { Name = "project-a", Path = "/tmp/wc" };
    private static readonly DateOnly From = new(2026, 6, 29);
    private static readonly DateOnly To = new(2026, 7, 3);

    private static string UtcIso(DateTime local) =>
        local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.000000'Z'");

    private static string Xml(params string[] entries) =>
        $"""<?xml version="1.0"?><log>{string.Join("", entries)}</log>""";

    private static string Entry(int rev, string author, DateTime local, string msg) =>
        $"""<logentry revision="{rev}"><author>{author}</author><date>{UtcIso(local)}</date><msg>{msg}</msg></logentry>""";

    [Fact] // 窗口内、作者匹配、r 前缀、升序
    public void Collect_FiltersAuthorAndDate_SortsAscending()
    {
        var xml = Xml(
            Entry(12341, "yutaoyuan", new DateTime(2026, 7, 1, 15, 0, 0), "WLZQ-1 later"),
            Entry(12340, "yutaoyuan", new DateTime(2026, 7, 1, 10, 0, 0), "WLZQ-1 earlier"),
            Entry(12342, "someone", new DateTime(2026, 7, 1, 11, 0, 0), "not mine"),
            Entry(12343, "yutaoyuan", new DateTime(2026, 6, 28, 10, 0, 0), "out of range"));

        var fake = new FakeSvnClient { OnLog = () => (0, xml, "") };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);

        Assert.True(r.Success);
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal("r12340", r.Entries[0].Revision);
        Assert.Equal("r12341", r.Entries[1].Revision);
        Assert.All(r.Entries, e => Assert.Equal("yutaoyuan", e.Author));
        Assert.All(r.Entries, e => Assert.Matches(@"^r[1-9][0-9]*$", e.Revision));
    }

    [Fact] // -v 输出的 paths 解析为变更文件；无 paths 时 Changes 为空集合
    public void Collect_ParsesChangedPaths()
    {
        var withPaths =
            $"""<logentry revision="10"><author>yutaoyuan</author><date>{UtcIso(new DateTime(2026, 7, 1, 10, 0, 0))}</date>""" +
            """<paths><path action="M">/trunk/src/skill_panel.erl</path><path action="A">/trunk/proto/skill.proto</path></paths>""" +
            """<msg>YSMW-872 提交代码</msg></logentry>""";
        var xml = Xml(withPaths,
            Entry(11, "yutaoyuan", new DateTime(2026, 7, 1, 11, 0, 0), "no paths entry"));

        var fake = new FakeSvnClient { OnLog = () => (0, xml, "") };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);

        Assert.True(r.Success);
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal(new[] { "/trunk/src/skill_panel.erl", "/trunk/proto/skill.proto" }, r.Entries[0].Changes);
        Assert.Empty(r.Entries[1].Changes);   // 缺 paths 兼容
    }

    [Fact] // 多作者：逗号/空格分隔任一匹配；空串不过滤
    public void Collect_MultipleAuthors()
    {
        var xml = Xml(
            Entry(1, "yutaoyuan", new DateTime(2026, 7, 1, 9, 0, 0), "a"),
            Entry(2, "yty", new DateTime(2026, 7, 1, 10, 0, 0), "b"),
            Entry(3, "other", new DateTime(2026, 7, 1, 11, 0, 0), "c"));

        var fake = new FakeSvnClient { OnLog = () => (0, xml, "") };
        var multi = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan, yty", 30);
        Assert.Equal(2, multi.Entries.Count);   // other 被过滤

        var none = new SvnCollector(fake).Collect(Repo, From, To, "", 30);
        Assert.Equal(3, none.Entries.Count);    // 空串不过滤

        // 分隔符变体：中文逗号、顿号、分号
        Assert.Equal(new[] { "a", "b", "c" }, SvnCollector.ParseAuthors("a，b、c;").OrderBy(x => x));
    }

    [Fact] // 精确匹配区分大小写
    public void Collect_AuthorCaseSensitive()
    {
        var xml = Xml(Entry(1, "YuTaoYuan", new DateTime(2026, 7, 1, 10, 0, 0), "m"));
        var fake = new FakeSvnClient { OnLog = () => (0, xml, "") };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);
        Assert.True(r.Success);
        Assert.Empty(r.Entries);
    }

    [Fact] // 0 条匹配 → 空列表 Success=true
    public void Collect_NoMatch_EmptyListSuccess()
    {
        var fake = new FakeSvnClient { OnLog = () => (0, Xml(), "") };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);
        Assert.True(r.Success);
        Assert.Empty(r.Entries);
        Assert.Null(r.FailReason);
    }

    [Fact] // 超时
    public void Collect_Timeout_FailsWithReason()
    {
        var fake = new FakeSvnClient { OnLog = () => throw new TimeoutException() };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);
        Assert.False(r.Success);
        Assert.Equal("timeout", r.FailReason);
        Assert.Empty(r.Entries);
    }

    [Fact] // 退出码非 0 → svn_error + stderr 前 200 字符
    public void Collect_NonZeroExit_SvnError_StderrInWarnings()
    {
        var longErr = new string('e', 300);
        var fake = new FakeSvnClient { OnLog = () => (1, "", longErr) };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);
        Assert.False(r.Success);
        Assert.Equal("svn_error", r.FailReason);
        Assert.Equal(200, r.Warnings[0].Length);
    }

    [Fact] // working copy 报错归类 invalid_path
    public void Collect_NotWorkingCopy_InvalidPath()
    {
        var fake = new FakeSvnClient { OnLog = () => (1, "", "svn: E155007: '/tmp/wc' is not a working copy") };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);
        Assert.False(r.Success);
        Assert.Equal("invalid_path", r.FailReason);
    }

    [Fact] // 认证失败归类 auth_failed
    public void Collect_AuthFailed_Classified()
    {
        var fake = new FakeSvnClient { OnLog = () => (1, "", "svn: E170001: Authentication failed") };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);
        Assert.False(r.Success);
        Assert.Equal("auth_failed", r.FailReason);
    }

    [Fact] // 配置了账密 → 解密后传给 svn client
    public void Collect_WithCredentials_PassesToClient()
    {
        var repo = new AppConfig.SvnRepoConfig
        {
            Name = "p", Path = "/x", Username = "user1",
            PasswordEnc = Security.PasswordProtector.Protect("pw123")
        };
        var fake = new FakeSvnClient { OnLog = () => (0, Xml(), "") };
        new SvnCollector(fake).Collect(repo, From, To, "yutaoyuan", 30);
        Assert.Equal("user1", fake.CapturedUser);
        Assert.Equal("pw123", fake.CapturedPassword);
    }

    [Fact] // 缺 author/date 字段 → 跳过 + warning，整体成功
    public void Collect_MissingField_SkipsWithWarning()
    {
        var xml = Xml(
            $"""<logentry revision="7"><date>{UtcIso(new DateTime(2026, 7, 1, 10, 0, 0))}</date><msg>anonymous</msg></logentry>""",
            Entry(8, "yutaoyuan", new DateTime(2026, 7, 1, 11, 0, 0), "ok"));
        var fake = new FakeSvnClient { OnLog = () => (0, xml, "") };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);
        Assert.True(r.Success);
        Assert.Single(r.Entries);
        Assert.Contains(r.Warnings, w => w.Contains("skipped r7"));
    }

    [Fact] // 坏 XML 不抛异常
    public void Collect_BadXml_NoThrow()
    {
        var fake = new FakeSvnClient { OnLog = () => (0, "<<<not xml", "") };
        var r = new SvnCollector(fake).Collect(Repo, From, To, "yutaoyuan", 30);
        Assert.False(r.Success);
        Assert.Equal("svn_error", r.FailReason);
    }
}

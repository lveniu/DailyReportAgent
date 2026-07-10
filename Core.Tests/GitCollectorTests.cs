using DailyReportAgent.Core;
using DailyReportAgent.Core.Collectors;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>Git 采集契约：解析、过滤、排序、错误分支。FakeGitClient 打桩。</summary>
public class GitCollectorTests : IDisposable
{
    private class FakeGitClient : IGitClient
    {
        public Func<(int, string, string)>? OnLog;
        public Func<string, (int, string, string)>? OnDiff;
        public bool Detect() => true;
        public (int, string, string) Log(string p, DateOnly f, DateOnly t, string author, int timeout)
            => OnLog!.Invoke();
        public (int, string, string) Diff(string p, string hash, int timeout)
            => OnDiff?.Invoke(hash) ?? (1, "", "no diff stub");
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dra-git-" + Guid.NewGuid().ToString("N"));
    private AppConfig.GitRepoConfig Repo => new() { Name = "tool-x", Path = _dir, Author = "yutaoyuan" };
    private static readonly DateOnly From = new(2026, 6, 29);
    private static readonly DateOnly To = new(2026, 7, 3);

    public GitCollectorTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private const char FS = GitClient.FieldSep;
    private const char RS = GitClient.RecordSep;

    // 新格式：RecordSep 在记录开头，subject 后第 5 字段为 --name-only 文件清单
    private static string Rec(string hash, string author, string isoDate, string subject, string files = "") =>
        $"{RS}{hash}{FS}{author}{FS}{isoDate}{FS}{subject}{FS}\n{files}\n";

    [Fact] // 正常解析 + 升序 + 作者精确过滤
    public void Collect_ParsesAndFilters()
    {
        var stdout =
            Rec("bbb2222", "yutaoyuan", "2026-07-01T15:00:00+08:00", "YSMW-2 later") +
            Rec("aaa1111", "yutaoyuan", "2026-07-01T10:00:00+08:00", "YSMW-1 earlier") +
            Rec("ccc3333", "someone-else", "2026-07-01T11:00:00+08:00", "not mine");

        var fake = new FakeGitClient { OnLog = () => (0, stdout, "") };
        var r = new GitCollector(fake).Collect(Repo, From, To, 30);

        Assert.True(r.Success);
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal("aaa1111", r.Entries[0].Revision);   // 升序
        Assert.Equal("bbb2222", r.Entries[1].Revision);
        Assert.All(r.Entries, e => Assert.Equal("yutaoyuan", e.Author));
    }

    [Fact] // --name-only 文件清单解析进 Changes；无文件时为空集合
    public void Collect_ParsesChangedFiles()
    {
        var stdout =
            Rec("abc1111", "yutaoyuan", "2026-07-01T10:00:00+08:00", "YSMW-872 提交代码",
                "src/skill_panel.erl\nproto/skill.proto") +
            Rec("def2222", "yutaoyuan", "2026-07-01T11:00:00+08:00", "empty commit", "");

        var fake = new FakeGitClient { OnLog = () => (0, stdout, "") };
        var r = new GitCollector(fake).Collect(Repo, From, To, 30);

        Assert.True(r.Success);
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal(new[] { "src/skill_panel.erl", "proto/skill.proto" }, r.Entries[0].Changes);
        Assert.Empty(r.Entries[1].Changes);
    }

    [Fact] // 时间窗二次校验：窗外剔除
    public void Collect_OutOfWindow_Excluded()
    {
        var stdout = Rec("ddd4444", "yutaoyuan", "2026-06-28T10:00:00+08:00", "out of range");
        var fake = new FakeGitClient { OnLog = () => (0, stdout, "") };
        var r = new GitCollector(fake).Collect(Repo, From, To, 30);
        Assert.True(r.Success);
        Assert.Empty(r.Entries);
    }

    [Fact] // 0 条 → 空列表 Success=true
    public void Collect_Empty_Success()
    {
        var fake = new FakeGitClient { OnLog = () => (0, "", "") };
        var r = new GitCollector(fake).Collect(Repo, From, To, 30);
        Assert.True(r.Success);
        Assert.Empty(r.Entries);
    }

    [Fact] // 路径不存在 → invalid_path（不调 git）
    public void Collect_MissingDir_InvalidPath()
    {
        var repo = new AppConfig.GitRepoConfig { Name = "x", Path = Path.Combine(_dir, "nope"), Author = "a" };
        var fake = new FakeGitClient { OnLog = () => throw new InvalidOperationException("should not be called") };
        var r = new GitCollector(fake).Collect(repo, From, To, 30);
        Assert.False(r.Success);
        Assert.Equal("invalid_path", r.FailReason);
    }

    [Fact] // 非 git 仓库报错归类 invalid_path
    public void Collect_NotGitRepo_InvalidPath()
    {
        var fake = new FakeGitClient { OnLog = () => (128, "", "fatal: not a git repository (or any of the parent directories): .git") };
        var r = new GitCollector(fake).Collect(Repo, From, To, 30);
        Assert.False(r.Success);
        Assert.Equal("invalid_path", r.FailReason);
    }

    [Fact] // 超时
    public void Collect_Timeout()
    {
        var fake = new FakeGitClient { OnLog = () => throw new TimeoutException() };
        var r = new GitCollector(fake).Collect(Repo, From, To, 30);
        Assert.False(r.Success);
        Assert.Equal("timeout", r.FailReason);
    }

    [Fact] // 畸形记录跳过 + warning，其余正常
    public void Collect_MalformedRecord_SkippedWithWarning()
    {
        var stdout = "garbage-without-separators" + RS + "\n" +
                     Rec("eee5555", "yutaoyuan", "2026-07-02T09:00:00+08:00", "ok");
        var fake = new FakeGitClient { OnLog = () => (0, stdout, "") };
        var r = new GitCollector(fake).Collect(Repo, From, To, 30);
        Assert.True(r.Success);
        Assert.Single(r.Entries);
        Assert.Contains(r.Warnings, w => w.Contains("malformed"));
    }
}

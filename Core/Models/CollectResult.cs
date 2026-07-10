namespace DailyReportAgent.Core.Models;

/// <summary>SPEC §1：单仓库采集结果。失败以字段表达，禁止抛异常。</summary>
public record CollectResult(
    string RepoName,
    bool Success,
    List<CommitEntry> Entries,     // Success=false 时为空列表
    string? FailReason,            // "timeout" | "svn_error" | "invalid_path"
    List<string> Warnings
)
{
    public static CollectResult Ok(string repo, List<CommitEntry> entries, List<string>? warnings = null)
        => new(repo, true, entries, null, warnings ?? new List<string>());

    public static CollectResult Fail(string repo, string reason, List<string>? warnings = null)
        => new(repo, false, new List<CommitEntry>(), reason, warnings ?? new List<string>());
}

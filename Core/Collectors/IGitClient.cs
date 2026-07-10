namespace DailyReportAgent.Core.Collectors;

/// <summary>git.exe 子进程抽象——测试打桩点。</summary>
public interface IGitClient
{
    bool Detect();

    /// <summary>
    /// 执行 git log（读本地仓库，无需网络/凭证）。
    /// 成功返回 (ExitCode, StdOut, StdErr)；超时抛 TimeoutException。
    /// </summary>
    (int ExitCode, string StdOut, string StdErr) Log(
        string repoPath, DateOnly from, DateOnly toExclusive, string author, int timeoutSeconds);

    /// <summary>git show：单个提交的代码差异（读本地）。</summary>
    (int ExitCode, string StdOut, string StdErr) Diff(
        string repoPath, string commitHash, int timeoutSeconds);
}

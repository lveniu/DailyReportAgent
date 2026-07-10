namespace DailyReportAgent.Core.Collectors;

/// <summary>svn.exe 子进程抽象——测试打桩点。</summary>
public interface ISvnClient
{
    /// <summary>svn 是否可用（启动检测）。</summary>
    bool Detect();

    /// <summary>
    /// 执行 svn log --xml。username/password 为空串时不附加凭证参数（走本机缓存）。
    /// 成功返回 (ExitCode, StdOut, StdErr)；超时抛 TimeoutException（由 SvnCollector 转 CollectResult.Fail）。
    /// </summary>
    (int ExitCode, string StdOut, string StdErr) Log(
        string pathOrUrl, DateOnly from, DateOnly toExclusive, int timeoutSeconds,
        string username = "", string password = "");

    /// <summary>svn diff -c N：单个版本的代码差异。revisionNumber 不带 r 前缀。</summary>
    (int ExitCode, string StdOut, string StdErr) Diff(
        string pathOrUrl, int revisionNumber, int timeoutSeconds,
        string username = "", string password = "");
}

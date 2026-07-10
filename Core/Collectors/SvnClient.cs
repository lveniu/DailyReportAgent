using System.Diagnostics;
using System.Text;

namespace DailyReportAgent.Core.Collectors;

/// <summary>svn.exe 子进程封装。超时杀进程；--non-interactive 防挂起；支持仓库级账密。</summary>
public class SvnClient : ISvnClient
{
    private readonly string _svnExe;

    public SvnClient(string svnExe = "svn") => _svnExe = svnExe;

    public bool Detect()
    {
        try
        {
            var (code, _, _) = Run(new[] { "--version", "--quiet" }, 10);
            return code == 0;
        }
        catch
        {
            return false;
        }
    }

    public (int ExitCode, string StdOut, string StdErr) Log(
        string pathOrUrl, DateOnly from, DateOnly toExclusive, int timeoutSeconds,
        string username = "", string password = "")
    {
        var args = new List<string>
        {
            "log", pathOrUrl, "--xml", "-v",   // -v：附带每次提交的变更路径（零额外网络往返）
            "-r", $"{{{from:yyyy-MM-dd}}}:{{{toExclusive:yyyy-MM-dd}}}",
            "--non-interactive"
        };
        if (!string.IsNullOrEmpty(username))
        {
            args.Add("--username"); args.Add(username);
        }
        if (!string.IsNullOrEmpty(password))
        {
            args.Add("--password"); args.Add(password);
            args.Add("--no-auth-cache");   // 显式凭证不写入本机缓存
        }
        return Run(args.ToArray(), timeoutSeconds);
    }

    public (int ExitCode, string StdOut, string StdErr) Diff(
        string pathOrUrl, int revisionNumber, int timeoutSeconds,
        string username = "", string password = "")
    {
        var args = new List<string>
        {
            "diff", pathOrUrl, "-c", revisionNumber.ToString(),
            "--non-interactive"
        };
        if (!string.IsNullOrEmpty(username))
        {
            args.Add("--username"); args.Add(username);
        }
        if (!string.IsNullOrEmpty(password))
        {
            args.Add("--password"); args.Add(password);
            args.Add("--no-auth-cache");
        }
        return Run(args.ToArray(), timeoutSeconds);
    }

    private (int, string, string) Run(string[] args, int timeoutSeconds)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _svnExe,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start svn process");

        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();

        if (!proc.WaitForExit(timeoutSeconds * 1000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* already exited */ }
            throw new TimeoutException($"svn timed out after {timeoutSeconds}s");
        }

        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }
}

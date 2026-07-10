using System.Diagnostics;
using System.Text;

namespace DailyReportAgent.Core.Collectors;

/// <summary>
/// git.exe 子进程封装。只读本地仓库（D15 裁决：不做远程 clone/fetch）。
/// log 输出用 %x1f 字段分隔 + %x1e 记录分隔，规避 message 含换行的解析问题。
/// </summary>
public class GitClient : IGitClient
{
    public const char FieldSep = '\x1f';
    public const char RecordSep = '\x1e';

    private readonly string _gitExe;

    public GitClient(string gitExe = "git") => _gitExe = gitExe;

    public bool Detect()
    {
        try
        {
            var (code, _, _) = Run(new[] { "--version" }, ".", 10);
            return code == 0;
        }
        catch
        {
            return false;
        }
    }

    public (int ExitCode, string StdOut, string StdErr) Log(
        string repoPath, DateOnly from, DateOnly toExclusive, string author, int timeoutSeconds)
    {
        // --since/--until 按本地时区；author 空则不过滤（在 collector 层再精确匹配）
        var args = new List<string>
        {
            "log",
            $"--since={from:yyyy-MM-dd}T00:00:00",
            $"--until={toExclusive:yyyy-MM-dd}T00:00:00",
            "--date=iso-strict",
            // RecordSep 置于记录开头；subject 后的第 5 字段 = --name-only 输出的变更文件清单
            $"--pretty=format:{RecordSep}%h{FieldSep}%an{FieldSep}%ad{FieldSep}%s{FieldSep}",
            "--name-only",     // 每次提交附带变更文件（读本地，零开销）
            "--no-merges"
        };
        if (!string.IsNullOrEmpty(author))
        {
            // 多作者（逗号等分隔）→ 正则或连接；精确过滤仍在 collector 层完成
            var alts = SvnCollector.ParseAuthors(author);
            if (alts.Count > 0)
                args.Insert(1, $"--author={string.Join("|", alts)}");
        }

        return Run(args.ToArray(), repoPath, timeoutSeconds);
    }

    public (int ExitCode, string StdOut, string StdErr) Diff(
        string repoPath, string commitHash, int timeoutSeconds)
    {
        // --unified=1 压缩上下文行；--no-color 保输出干净
        return Run(new[] { "show", commitHash, "--unified=1", "--no-color", "--pretty=format:" },
            repoPath, timeoutSeconds);
    }

    private (int, string, string) Run(string[] args, string workDir, int timeoutSeconds)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _gitExe,
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("failed to start git process");

        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();

        if (!proc.WaitForExit(timeoutSeconds * 1000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"git timed out after {timeoutSeconds}s");
        }

        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }
}

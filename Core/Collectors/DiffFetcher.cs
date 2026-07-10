using DailyReportAgent.Core.Models;
using DailyReportAgent.Core.Security;

namespace DailyReportAgent.Core.Collectors;

/// <summary>
/// 逐提交拉取代码差异并压缩（确定性代码）：只保留 +/- 变更行与文件头，
/// 单提交限长防 LLM 上下文膨胀。失败静默降级（DiffText 保持 null，流程不中断）。
/// </summary>
public class DiffFetcher
{
    /// <summary>单提交差异送入 LLM 的最大字符数。</summary>
    public const int MaxDiffCharsPerCommit = 1500;

    private readonly ISvnClient _svn;
    private readonly IGitClient _git;

    public DiffFetcher(ISvnClient svn, IGitClient git)
    {
        _svn = svn;
        _git = git;
    }

    /// <summary>为 SVN 提交填充 DiffText。revision 形如 r12345。</summary>
    public void FillSvnDiffs(IReadOnlyList<CommitEntry> entries, AppConfig.SvnRepoConfig repo,
        int timeoutSeconds, List<string> warnings)
    {
        var password = PasswordProtector.Unprotect(repo.PasswordEnc);
        foreach (var e in entries)
        {
            if (!int.TryParse(e.Revision.TrimStart('r'), out var rev)) continue;
            try
            {
                var (code, stdout, _) = _svn.Diff(repo.Path, rev, timeoutSeconds, repo.Username, password);
                if (code == 0) e.DiffText = CompressDiff(stdout);
                else warnings.Add($"diff {e.Revision} failed");
            }
            catch (Exception ex)
            {
                warnings.Add($"diff {e.Revision}: {Head(ex.Message)}");
            }
        }
    }

    /// <summary>为 Git 提交填充 DiffText。</summary>
    public void FillGitDiffs(IReadOnlyList<CommitEntry> entries, AppConfig.GitRepoConfig repo,
        int timeoutSeconds, List<string> warnings)
    {
        foreach (var e in entries)
        {
            try
            {
                var (code, stdout, _) = _git.Diff(repo.Path, e.Revision, timeoutSeconds);
                if (code == 0) e.DiffText = CompressDiff(stdout);
                else warnings.Add($"diff {e.Revision} failed");
            }
            catch (Exception ex)
            {
                warnings.Add($"diff {e.Revision}: {Head(ex.Message)}");
            }
        }
    }

    /// <summary>
    /// 压缩 unified diff：保留文件头（Index:/---/+++/diff --git）与 +/- 变更行，
    /// 丢弃上下文行与 @@ 行；超限截断并标注。空 diff 返回空串。
    /// </summary>
    internal static string CompressDiff(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var line in raw.Split('\n'))
        {
            var l = line.TrimEnd('\r');
            var keep =
                l.StartsWith("Index: ", StringComparison.Ordinal) ||
                l.StartsWith("diff --git", StringComparison.Ordinal) ||
                l.StartsWith("--- ", StringComparison.Ordinal) ||
                l.StartsWith("+++ ", StringComparison.Ordinal) ||
                (l.StartsWith('+') && !l.StartsWith("+++", StringComparison.Ordinal)) ||
                (l.StartsWith('-') && !l.StartsWith("---", StringComparison.Ordinal));
            if (!keep) continue;

            if (sb.Length + l.Length + 1 > MaxDiffCharsPerCommit)
            {
                sb.AppendLine("...(diff 已截断)");
                break;
            }
            sb.AppendLine(l);
        }
        return sb.ToString().TrimEnd();
    }

    private static string Head(string s) => s.Length <= 120 ? s : s[..120];
}

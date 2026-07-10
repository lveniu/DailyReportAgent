using System.Globalization;
using DailyReportAgent.Core.Models;

namespace DailyReportAgent.Core.Collectors;

/// <summary>Git 采集：读本地仓库，作者+日期过滤。与 SvnCollector 同契约：不抛异常。</summary>
public class GitCollector
{
    private readonly IGitClient _git;

    public GitCollector(IGitClient git) => _git = git;

    public CollectResult Collect(AppConfig.GitRepoConfig repo, DateOnly from, DateOnly to, int timeoutSeconds)
    {
        var warnings = new List<string>();
        string stdout;
        try
        {
            if (!Directory.Exists(repo.Path))
                return CollectResult.Fail(repo.Name, "invalid_path", warnings);

            var (exitCode, outText, errText) = _git.Log(repo.Path, from, to.AddDays(1), repo.Author, timeoutSeconds);
            if (exitCode != 0)
            {
                var head = errText.Length > 200 ? errText[..200] : errText;
                warnings.Add(head);
                var reason = errText.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
                    ? "invalid_path" : "git_error";
                return CollectResult.Fail(repo.Name, reason, warnings);
            }
            stdout = outText;
        }
        catch (TimeoutException)
        {
            return CollectResult.Fail(repo.Name, "timeout", warnings);
        }
        catch (Exception ex)
        {
            warnings.Add(ex.Message.Length > 200 ? ex.Message[..200] : ex.Message);
            return CollectResult.Fail(repo.Name, "git_error", warnings);
        }

        var entries = ParseLog(stdout, repo.Name, from, to, repo.Author, warnings);
        return CollectResult.Ok(repo.Name, entries, warnings);
    }

    /// <summary>
    /// 解析 ␞%h␟%an␟%ad␟%s␟(变更文件清单) 格式（--name-only）。
    /// git --author 是包含匹配，这里再按精确相等过滤一次（与 SVN 行为一致，作者名空则不过滤）。
    /// 时间窗二次校验（时区边界防御）。第 5 字段缺失（如空提交）时变更清单为空，兼容处理。
    /// </summary>
    internal static List<CommitEntry> ParseLog(string stdout, string repoName, DateOnly from, DateOnly to, string author, List<string> warnings)
    {
        var result = new List<CommitEntry>();
        var authors = SvnCollector.ParseAuthors(author);   // 同 SVN：支持逗号等分隔的多作者
        var fromDt = from.ToDateTime(TimeOnly.MinValue);
        var toDtExclusive = to.AddDays(1).ToDateTime(TimeOnly.MinValue);

        foreach (var record in stdout.Split(GitClient.RecordSep, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = record.Trim('\n', '\r', ' ');
            if (line.Length == 0) continue;

            var parts = line.Split(GitClient.FieldSep);
            if (parts.Length is not (4 or 5))
            {
                warnings.Add($"skipped malformed record: {Truncate(line, 60)}");
                continue;
            }

            var (hash, an, ad, subject) = (parts[0], parts[1], parts[2], parts[3]);

            if (authors.Count > 0 && !authors.Contains(an)) continue;

            if (!DateTimeOffset.TryParse(ad, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
            {
                warnings.Add($"skipped {hash}: bad date '{ad}'");
                continue;
            }
            var local = dto.LocalDateTime;
            if (local < fromDt || local >= toDtExclusive) continue;

            // 第 5 字段：--name-only 附带的变更文件（换行分隔）
            List<string>? changed = null;
            if (parts.Length == 5)
                changed = parts[4]
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();

            result.Add(new CommitEntry(repoName, hash, an, subject, local, changed));
        }

        return result.OrderBy(e => e.Timestamp).ToList();
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];
}

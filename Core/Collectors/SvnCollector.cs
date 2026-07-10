using System.Globalization;
using System.Xml.Linq;
using DailyReportAgent.Core.Models;
using DailyReportAgent.Core.Security;

namespace DailyReportAgent.Core.Collectors;

/// <summary>SVN 采集：日期范围 + 作者过滤。禁止向调用方抛异常，一切失败以 CollectResult 表达。</summary>
public class SvnCollector
{
    private readonly ISvnClient _svn;

    public SvnCollector(ISvnClient svn) => _svn = svn;

    public CollectResult Collect(AppConfig.SvnRepoConfig repo, DateOnly from, DateOnly to, string author, int timeoutSeconds)
    {
        string stdout;
        var warnings = new List<string>();
        try
        {
            var password = PasswordProtector.Unprotect(repo.PasswordEnc);
            var (exitCode, outText, errText) = _svn.Log(
                repo.Path, from, to.AddDays(1), timeoutSeconds, repo.Username, password);
            if (exitCode != 0)
            {
                var stderrHead = errText.Length > 200 ? errText[..200] : errText;
                warnings.Add(stderrHead);
                var reason = errText.Contains("E155007") || errText.Contains("E170000")
                             || errText.Contains("is not a working copy")
                    ? "invalid_path"
                    : errText.Contains("E170001") || errText.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase)
                        ? "auth_failed" : "svn_error";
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
            return CollectResult.Fail(repo.Name, "svn_error", warnings);
        }

        try
        {
            var entries = ParseXml(stdout, repo.Name, from, to, author, warnings);
            return CollectResult.Ok(repo.Name, entries, warnings);
        }
        catch (Exception ex)
        {
            warnings.Add("xml parse error: " + (ex.Message.Length > 200 ? ex.Message[..200] : ex.Message));
            return CollectResult.Fail(repo.Name, "svn_error", warnings);
        }
    }

    /// <summary>
    /// author 支持多个：逗号/分号/空格/顿号分隔（如 "yutaoyuan, yty"），任一精确匹配即保留；
    /// 空串不过滤。返回匹配集合。
    /// </summary>
    internal static HashSet<string> ParseAuthors(string author) =>
        author.Split(new[] { ',', ';', '，', '；', '、', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
              .ToHashSet(StringComparer.Ordinal);

    /// <summary>时间窗过滤（本地时区）、作者精确匹配（支持多个）、r 前缀、升序、空列表合法；缺字段跳过并记 warning。</summary>
    internal static List<CommitEntry> ParseXml(string xml, string repoName, DateOnly from, DateOnly to, string author, List<string> warnings)
    {
        var doc = XDocument.Parse(xml);
        var result = new List<CommitEntry>();
        var authors = ParseAuthors(author);

        var fromDt = from.ToDateTime(TimeOnly.MinValue);
        var toDtExclusive = to.AddDays(1).ToDateTime(TimeOnly.MinValue);

        foreach (var entry in doc.Descendants("logentry"))
        {
            var rev = entry.Attribute("revision")?.Value;
            var authorEl = entry.Element("author");
            var dateEl = entry.Element("date");

            if (authorEl is null || dateEl is null)
            {
                warnings.Add($"skipped r{rev ?? "?"}: missing field");
                continue;
            }

            if (authors.Count > 0 && !authors.Contains(authorEl.Value)) continue;

            var utc = DateTime.Parse(dateEl.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            var local = utc.ToLocalTime();
            if (local < fromDt || local >= toDtExclusive) continue;

            var msg = entry.Element("msg")?.Value ?? string.Empty;
            // -v 输出的 <paths><path>…</path></paths>；无 -v 时为 null，保持兼容
            var paths = entry.Element("paths")?.Elements("path")
                .Select(p => p.Value.Trim())
                .Where(p => p.Length > 0)
                .ToList();
            result.Add(new CommitEntry(repoName, $"r{rev}", authorEl.Value, msg, local, paths));
        }

        return result.OrderBy(e => e.Timestamp).ToList();
    }
}

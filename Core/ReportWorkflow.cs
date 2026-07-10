using DailyReportAgent.Core.Assembling;
using DailyReportAgent.Core.Collectors;
using DailyReportAgent.Core.Grouping;
using DailyReportAgent.Core.Llm;
using DailyReportAgent.Core.Models;
using DailyReportAgent.Core.Tb;

namespace DailyReportAgent.Core;

/// <summary>
/// 固定工作流编排：采集(SVN+Git, 周范围) → diff 拉取 → 切分今日 → 聚合 → tb 状态 → LLM×2 → 装配。
/// App 层只调用本类，不写业务逻辑。
/// </summary>
public class ReportWorkflow
{
    public record GenerateResult(
        string AssembledBody,
        string Appendix,
        List<CollectResult> WeekResults,
        int TodayCommits,
        int WeekCommits,
        List<string> CollectFailedRepos,
        bool AllReposFailed,
        bool NoCommits,
        List<string> TbWarnings
    );

    private readonly SvnCollector _svnCollector;
    private readonly GitCollector _gitCollector;
    private readonly ReportGenerator _generator;
    private readonly AppConfig _cfg;
    private readonly DiffFetcher? _diffFetcher;
    private readonly ITbClient? _tbClient;

    public ReportWorkflow(AppConfig cfg, SvnCollector svnCollector, GitCollector gitCollector,
        ReportGenerator generator, DiffFetcher? diffFetcher = null, ITbClient? tbClient = null)
    {
        _cfg = cfg;
        _svnCollector = svnCollector;
        _gitCollector = gitCollector;
        _generator = generator;
        _diffFetcher = diffFetcher;
        _tbClient = tbClient;
    }

    /// <summary>本周一（date 为周一则当天；周日按 ISO 归上一周）。</summary>
    public static DateOnly WeekMonday(DateOnly date)
    {
        var dow = (int)date.DayOfWeek;
        var offset = dow == 0 ? 6 : dow - 1;
        return date.AddDays(-offset);
    }

    /// <summary>上一个工作日：周一 → 上周五；其余 → 前一天（周末生成按自然日回退）。</summary>
    public static DateOnly PreviousWorkday(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday => date.AddDays(-3),
        DayOfWeek.Sunday => date.AddDays(-2),   // 周日生成 → 上周五
        _ => date.AddDays(-1),
    };

    /// <param name="authorOverride">组员日报：覆盖所有仓库的作者过滤（svn 账号名 / git 作者名）；
    /// null = 本人日报（SVN 用仓库账号名，Git 用仓库作者名）。</param>
    public async Task<GenerateResult> GenerateAsync(
        DateOnly date,
        IReadOnlyList<AppConfig.SvnRepoConfig> svnRepos,
        IReadOnlyList<AppConfig.GitRepoConfig> gitRepos,
        string svnAuthor,
        CancellationToken ct = default,
        string? authorOverride = null)
    {
        var monday = WeekMonday(date);
        var prevWorkday = PreviousWorkday(date);
        var yesterdayEnabled = _cfg.ReportTemplate.EffectiveSections()
            .Any(s => s.Kind == AppConfig.SectionKind.Yesterday);
        // 昨日章节启用且上一工作日跨周（周一）时，把采集起点提前到上周五
        var collectFrom = yesterdayEnabled && prevWorkday < monday ? prevWorkday : monday;

        // 采集：SVN + Git，一仓库一次调用，失败互不影响
        var weekResults = new List<CollectResult>();
        var diffWarnings = new List<string>();
        foreach (var repo in svnRepos)
        {
            // 作者过滤：组员覆盖 > 仓库账号名（SVN 提交作者=账号名）> 全局用户名
            var author = authorOverride
                ?? (!string.IsNullOrEmpty(repo.Username) ? repo.Username : svnAuthor);
            var r = _svnCollector.Collect(repo, collectFrom, date, author, _cfg.Svn.TimeoutSeconds);
            // diff 拉取（可关）：失败静默降级，不影响日报
            if (r.Success && _cfg.Svn.FetchDiff && _diffFetcher is not null)
                _diffFetcher.FillSvnDiffs(r.Entries, repo, _cfg.Svn.TimeoutSeconds, diffWarnings);
            weekResults.Add(r);
        }
        foreach (var repo in gitRepos)
        {
            // 组员覆盖：临时替换 git 作者过滤（原配置不落盘）
            var effRepo = authorOverride is null ? repo
                : new AppConfig.GitRepoConfig { Name = repo.Name, Path = repo.Path, Author = authorOverride };
            var r = _gitCollector.Collect(effRepo, collectFrom, date, _cfg.Svn.TimeoutSeconds);
            if (r.Success && _cfg.Svn.FetchDiff && _diffFetcher is not null)
                _diffFetcher.FillGitDiffs(r.Entries, effRepo, _cfg.Svn.TimeoutSeconds, diffWarnings);
            weekResults.Add(r);
        }

        var okResults = weekResults.Where(r => r.Success).ToList();
        var failedRepos = weekResults.Where(r => !r.Success).Select(r => r.RepoName).ToList();

        if (okResults.Count == 0 && weekResults.Count > 0)
            return new GenerateResult("", "", weekResults, 0, 0, failedRepos, true, false, new List<string>());

        var allEntries = okResults.SelectMany(r => r.Entries).OrderBy(e => e.Timestamp).ToList();
        // 本周条目：从周一起（采集起点可能提前到上周五，须重新过滤）
        var weekEntries = allEntries.Where(e => DateOnly.FromDateTime(e.Timestamp) >= monday).ToList();
        var todayEntries = weekEntries.Where(e => DateOnly.FromDateTime(e.Timestamp) == date).ToList();
        var yesterdayEntries = allEntries.Where(e => DateOnly.FromDateTime(e.Timestamp) == prevWorkday).ToList();

        // 聚合
        var todayGroups = TicketGrouper.Group(todayEntries);
        var weekGroups = TicketGrouper.Group(weekEntries);
        var yesterdayGroups = yesterdayEnabled ? TicketGrouper.Group(yesterdayEntries) : new List<TicketGroup>();

        // tb API：查工单完成态+标题（覆盖本周∪昨日；查不到固定【进行中】、无标题，不猜测）
        var tbWarnings = new List<string>(diffWarnings);
        var statusLabels = new Dictionary<string, string>();
        var titleLabels = new Dictionary<string, string>();
        if (_tbClient is not null && _cfg.Teambition.Enabled)
        {
            var allTickets = weekGroups.Concat(yesterdayGroups).Select(g => g.TicketId)
                .Where(id => id != Models.TicketGroup.OtherTicketId).Distinct().ToList();
            try
            {
                var statuses = await _tbClient.QueryStatusAsync(allTickets, ct);
                foreach (var (id, s) in statuses)
                {
                    // 分层标签优先：总单未完成但子单完成 →【子单完成】/【需求单{阶段}】
                    statusLabels[id] = s.SubLabel ?? (s.IsDone ? "【完成】" : "【进行中】");
                    if (s.Title.Length > 0) titleLabels[id] = s.Title;
                }
                if (_tbClient is TbClient real) tbWarnings.AddRange(real.Warnings);
            }
            catch (Exception ex)
            {
                tbWarnings.Add("tb 查询失败: " + ex.Message);
            }
        }

        // LLM：today/week 各一次；空组跳过
        var todaySummaries = await _generator.SummarizeAsync("today", todayGroups, ct);
        var weekSummaries = await _generator.SummarizeAsync("week", weekGroups, ct);

        // 昨日跨周（=上周五）时，其工单可能不在本周组里：单独补一次摘要并合并
        IReadOnlyDictionary<string, string> yesterdaySummaries = weekSummaries;
        var missingYesterday = yesterdayGroups
            .Where(g => !weekSummaries.ContainsKey(g.TicketId)).ToList();
        if (missingYesterday.Count > 0)
        {
            var extra = await _generator.SummarizeAsync("week", missingYesterday, ct);
            var merged = new Dictionary<string, string>(weekSummaries);
            foreach (var (k, v) in extra) merged[k] = v;
            yesterdaySummaries = merged;
        }

        // 前缀显示名映射（如 YSMW→QT05）：来自 tb 项目配置，未启用 tb 也生效
        var prefixDisplay = _cfg.Teambition.Projects
            .Where(p => p.Prefix.Length > 0 && p.DisplayName.Length > 0)
            .GroupBy(p => p.Prefix)
            .ToDictionary(g => g.Key, g => g.First().DisplayName);

        // 装配（昨日复用周摘要字典；跨周场景已合并补齐）
        var body = ReportAssembler.Assemble(date, todayGroups, weekGroups, todaySummaries,
            yesterdaySummaries, _cfg.StandingItems, _cfg.ReportTemplate.EffectiveSections(),
            statusLabels, yesterdayGroups, titleLabels, prefixDisplay);
        var appendix = ReportAssembler.BuildAppendix(weekResults);

        return new GenerateResult(body, appendix, weekResults,
            todayEntries.Count, weekEntries.Count, failedRepos,
            false, weekEntries.Count == 0, tbWarnings);
    }
}

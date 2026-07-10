namespace DailyReportAgent.Core.Models;

/// <summary>SPEC §5.2：日报文档（frontmatter 字段 + 正文）。</summary>
public class ReportDocument
{
    public DateOnly Date { get; set; }
    public ReportStatus Status { get; set; } = ReportStatus.Draft;
    public DateTime? SentAt { get; set; }
    public int TodayCommits { get; set; }
    public int WeekCommits { get; set; }
    public List<string> CollectFailed { get; set; } = new();

    /// <summary>正文（不含 frontmatter，含模板正文与附录）。</summary>
    public string Body { get; set; } = string.Empty;
}

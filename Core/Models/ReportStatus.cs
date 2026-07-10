namespace DailyReportAgent.Core.Models;

/// <summary>SPEC §1：日报状态机。frontmatter 中以小写字符串持久化。</summary>
public enum ReportStatus
{
    Draft,
    Sent,
    Failed
}

public static class ReportStatusExtensions
{
    public static string ToFrontmatter(this ReportStatus s) => s switch
    {
        ReportStatus.Draft => "draft",
        ReportStatus.Sent => "sent",
        ReportStatus.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(s))
    };

    public static ReportStatus? ParseFrontmatter(string? raw) => raw?.Trim() switch
    {
        "draft" => ReportStatus.Draft,
        "sent" => ReportStatus.Sent,
        "failed" => ReportStatus.Failed,
        _ => null
    };
}

namespace DailyReportAgent.Core.Models;

/// <summary>SPEC §1：工单聚合组。</summary>
public record TicketGroup(
    string TicketId,            // ^[A-Z]+-\d+$，或字面值 "OTHER"
    string EntryType,           // "需求" | "修复"
    string? Version,            // 形如 "0.3.1.0"，提取不到为 null
    List<CommitEntry> Commits   // 非空，按 Timestamp 升序
)
{
    public const string OtherTicketId = "OTHER";
}

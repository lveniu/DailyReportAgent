namespace DailyReportAgent.Core.Models;

/// <summary>SPEC §1：统一提交模型。</summary>
public record CommitEntry(
    string RepoName,      // 配置中的仓库别名，非空
    string Revision,      // 格式：^r[1-9][0-9]*$
    string Author,        // 非空
    string Message,       // log message 全文，保留换行，可为空串
    DateTime Timestamp,   // 本地时区
    List<string>? ChangedPaths = null   // 本次提交的变更文件路径；未采集到为 null/空
)
{
    public IReadOnlyList<string> Changes => ChangedPaths ?? (IReadOnlyList<string>)Array.Empty<string>();

    /// <summary>压缩后的代码差异（仅 +/- 行，限长）；null 表示未拉取或拉取失败。</summary>
    public string? DiffText { get; set; }
}

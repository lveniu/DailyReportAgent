using System.Text;
using DailyReportAgent.Core.Models;

namespace DailyReportAgent.Core.Vault;

/// <summary>SPEC §5.2：保存到 Obsidian vault。UTF-8 无 BOM；覆盖规则四分支。</summary>
public class VaultWriter
{
    private readonly string _vaultPath;
    private readonly string _reportDir;

    public VaultWriter(string vaultPath, string reportDir)
    {
        _vaultPath = vaultPath;
        _reportDir = reportDir;
    }

    public string GetReportPath(DateOnly date)
        => Path.Combine(_vaultPath, _reportDir, $"{date:yyyy-MM-dd}.md");

    public enum SaveOutcome { Written, NeedsConfirm }

    /// <summary>
    /// 覆盖规则：不存在→写入；draft/failed→覆盖重置 draft；
    /// sent 或损坏→NeedsConfirm（force=true 才覆盖重建）。
    /// </summary>
    public SaveOutcome Save(ReportDocument doc, bool force = false)
    {
        var path = GetReportPath(doc.Date);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        if (File.Exists(path))
        {
            var existing = FrontmatterSerializer.Parse(File.ReadAllText(path, Encoding.UTF8));
            var needConfirm = existing is null                    // 损坏
                              || existing.Status == ReportStatus.Sent;
            if (needConfirm && !force) return SaveOutcome.NeedsConfirm;
        }

        // 写入即重置为 draft、sent_at 置 null（SPEC §5.2 覆盖规则）
        doc.Status = ReportStatus.Draft;
        doc.SentAt = null;

        File.WriteAllText(path, FrontmatterSerializer.Serialize(doc), new UTF8Encoding(false));
        return SaveOutcome.Written;
    }

    public ReportDocument? Load(DateOnly date)
    {
        var path = GetReportPath(date);
        if (!File.Exists(path)) return null;
        return FrontmatterSerializer.Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    /// <summary>推送后状态回写（F4 副作用）。</summary>
    public void UpdateStatus(DateOnly date, ReportStatus status, DateTime? sentAt)
    {
        var doc = Load(date) ?? throw new InvalidOperationException($"report {date:yyyy-MM-dd} missing or corrupted");
        doc.Status = status;
        doc.SentAt = sentAt;
        var path = GetReportPath(date);
        File.WriteAllText(path, FrontmatterSerializer.Serialize(doc), new UTF8Encoding(false));
    }
}

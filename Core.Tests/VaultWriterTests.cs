using DailyReportAgent.Core.Models;
using DailyReportAgent.Core.Vault;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>SPEC §5.2：frontmatter 往返 + 覆盖规则四分支。</summary>
public class VaultWriterTests : IDisposable
{
    private readonly string _vault = Path.Combine(Path.GetTempPath(), "dra-vault-" + Guid.NewGuid().ToString("N"));
    private VaultWriter Writer => new(_vault, "日报");
    private static readonly DateOnly D = new(2026, 7, 3);

    public VaultWriterTests() => Directory.CreateDirectory(_vault);
    public void Dispose() => Directory.Delete(_vault, true);

    private static ReportDocument Doc() => new()
    {
        Date = D,
        Status = ReportStatus.Draft,
        TodayCommits = 4,
        WeekCommits = 17,
        CollectFailed = new List<string> { "project-b" },
        Body = "【今日】\n\n1【需求】X-1 摘要 【进行中】\n\n【需协调/预警】无\n\n## 附：原始提交（本周范围）\n### a (0)"
    };

    [Fact] // frontmatter 往返：字段值不变
    public void Frontmatter_RoundTrip_FieldsPreserved()
    {
        var doc = Doc();
        doc.SentAt = new DateTime(2026, 7, 3, 18, 30, 0);
        doc.Status = ReportStatus.Sent;

        var parsed = FrontmatterSerializer.Parse(FrontmatterSerializer.Serialize(doc));
        Assert.NotNull(parsed);
        Assert.Equal(D, parsed!.Date);
        Assert.Equal(ReportStatus.Sent, parsed.Status);
        Assert.NotNull(parsed.SentAt);
        Assert.Equal(4, parsed.TodayCommits);
        Assert.Equal(17, parsed.WeekCommits);
        Assert.Equal(new List<string> { "project-b" }, parsed.CollectFailed);
        Assert.Equal(doc.Body.Replace("\r\n", "\n"), parsed.Body.Replace("\r\n", "\n"));
    }

    [Fact] // 损坏内容 → null，不猜状态
    public void Frontmatter_Corrupted_ReturnsNull()
    {
        Assert.Null(FrontmatterSerializer.Parse("no frontmatter at all"));
        Assert.Null(FrontmatterSerializer.Parse("---\nstatus: banana\n---\nbody"));
        Assert.Null(FrontmatterSerializer.Parse("---\ndate: 2026-07-03\n---\nbody")); // 缺必填字段
    }

    [Fact] // 覆盖规则行 1：不存在 → 写入 draft
    public void Save_NewFile_WritesDraft()
    {
        var outcome = Writer.Save(Doc());
        Assert.Equal(VaultWriter.SaveOutcome.Written, outcome);
        var loaded = Writer.Load(D);
        Assert.Equal(ReportStatus.Draft, loaded!.Status);
        Assert.Null(loaded.SentAt);
    }

    [Fact] // 覆盖规则行 2：draft/failed → 直接覆盖并重置 draft
    public void Save_ExistingDraftOrFailed_Overwrites()
    {
        Writer.Save(Doc());
        Writer.UpdateStatus(D, ReportStatus.Failed, null);

        var doc2 = Doc();
        doc2.Body = "updated";
        Assert.Equal(VaultWriter.SaveOutcome.Written, Writer.Save(doc2));
        var loaded = Writer.Load(D);
        Assert.Equal(ReportStatus.Draft, loaded!.Status);
        Assert.StartsWith("updated", loaded.Body);
    }

    [Fact] // 覆盖规则行 3：sent → NeedsConfirm；force 后覆盖且重置
    public void Save_ExistingSent_NeedsConfirm_ForceResets()
    {
        Writer.Save(Doc());
        Writer.UpdateStatus(D, ReportStatus.Sent, DateTime.Now);

        Assert.Equal(VaultWriter.SaveOutcome.NeedsConfirm, Writer.Save(Doc()));

        Assert.Equal(VaultWriter.SaveOutcome.Written, Writer.Save(Doc(), force: true));
        var loaded = Writer.Load(D);
        Assert.Equal(ReportStatus.Draft, loaded!.Status);
        Assert.Null(loaded.SentAt);
    }

    [Fact] // 覆盖规则行 4：损坏文件 → 同 sent 处理
    public void Save_CorruptedFile_NeedsConfirm()
    {
        var path = Writer.GetReportPath(D);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "garbage without frontmatter");

        Assert.Equal(VaultWriter.SaveOutcome.NeedsConfirm, Writer.Save(Doc()));
        Assert.Equal(VaultWriter.SaveOutcome.Written, Writer.Save(Doc(), force: true));
    }

    [Fact] // UTF-8 无 BOM
    public void Save_NoBom()
    {
        Writer.Save(Doc());
        var bytes = File.ReadAllBytes(Writer.GetReportPath(D));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }
}

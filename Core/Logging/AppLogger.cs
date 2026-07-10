using System.Text;

namespace DailyReportAgent.Core.Logging;

public record LogEntry(DateTime Time, string Category, bool Success, string Detail);

/// <summary>
/// 双份日志（D18）：内存环形缓冲（UI 日志页读）+ 每日文件（%APPDATA%\DailyReportAgent\logs\yyyy-MM-dd.log，保留 30 天）。
/// 线程安全（定时器线程与 UI 线程都会写）。
/// </summary>
public class AppLogger
{
    public const int MaxMemoryEntries = 500;
    public const int RetentionDays = 30;

    private readonly object _lock = new();
    private readonly LinkedList<LogEntry> _memory = new();
    private readonly string _logDir;

    public event Action<LogEntry>? EntryAdded;

    public AppLogger(string? logDir = null)
    {
        _logDir = logDir ?? Path.Combine(AppConfig.AppDataDir, "logs");
        Directory.CreateDirectory(_logDir);
        CleanupOldFiles();
    }

    public string LogDirectory => _logDir;

    public void Log(string category, bool success, string detail)
    {
        var entry = new LogEntry(DateTime.Now, category, success, detail);
        lock (_lock)
        {
            _memory.AddFirst(entry);
            while (_memory.Count > MaxMemoryEntries) _memory.RemoveLast();

            var file = Path.Combine(_logDir, $"{entry.Time:yyyy-MM-dd}.log");
            var line = $"{entry.Time:HH:mm:ss} [{category}] {(success ? "OK" : "FAIL")} {detail}{Environment.NewLine}";
            try { File.AppendAllText(file, line, Encoding.UTF8); } catch { /* 日志失败不影响主流程 */ }
        }
        EntryAdded?.Invoke(entry);
    }

    public IReadOnlyList<LogEntry> Snapshot(string? categoryFilter = null)
    {
        lock (_lock)
        {
            var q = _memory.AsEnumerable();
            if (!string.IsNullOrEmpty(categoryFilter))
                q = q.Where(e => e.Category == categoryFilter);
            return q.ToList();
        }
    }

    private void CleanupOldFiles()
    {
        try
        {
            var cutoff = DateTime.Today.AddDays(-RetentionDays);
            foreach (var f in Directory.GetFiles(_logDir, "*.log"))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (DateTime.TryParseExact(name, "yyyy-MM-dd", null,
                        System.Globalization.DateTimeStyles.None, out var d) && d < cutoff)
                {
                    try { File.Delete(f); } catch { }
                }
            }
        }
        catch { /* 清理失败不影响启动 */ }
    }
}

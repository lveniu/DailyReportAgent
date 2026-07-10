using DailyReportAgent.Core;

namespace DailyReportAgent.App;

/// <summary>
/// 定时器（D16）：每分钟检查一次，到达配置时间且当日未跑过 → 触发回调。
/// 用 lastRunDate 持久化防同日重复；跨午夜/休眠唤醒安全（错过窗口当天不补跑上一分钟精度内的）。
/// </summary>
public class DailyScheduler : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30_000 };
    private readonly Func<AppConfig> _getCfg;
    private readonly Action _saveCfg;
    private readonly Func<Task> _onTrigger;
    private bool _running;

    public DailyScheduler(Func<AppConfig> getCfg, Action saveCfg, Func<Task> onTrigger)
    {
        _getCfg = getCfg;
        _saveCfg = saveCfg;
        _onTrigger = onTrigger;
        _timer.Tick += async (_, _) => await CheckAsync();
        _timer.Start();
    }

    /// <summary>下次运行时间描述（UI 展示用）；未启用返回 null。</summary>
    public string? NextRunDescription()
    {
        var cfg = _getCfg().Schedule;
        if (!cfg.Enabled) return null;
        if (!TimeOnly.TryParse(cfg.Time, out var t)) return "时间格式无效";

        var now = DateTime.Now;
        var todayRun = now.Date + t.ToTimeSpan();
        var next = todayRun;
        if (now >= todayRun || cfg.LastRunDate == now.ToString("yyyy-MM-dd"))
            next = todayRun.AddDays(1);
        while (cfg.WorkdaysOnly && (next.DayOfWeek == DayOfWeek.Saturday || next.DayOfWeek == DayOfWeek.Sunday))
            next = next.AddDays(1);
        return next.ToString("MM-dd HH:mm");
    }

    private async Task CheckAsync()
    {
        if (_running) return;
        var cfg = _getCfg();
        var s = cfg.Schedule;
        if (!s.Enabled) return;
        if (!TimeOnly.TryParse(s.Time, out var t)) return;

        var now = DateTime.Now;
        if (s.WorkdaysOnly && (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday)) return;

        var today = now.ToString("yyyy-MM-dd");
        if (s.LastRunDate == today) return;                       // 当日已跑
        if (now.TimeOfDay < t.ToTimeSpan()) return;               // 未到时间

        _running = true;
        try
        {
            s.LastRunDate = today;   // 先标记再执行：失败也不无限重试（结果记日志）
            _saveCfg();
            await _onTrigger();
        }
        finally
        {
            _running = false;
        }
    }

    public void Dispose() => _timer.Dispose();
}

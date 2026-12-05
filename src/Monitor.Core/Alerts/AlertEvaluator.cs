using LMonitor.Core.Localization;
using LMonitor.Core.Metrics;

namespace LMonitor.Core.Alerts;

public enum AlertLevel
{
    Success,
    Warning,
    Critical,
}

public sealed record AlertEvent(
    AlertLevel Level,
    InstanceKey Key,
    string Title,
    string Message,
    double Percent,
    DateTimeOffset Time);

/// <summary>阈值告警：每指标可选 warn / critical，超阈值触发一次（带冷却，避免刷屏）。</summary>
public sealed class AlertEvaluator
{
    private readonly object _gate = new();
    private readonly Dictionary<(InstanceKey Key, AlertLevel Level), DateTimeOffset> _lastFired = new();
    private readonly TimeSpan _cooldown;

    public AlertEvaluator(TimeSpan? cooldown = null) => _cooldown = cooldown ?? TimeSpan.FromMinutes(5);

    public event Action<AlertEvent>? AlertRaised;

    /// <summary>供 GPU 可用性等非阈值提醒复用同一个通知通道。</summary>
    public void Raise(AlertEvent alert)
    {
        try
        {
            AlertRaised?.Invoke(alert);
        }
        catch
        {
            // 订阅者异常不影响采集
        }
    }

    public void Evaluate(MetricInstance instance, MetricSnapshot snapshot)
    {
        if (snapshot.Status != MetricStatus.Ok || snapshot.Percent is not { } percent) return;
        if (instance.Critical is { } critical && percent >= critical)
        {
            Fire(instance, snapshot, AlertLevel.Critical, percent);
        }
        else if (instance.Warn is { } warn && percent >= warn)
        {
            Fire(instance, snapshot, AlertLevel.Warning, percent);
        }
    }

    private void Fire(MetricInstance instance, MetricSnapshot snapshot, AlertLevel level, double percent)
    {
        var key = (instance.Key, level);
        var now = DateTimeOffset.Now;
        lock (_gate)
        {
            if (_lastFired.TryGetValue(key, out var last) && now - last < _cooldown) return;
            _lastFired[key] = now;
        }

        var title = LanguageManager.T(level == AlertLevel.Critical ? "严重告警" : "告警");
        var message = LanguageManager.F("{0} · {1} 达到 {2}%（阈值 {3}%）",
            instance.ServerLabel ?? instance.ServerId,
            instance.DisplayName,
            percent.ToString("0.0"),
            (level == AlertLevel.Critical ? instance.Critical : instance.Warn)?.ToString("0.#") ?? "");
        try
        {
            AlertRaised?.Invoke(new AlertEvent(level, instance.Key, title, message, percent, now));
        }
        catch
        {
            // 告警订阅者异常不影响采集
        }
    }
}

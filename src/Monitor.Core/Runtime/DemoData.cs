using LMonitor.Core.Config;
using LMonitor.Core.Metrics;

namespace LMonitor.Core.Runtime;

/// <summary>
/// 演示数据生成器：配置不可达 / 首次启动 / --demo 时驱动 UI 与 CLI，便于调试。
/// 每个实例用独立随机游走，数值稳定可见。
/// </summary>
public static class DemoData
{
    private static readonly Dictionary<InstanceKey, double> _walk = new();
    private static readonly Random _rng = new();

    public static MetricSnapshot Generate(MetricInstance instance, DateTimeOffset now)
    {
        lock (_walk)
        {
            var target = instance.Type switch
            {
                MetricType.Cpu => 35,
                MetricType.Mem => 62,
                MetricType.Disk => 58,
                MetricType.Gpu => 48,
                _ => 40,
            };
            if (!_walk.TryGetValue(instance.Key, out var value)) value = target + _rng.NextDouble() * 10 - 5;
            value += (_rng.NextDouble() - 0.5) * 8 + (target - value) * 0.08;
            value = Math.Clamp(value, 1, 99.5);
            _walk[instance.Key] = value;

            double? used = instance.Type switch
            {
                MetricType.Mem => 6.5 * 1024 * 1024 * 1024 * (value / 100.0),
                MetricType.Disk => 90L * 1024 * 1024 * 1024 * (value / 100.0),
                MetricType.Gpu => 24576.0 * 1024 * 1024 * (value / 100.0),
                _ => null,
            };
            double? total = instance.Type switch
            {
                MetricType.Mem => 16L * 1024 * 1024 * 1024,
                MetricType.Disk => 90L * 1024 * 1024 * 1024,
                MetricType.Gpu => 24576.0 * 1024 * 1024,
                _ => null,
            };
            var detail = instance.Type switch
            {
                MetricType.Mem => $"{value / 100 * 16:0.0} / 16.0 GiB",
                MetricType.Disk => $"{value / 100 * 90:0.0} / 90.0 GiB",
                MetricType.Gpu => $"{(int)(value / 100 * 24576)} / 24576 MiB · 演示",
                _ => "演示数据",
            };
            var snapshot = MetricSnapshot.Ok(instance.Key, value, CollectSource.Demo, used, total, detail, now);
            return snapshot with
            {
                MemoryPercent = instance.Type == MetricType.Gpu ? Math.Clamp(value * 0.8 + 10, 0, 100) : null,
                TemperatureC = instance.Type == MetricType.Gpu ? 35 + value * 0.4 : null,
                FreeBytes = instance.Type == MetricType.Disk && total.HasValue && used.HasValue ? total - used : null,
                Cores = instance.Type == MetricType.Cpu ? Environment.ProcessorCount : null,
            };
        }
    }
}

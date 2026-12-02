using LMonitor.Core.Metrics;

namespace LMonitor.Core.Floating;

/// <summary>
/// 悬浮球子项底部摘要。示例：
///  3090 | 空闲 3 / 8          （服务器条目的 GPU 子项）
///  GPU利用率 | 空闲 3 / 8    （指标条目的 GPU 子项）
///  磁盘剩余空间 | 共剩余 900.5 GiB
///  CPU | 48 逻辑核
///  内存 | 剩余 98.2 GiB
/// </summary>
public static class BallCaption
{
    private const double GiB = 1024d * 1024 * 1024;

    public static string Build(
        BallSubItem sub,
        IReadOnlyList<BallSubItem> siblings,
        Func<MetricInstance, MetricSnapshot?> latest,
        bool includePrefix = true)
    {
        var suffix = Suffix(sub, latest);
        return includePrefix ? $"{sub.CaptionPrefix} | {suffix}" : suffix;
    }

    /// <summary>拥挤条目第二行的分组身份：服务器 id 或指标名。</summary>
    public static string Identity(BallSubItem sub)
    {
        if (!string.IsNullOrEmpty(sub.Identity)) return sub.Identity;
        return sub.Instance.Type switch
        {
            MetricType.Cpu => "CPU",
            MetricType.Mem => "内存",
            _ => sub.Instance.Type.ToConfigName(),
        };
    }

    private static string Suffix(BallSubItem sub, Func<MetricInstance, MetricSnapshot?> latest)
    {
        var snap = latest(sub.Instance);
        return sub.Instance.Type switch
        {
            MetricType.Cpu => CpuSummary(snap),
            MetricType.Mem => MemSummary(snap),
            MetricType.Gpu => GpuSummary(sub.Instances, latest, sub.Measure),
            MetricType.Disk => sub.Measure == "free"
                ? DiskFreeSummary(sub.Instances, latest)
                : DiskUsageSummary(sub.Instances, latest),
            _ => StatusText(snap),
        };
    }

    private static string CpuSummary(MetricSnapshot? snap)
    {
        if (snap is not { Status: MetricStatus.Ok }) return StatusText(snap);
        return snap.Cores is > 0 ? $"{snap.Cores} 逻辑核" : "逻辑核未知";
    }

    private static string MemSummary(MetricSnapshot? snap)
    {
        if (snap is not { Status: MetricStatus.Ok }) return StatusText(snap);
        double? free = snap.FreeBytes;
        if (free == null && snap.Total.HasValue && snap.Used.HasValue) free = snap.Total.Value - snap.Used.Value;
        if (free.HasValue) return $"剩余 {free.Value / GiB:0.0} GiB";
        return snap.Percent.HasValue ? $"已用 {snap.Percent.Value:0.0}%" : "等待数据";
    }

    private static string GpuSummary(IReadOnlyList<MetricInstance> group, Func<MetricInstance, MetricSnapshot?> latest, string measure)
    {
        if (group.Count == 0) return "等待数据";
        if (measure is "memory" or "temperature")
        {
            var values = group
                .Select(instance => GpuValue(latest(instance), measure))
                .Where(v => v.HasValue)
                .Select(v => v!.Value)
                .ToList();
            if (values.Count == 0) return StatusText(latest(group[0]));
            var average = values.Average();
            return measure == "temperature" ? $"平均 {average:0}°C" : $"平均 {average:0}%";
        }

        var ok = 0;
        var idle = 0;
        foreach (var instance in group)
        {
            var snap = latest(instance);
            if (snap is not { Status: MetricStatus.Ok }) continue;
            ok++;
            if (GpuActivity.IsIdle(snap)) idle++;
        }
        if (ok == 0) return StatusText(latest(group[0]));
        return $"空闲 {idle} / {group.Count}";
    }

    private static double? GpuValue(MetricSnapshot? snap, string measure)
    {
        if (snap is not { Status: MetricStatus.Ok }) return null;
        return measure switch
        {
            "memory" => snap.MemoryPercent,
            "temperature" => snap.TemperatureC,
            _ => snap.Percent,
        };
    }

    private static string DiskFreeSummary(IReadOnlyList<MetricInstance> group, Func<MetricInstance, MetricSnapshot?> latest)
    {
        if (group.Count == 0) return "等待数据";
        double total = 0;
        var ok = 0;
        foreach (var instance in group)
        {
            var snap = latest(instance);
            if (snap is not { Status: MetricStatus.Ok }) continue;
            var free = snap.FreeBytes ?? (snap.Total.HasValue && snap.Used.HasValue ? snap.Total.Value - snap.Used.Value : null);
            if (!free.HasValue) continue;
            total += free.Value;
            ok++;
        }
        return ok > 0 ? $"共剩余 {total / GiB:0.0} GiB" : StatusText(latest(group[0]));
    }

    private static string DiskUsageSummary(IReadOnlyList<MetricInstance> group, Func<MetricInstance, MetricSnapshot?> latest)
    {
        if (group.Count == 0) return "等待数据";
        double sum = 0;
        var ok = 0;
        foreach (var instance in group)
        {
            var snap = latest(instance);
            if (snap is not { Status: MetricStatus.Ok, Percent: { } p }) continue;
            sum += p;
            ok++;
        }
        return ok > 0 ? $"平均占用 {sum / ok:0.0}%" : StatusText(latest(group[0]));
    }

    private static string StatusText(MetricSnapshot? snap) => snap?.Status switch
    {
        MetricStatus.Ok => "等待数据",
        MetricStatus.Error => "采集失败",
        MetricStatus.Blocked => "需 Agent",
        MetricStatus.Unsupported => "不支持",
        _ => "等待数据",
    };
}

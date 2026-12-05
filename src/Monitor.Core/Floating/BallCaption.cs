using LMonitor.Core.Localization;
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
            MetricType.Mem => LanguageManager.T("内存"),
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
        return snap.Cores is > 0
            ? LanguageManager.F("{0} 逻辑核", snap.Cores)
            : LanguageManager.T("逻辑核未知");
    }

    private static string MemSummary(MetricSnapshot? snap)
    {
        if (snap is not { Status: MetricStatus.Ok }) return StatusText(snap);
        double? free = snap.FreeBytes;
        if (free == null && snap.Total.HasValue && snap.Used.HasValue) free = snap.Total.Value - snap.Used.Value;
        if (free.HasValue) return LanguageManager.F("剩余 {0} GiB", (free.Value / GiB).ToString("0.0"));
        return snap.Percent.HasValue
            ? LanguageManager.F("已用 {0}%", snap.Percent.Value.ToString("0.0"))
            : LanguageManager.T("等待数据");
    }

    private static string GpuSummary(IReadOnlyList<MetricInstance> group, Func<MetricInstance, MetricSnapshot?> latest, string measure)
    {
        if (group.Count == 0) return LanguageManager.T("等待数据");
        if (measure is "memory" or "temperature")
        {
            var values = group
                .Select(instance => GpuValue(latest(instance), measure))
                .Where(v => v.HasValue)
                .Select(v => v!.Value)
                .ToList();
            if (values.Count == 0) return StatusText(latest(group[0]));
            var average = values.Average();
            return measure == "temperature"
                ? LanguageManager.F("平均 {0}°C", average.ToString("0"))
                : LanguageManager.F("平均 {0}%", average.ToString("0"));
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
        return LanguageManager.F("空闲 {0} / {1}", idle, group.Count);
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
        if (group.Count == 0) return LanguageManager.T("等待数据");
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
        return ok > 0
            ? LanguageManager.F("共剩余 {0} GiB", (total / GiB).ToString("0.0"))
            : StatusText(latest(group[0]));
    }

    private static string DiskUsageSummary(IReadOnlyList<MetricInstance> group, Func<MetricInstance, MetricSnapshot?> latest)
    {
        if (group.Count == 0) return LanguageManager.T("等待数据");
        double sum = 0;
        var ok = 0;
        foreach (var instance in group)
        {
            var snap = latest(instance);
            if (snap is not { Status: MetricStatus.Ok, Percent: { } p }) continue;
            sum += p;
            ok++;
        }
        return ok > 0
            ? LanguageManager.F("平均占用 {0}%", (sum / ok).ToString("0.0"))
            : StatusText(latest(group[0]));
    }

    private static string StatusText(MetricSnapshot? snap) => snap?.Status switch
    {
        MetricStatus.Ok => LanguageManager.T("等待数据"),
        MetricStatus.Error => ErrorType(snap.Error),
        MetricStatus.Blocked => LanguageManager.T("需 Agent"),
        MetricStatus.Unsupported => LanguageManager.T("不支持"),
        _ => LanguageManager.T("等待数据"),
    };

    private static string ErrorType(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return LanguageManager.T("采集失败");
        var colon = error.IndexOf(':');
        var type = colon > 0 ? error[..colon].Trim() : error.Trim();
        return LanguageManager.F("错误 {0}", LanguageManager.TranslateDynamic(type));
    }
}

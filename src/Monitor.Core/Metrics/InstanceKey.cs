using LMonitor.Core.Config;

namespace LMonitor.Core.Metrics;

/// <summary>
/// 实例唯一键 (serverId, metricType, selector)。
/// 三轴语义契约（不可破坏）：
///  - enabled      只决定“是否采集”；被禁用的指标既不采集也不显示。
///  - displayMode  只决定“主窗口如何渲染”；不影响是否采集。
///  - floating-ball items 只决定“悬浮球展示什么”；不影响主窗口与采集。
/// selector：磁盘为路径，GPU 为索引字符串，CPU/内存为空字符串。
/// 本地计算机的 serverId 固定为 "local"（服务器 id 不允许叫 local）。
/// </summary>
public readonly record struct InstanceKey(string ServerId, MetricType Type, string Selector)
{
    public static InstanceKey ForLocal(MetricType type, string selector = "") => new("local", type, selector);

    public string TypeName => Type.ToConfigName();

    /// <summary>规范化字符串形式：serverId|type|selector（selector 为空时省略）。</summary>
    public override string ToString() =>
        string.IsNullOrEmpty(Selector) ? $"{ServerId}|{TypeName}" : $"{ServerId}|{TypeName}|{Selector}";

    public static bool TryParse(string text, out InstanceKey key)
    {
        key = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        var parts = s.Split('|');
        if (parts.Length >= 2)
        {
            var server = parts[0];
            if (!TryParseType(parts[1], out var type)) return false;
            var selector = parts.Length > 2 ? string.Join('|', parts.Skip(2)) : "";
            key = new InstanceKey(server, type, selector);
            return server.Length > 0;
        }
        // 简写 type[:selector]
        var idx = s.IndexOf(':');
        var typeText = idx < 0 ? s : s[..idx];
        if (!TryParseType(typeText, out var t2)) return false;
        key = new InstanceKey("", t2, idx < 0 ? "" : s[(idx + 1)..]);
        return true;
    }

    public static bool TryParseType(string text, out MetricType type)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "cpu": type = MetricType.Cpu; return true;
            case "mem":
            case "memory": type = MetricType.Mem; return true;
            case "disk": type = MetricType.Disk; return true;
            case "gpu": type = MetricType.Gpu; return true;
            default: type = MetricType.Unknown; return false;
        }
    }
}

public enum MetricType
{
    Unknown = 0,
    Cpu,
    Mem,
    Disk,
    Gpu,
}

public enum DisplayMode
{
    Line,
    Ring,
    Bar,
    Hidden,
}

public static class DisplayModeExtensions
{
    public static string ToConfigName(this DisplayMode mode) => mode switch
    {
        DisplayMode.Line => "line",
        DisplayMode.Ring => "ring",
        DisplayMode.Bar => "bar",
        DisplayMode.Hidden => "hidden",
        _ => "line",
    };
}

public static class MetricTypeExtensions
{
    public static string ToConfigName(this MetricType type) => type switch
    {
        MetricType.Cpu => "cpu",
        MetricType.Mem => "mem",
        MetricType.Disk => "disk",
        MetricType.Gpu => "gpu",
        _ => "unknown",
    };
}

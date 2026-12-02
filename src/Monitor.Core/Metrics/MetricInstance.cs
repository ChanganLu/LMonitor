using LMonitor.Core.Config;
using LMonitor.Core.Metrics;

namespace LMonitor.Core.Metrics;

/// <summary>
/// 一个可独立调度、独立渲染的指标实例。
/// 与 MetricConfig 的差别：所有默认值已补全、selector 已展开、interval&lt;10s 规则已应用。
/// 运行时状态（最新快照、状态、错误）不放在这里，见 SnapshotStore / ServerRuntimeState。
/// </summary>
public sealed class MetricInstance
{
    public InstanceKey Key { get; init; }
    public string ServerId => Key.ServerId;
    public MetricType Type => Key.Type;
    public string Selector => Key.Selector;
    public bool IsLocal { get; init; }

    public string? ServerLabel { get; init; }
    public string? Host { get; init; }
    public bool ServerEnabled { get; init; } = true;

    public bool Enabled { get; init; } = true;
    public DisplayMode DisplayMode { get; init; }
    public double IntervalSeconds { get; init; }
    public int HistoryCapacity { get; init; }

    public string Vendor { get; init; } = "auto";
    public string? Command { get; init; }
    /// <summary>取值维度：GPU = utilization | memory | temperature；disk = usage | free。</summary>
    public string Measure { get; init; } = "usage";
    public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();
    public IReadOnlyList<int> GpuIndices { get; init; } = Array.Empty<int>();
    /// <summary>GPU 可用性跟踪组；只有 GPU 指标会带。</summary>
    public IReadOnlyList<GpuTrackGroup> TrackGroups { get; init; } = Array.Empty<GpuTrackGroup>();
    public double? Warn { get; init; }
    public double? Critical { get; init; }
    public string DisplayName { get; init; } = "";

    /// <summary>是否必须走 Agent：仅服务器指标 + interval &lt; 10s。</summary>
    public bool RequiresAgent => !IsLocal && IntervalSeconds < ConfigDefaults.MinAgentIntervalSeconds;

    public string TargetLabel => Type switch
    {
        MetricType.Disk => Selector,
        MetricType.Gpu => $"GPU {Selector}",
        MetricType.Mem => "内存",
        MetricType.Cpu => "CPU",
        _ => Type.ToConfigName(),
    };

    public override string ToString() => Key.ToString();

    /// <summary>用新的类型/selector 复制实例（CLI 请求未配置的指标时使用）。</summary>
    public MetricInstance ForRequest(MetricType type, string selector) => new()
    {
        Key = new InstanceKey(ServerId, type, selector),
        IsLocal = IsLocal,
        ServerLabel = ServerLabel,
        Host = Host,
        ServerEnabled = ServerEnabled,
        Enabled = true,
        DisplayMode = ConfigDefaults.DefaultDisplayMode(type),
        IntervalSeconds = ConfigDefaults.DefaultInterval(type),
        HistoryCapacity = ConfigDefaults.HistoryCapacity(ConfigDefaults.DefaultDisplayMode(type), HistoryCapacity),
        Vendor = type == MetricType.Gpu ? (Vendor == "auto" ? "nvidia" : Vendor) : "auto",
        Command = Command,
        Paths = type == MetricType.Disk ? new[] { selector } : Paths,
        GpuIndices = type == MetricType.Gpu ? GpuIndices : Array.Empty<int>(),
        TrackGroups = type == MetricType.Gpu ? TrackGroups : Array.Empty<GpuTrackGroup>(),
        Measure = type == MetricType.Gpu ? "utilization" : "usage",
        Warn = Warn,
        Critical = Critical,
        DisplayName = type switch
        {
            MetricType.Gpu => $"GPU {selector}",
            MetricType.Disk => selector,
            MetricType.Mem => "内存",
            _ => "CPU",
        },
    };

    public MetricInstance WithDisplayMode(DisplayMode mode) => new()
    {
        Key = Key,
        IsLocal = IsLocal,
        ServerLabel = ServerLabel,
        Host = Host,
        ServerEnabled = ServerEnabled,
        Enabled = Enabled,
        DisplayMode = mode,
        IntervalSeconds = IntervalSeconds,
        HistoryCapacity = ConfigDefaults.HistoryCapacity(mode, HistoryCapacity),
        Vendor = Vendor,
        Command = Command,
        Paths = Paths,
        GpuIndices = GpuIndices,
        TrackGroups = TrackGroups,
        Measure = Measure,
        Warn = Warn,
        Critical = Critical,
        DisplayName = DisplayName,
    };
}

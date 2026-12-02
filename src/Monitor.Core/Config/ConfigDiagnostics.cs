using LMonitor.Core.Metrics;

namespace LMonitor.Core.Config;

public static class ConfigDefaults
{
    public const double MinAgentIntervalSeconds = 10.0;
    public const int LineHistoryPoints = 300;
    public const int CompactHistoryPoints = 60;

    public static double DefaultInterval(MetricType type) => type switch
    {
        MetricType.Cpu => 2,
        MetricType.Mem => 5,
        MetricType.Gpu => 2,
        MetricType.Disk => 60,
        _ => 5,
    };

    // 默认 displayMode：cpu/gpu/mem = line，disk = ring（配置缺省时按此推断）。
    public static DisplayMode DefaultDisplayMode(MetricType type) =>
        type == MetricType.Disk ? DisplayMode.Ring : DisplayMode.Line;

    public static int HistoryCapacity(DisplayMode mode, int linePoints)
    {
        // 所有 displayMode 都维护环形历史缓冲；ring/hidden 可降到 60 点，但不得为 0。
        var line = Math.Max(1, linePoints);
        return mode == DisplayMode.Line ? line : Math.Clamp(CompactHistoryPoints, 1, line);
    }
}

public enum DiagnosticLevel
{
    Info,
    Warning,
    Error,
}

public enum DiagnosticCode
{
    Info,
    ParseFailed,
    UnknownMetricType,
    UnknownServer,
    DuplicateServerId,
    InvalidServerId,
    MissingHost,
    MissingUser,
    InvalidAuthMode,
    KeyNotFound,
    SingleValuePathWrapped,
    SingleValueGpuIndexWrapped,
    AgentForcedByInterval,
    AgentPathDefaulted,
    AgentTransportUnsupported,
    InvalidInterval,
    IntervalClamped,
    MissingDiskPaths,
    DuplicateGpuIndex,
    InvalidDisplayMode,
    InvalidTrackGroups,
    InvalidThreshold,
    InvalidVendor,
    UnsupportedCommand,
    ServerDisabled,
    LocalDisabled,
    EmptyMetrics,
    InvalidFloatingReference,
    DependencyMissing,
}

public sealed record ConfigDiagnostic(
    DiagnosticLevel Level,
    DiagnosticCode Code,
    string Message,
    string? ServerId = null,
    string? MetricRef = null)
{
    public override string ToString() =>
        $"[{Level}] {Code}: {Message}" + (ServerId is null ? "" : $" (server={ServerId})");
}

public sealed class ConfigLoadResult
{
    public MonitorConfig Config { get; init; } = new();
    public List<ConfigDiagnostic> Diagnostics { get; } = new();

    /// <summary>配置展开后的实例集合（只包含 enabled 的指标 / enabled 的服务器）。</summary>
    public List<MetricInstance> Instances { get; } = new();

    public string? LoadError { get; set; }
    public bool HasErrors => LoadError != null || Diagnostics.Any(d => d.Level == DiagnosticLevel.Error);
    public bool HasWarnings => Diagnostics.Any(d => d.Level == DiagnosticLevel.Warning);

    public void Add(DiagnosticLevel level, DiagnosticCode code, string message, string? serverId = null, string? metricRef = null)
        => Diagnostics.Add(new ConfigDiagnostic(level, code, message, serverId, metricRef));

    public override string ToString()
        => $"ConfigLoadResult(instances={Instances.Count}, diagnostics={Diagnostics.Count}, loadError={LoadError ?? "-"})";
}

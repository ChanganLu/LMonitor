namespace LMonitor.Core.Metrics;

public enum MetricStatus
{
    /// <summary>尚未收到任何数据。</summary>
    Waiting = 0,
    Ok,
    /// <summary>采集/解析失败（命令非零退出、连接失败、stderr）。</summary>
    Error,
    /// <summary>Parser 不认识该命令格式；不视为 Error。</summary>
    Unsupported,
    /// <summary>需要 Agent 但 Agent 不可用（未连接 / 部署失败）。本程序绝不回落高频 SSH。</summary>
    Blocked,
}

public enum CollectSource
{
    None = 0,
    Local,
    Ssh,
    Agent,
    Demo,
}

/// <summary>
/// 单个实例的一次采集结果。Percent 是主百分比值（0..100），用于圆环、折线、阈值。
/// Used/Total 为可选字节量（磁盘/内存/显存），Detail 为人类可读的补充信息。
/// GPU 额外携带显存占用率与温度；磁盘额外携带可用字节；CPU 额外携带逻辑核数。
/// </summary>
public sealed record MetricSnapshot
{
    public required InstanceKey Key { get; init; }
    public MetricStatus Status { get; init; } = MetricStatus.Waiting;
    public double? Percent { get; init; }
    public double? Used { get; init; }
    public double? Total { get; init; }
    /// <summary>GPU 显存占用率（0..100）。</summary>
    public double? MemoryPercent { get; init; }
    /// <summary>GPU 温度（摄氏度）。</summary>
    public double? TemperatureC { get; init; }
    /// <summary>磁盘可用字节（df available）。</summary>
    public double? FreeBytes { get; init; }
    /// <summary>CPU 逻辑核数（nproc）。</summary>
    public int? Cores { get; init; }
    public string? Detail { get; init; }
    public string? Error { get; init; }
    public CollectSource Source { get; init; } = CollectSource.None;
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;

    public static MetricSnapshot Waiting(InstanceKey key, string? note = null) => new()
    {
        Key = key,
        Status = MetricStatus.Waiting,
        Detail = note,
        Timestamp = DateTimeOffset.Now,
    };

    public static MetricSnapshot Ok(InstanceKey key, double percent, CollectSource source,
        double? used = null, double? total = null, string? detail = null, DateTimeOffset? ts = null) => new()
    {
        Key = key,
        Status = MetricStatus.Ok,
        Percent = Math.Round(percent, 2),
        Used = used,
        Total = total,
        Detail = detail,
        Source = source,
        Timestamp = ts ?? DateTimeOffset.Now,
    };

    public static MetricSnapshot Failed(InstanceKey key, string error, CollectSource source = CollectSource.None) => new()
    {
        Key = key,
        Status = MetricStatus.Error,
        Error = error,
        Source = source,
        Timestamp = DateTimeOffset.Now,
    };

    public static MetricSnapshot Unsupported(InstanceKey key, string message, CollectSource source = CollectSource.None) => new()
    {
        Key = key,
        Status = MetricStatus.Unsupported,
        Error = message,
        Source = source,
        Timestamp = DateTimeOffset.Now,
    };

    public static MetricSnapshot Blocked(InstanceKey key, string reason) => new()
    {
        Key = key,
        Status = MetricStatus.Blocked,
        Error = reason,
        Timestamp = DateTimeOffset.Now,
    };
}

public static class CollectSourceExtensions
{
    public static string ToDisplayTag(this CollectSource source) => source switch
    {
        CollectSource.Local => "LOCAL",
        CollectSource.Ssh => "SSH",
        CollectSource.Agent => "AGENT",
        CollectSource.Demo => "DEMO",
        _ => "-",
    };
}

public static class MetricStatusExtensions
{
    public static string ToDisplayText(this MetricStatus status) => status switch
    {
        MetricStatus.Waiting => "等待数据",
        MetricStatus.Ok => "正常",
        MetricStatus.Error => "错误",
        MetricStatus.Unsupported => "不支持的格式",
        MetricStatus.Blocked => "已阻塞",
        _ => status.ToString(),
    };
}

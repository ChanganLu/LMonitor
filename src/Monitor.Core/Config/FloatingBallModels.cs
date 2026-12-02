using System.Text.Json.Serialization;

namespace LMonitor.Core.Config;

/// <summary>
/// 悬浮球配置。三轴语义：floating-ball.json 的 items 只决定“悬浮球展示什么”，
/// 不影响主窗口与采集。displayMode=hidden 的指标可以被悬浮球引用。
/// </summary>
public sealed class FloatingBallConfig
{
    public bool Enabled { get; set; } = true;
    public BallPosition Position { get; set; } = new();
    public BallRotation Rotation { get; set; } = new();
    public List<BallItem> Items { get; set; } = new();

    public static FloatingBallConfig CreateDefault() => new()
    {
        Enabled = true,
        Position = new BallPosition { X = 1400, Y = 60 },
        Rotation = new BallRotation(),
        Items = new List<BallItem>(),
    };
}

public sealed class BallPosition
{
    public double X { get; set; } = 1400;
    public double Y { get; set; } = 60;
    public bool Locked { get; set; }
    public bool ClickThrough { get; set; }
    /// <summary>悬浮球宽度（像素）。矩形悬浮球宽高比约 4:1，高度自动取 width/4。</summary>
    public double Width { get; set; } = 360;
    /// <summary>旧版圆形悬浮球直径；仅用于迁移，新配置不再写入。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Size { get; set; }
}

public sealed class BallRotation
{
    public double IntervalSeconds { get; set; } = 5;
    /// <summary>sequential | random</summary>
    public string Mode { get; set; } = "sequential";
    public bool PauseOnHover { get; set; } = true;
}

/// <summary>
/// 轮播条目。两种形态：
///  - kind=metric：单选指标类型 + 多选服务器；GPU/磁盘可用 selectors 进一步限定 id/path。
///  - kind=server：单选服务器 + 多选指标类型；GPU/磁盘可用 selectors 限定 id/path。
/// 条目宽度固定，解析出的子项按数量平分宽度。
/// </summary>
public sealed class BallItem
{
    /// <summary>metric | server。</summary>
    public string Kind { get; set; } = "metric";
    /// <summary>kind=metric：单个指标类型 cpu/mem/disk/gpu。</summary>
    public string? Type { get; set; }
    /// <summary>kind=metric：服务器多选。</summary>
    public List<string> ServerIds { get; set; } = new();
    /// <summary>kind=server：单个服务器。</summary>
    public string? ServerId { get; set; }
    /// <summary>kind=server：指标类型多选；空列表 = 该服务器所有启用指标。</summary>
    public List<string> Types { get; set; } = new();
    /// <summary>GPU：utilization | memory | temperature。</summary>
    public string GpuMeasure { get; set; } = "utilization";
    /// <summary>磁盘：usage | free。</summary>
    public string DiskMeasure { get; set; } = "usage";
    /// <summary>GPU 索引过滤（多选）；空 = 全部。</summary>
    public List<string> GpuSelectors { get; set; } = new();
    /// <summary>磁盘路径过滤（多选）；空 = 全部。</summary>
    public List<string> DiskSelectors { get; set; } = new();
    /// <summary>旧版单实例 selector；仅用于迁移。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Selector { get; set; }

    [JsonIgnore]
    public bool IsServerKind => string.Equals(Kind, "server", StringComparison.OrdinalIgnoreCase);

    public override string ToString()
    {
        if (IsServerKind)
        {
            var types = Types.Count == 0 ? "all" : string.Join("+", Types);
            return $"server:{ServerId}|{types}";
        }
        var servers = ServerIds.Count == 0 ? "*" : string.Join("+", ServerIds);
        return $"metric:{Type}|{servers}";
    }
}

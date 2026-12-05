using System.Text.Json;
using System.Text.Json.Serialization;

namespace LMonitor.Core.Config;

// 配置层与运行层分离：
// config.json 中的每一条 MetricConfig 是“配置模板”，加载时展开为若干 MetricInstance。
// 实例唯一键为 (serverId, metricType, selector)。调度器、快照、悬浮球、CLI 一律用实例键引用。

public sealed class MonitorConfig
{
    public LocalConfig? Local { get; set; }
    public List<ServerConfig> Servers { get; set; } = new();
    public SshSettings? Ssh { get; set; }
    public AppSettings? App { get; set; }
}

public sealed class LocalConfig
{
    public bool Enabled { get; set; } = true;
    public List<MetricConfig> Metrics { get; set; } = new();
}

public sealed class ServerConfig
{
    public string Id { get; set; } = "";
    public string? Label { get; set; }
    public string Host { get; set; } = "";
    public string? User { get; set; }
    public int? Port { get; set; }
    /// <summary>服务器级开关；false 时级联禁用其下所有指标（不展开实例、不采集、不显示）。</summary>
    public bool Enabled { get; set; } = true;
    public AuthConfig? Auth { get; set; }
    public AgentConfig? Agent { get; set; }
    public List<MetricConfig> Metrics { get; set; } = new();
}

public sealed class AuthConfig
{
    /// <summary>key | prompt | dpapi。禁止明文密码。</summary>
    public string? Mode { get; set; }
    public string? KeyPath { get; set; }
    /// <summary>dpapi 模式下的加密凭据文件（可选，默认 state/credentials.dat）。</summary>
    public string? CredentialFile { get; set; }
}

public sealed class AgentConfig
{
    /// <summary>是否启用 Agent 通道。</summary>
    public bool Enabled { get; set; }
    /// <summary>远端部署目录，缺省 ~/.monitor-agent。</summary>
    public string? Path { get; set; }
    /// <summary>grpc（默认）。websocket 预留给未来实现。</summary>
    public string? Transport { get; set; }
    /// <summary>心跳超时（秒），Agent 超过该时间没有心跳会自行退出。</summary>
    public int HeartbeatTimeoutSeconds { get; set; } = 30;
    /// <summary>direct | tunnel | auto。auto 先直连，失败后走 SSH 反向隧道。</summary>
    public string? Connect { get; set; }
    /// <summary>Agent 采样间隔覆盖（秒），缺省按指标 interval 采集。</summary>
    public double? SampleIntervalSeconds { get; set; }
    /// <summary>仅覆盖该服务器的 Agent 二进制路径（可选；默认使用内嵌二进制）。</summary>
    public string? BinaryPath { get; set; }
}

public sealed class MetricConfig
{
    /// <summary>cpu | mem | disk | gpu。</summary>
    public string Type { get; set; } = "";
    /// <summary>是否采集。不影响 displayMode / 悬浮球的语义。</summary>
    public bool? Enabled { get; set; }
    /// <summary>line | ring | hidden。只影响主窗口渲染，不影响采集。</summary>
    public string? DisplayMode { get; set; }
    /// <summary>采集间隔（秒）。服务器指标 interval &lt; 10 时必须启用 Agent。</summary>
    public double? Interval { get; set; }
    /// <summary>磁盘采集目标（路径列表）。</summary>
    public List<string>? Paths { get; set; }
    /// <summary>旧配置兼容：单值路径，加载时包装为单元素列表并记 warning。</summary>
    public string? Path { get; set; }
    /// <summary>GPU 显示过滤器（仅影响主窗口与默认悬浮球轮播；采集永远查询全部 GPU）。</summary>
    public List<int>? GpuIndices { get; set; }
    /// <summary>旧配置兼容：单值 GPU 索引。</summary>
    public int? GpuIndex { get; set; }
    /// <summary>nvidia | amd | auto（缺省 nvidia）。</summary>
    public string? Vendor { get; set; }
    /// <summary>自定义采集命令；Parser 无法识别时实例状态为 Unsupported。</summary>
    public string? Command { get; set; }
    /// <summary>DisplayName 覆写（可选）。</summary>
    public string? Name { get; set; }
    /// <summary>取值维度：GPU = utilization | memory | temperature；disk = usage | free。</summary>
    public string? Measure { get; set; }
    /// <summary>GPU 跟踪组，例如 "[0, 1, 2, 3], [4, 5, 6, 7]"；全部空闲后提醒。</summary>
    public string? TrackGroups { get; set; }
    /// <summary>告警阈值（百分比，作用于主百分比值）。</summary>
    public double? Warn { get; set; }
    public double? Critical { get; set; }
}

public sealed class SshSettings
{
    public bool BatchPerHost { get; set; } = true;
    public bool UseControlMaster { get; set; }
    public int ConnectTimeoutSeconds { get; set; } = 10;
    public int CommandTimeoutSeconds { get; set; } = 20;
}

public sealed class AppSettings
{
    /// <summary>演示模式：用生成值驱动 UI / CLI，不需要真实连接。</summary>
    public bool DemoMode { get; set; }
    /// <summary>15 秒内没有任何真实数据时，自动用演示值填充（仅在 UI 中生效）。</summary>
    public bool AutoDemoFallback { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool ShowBallOnStart { get; set; } = true;
    /// <summary>line 缓冲区长度（默认 300）；ring/hidden 为 min(this, 60)。</summary>
    public int HistoryPoints { get; set; } = 300;
    /// <summary>Agent 二进制路径覆盖（默认使用部署包内嵌的 linux-x64 二进制）。</summary>
    public string? AgentBinaryPath { get; set; }
    public string? HubListenAddress { get; set; } = "0.0.0.0";
    public int HubListenPort { get; set; } = 17301;
    /// <summary>UI 主题：dark | light。</summary>
    public string Theme { get; set; } = "dark";
    /// <summary>UI 语言：zh | en。</summary>
    public string Language { get; set; } = "zh";
}

public static class ConfigJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

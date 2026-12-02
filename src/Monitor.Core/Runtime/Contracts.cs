using LMonitor.Core.Config;
using LMonitor.Core.Metrics;

namespace LMonitor.Core.Runtime;

/// <summary>本地采集器（LibreHardwareMonitor / PerformanceCounter + DriveInfo）。</summary>
public interface ILocalSampler
{
    bool RestrictedMode { get; }
    string ModeDescription { get; }
    Task<IReadOnlyList<MetricSnapshot>> CollectAsync(IReadOnlyList<MetricInstance> instances, CancellationToken ct);
}

public sealed class BatchOutcome
{
    public bool TransportOk { get; init; } = true;
    public string? Error { get; init; }
    public List<MetricSnapshot> Snapshots { get; init; } = new();
    public TimeSpan Duration { get; init; }
    public string? RawOutput { get; init; }
}

public sealed record ProbeOutcome(bool Ok, string Output, string? Error, TimeSpan Duration);

/// <summary>凭据来源：key 模式不需要；prompt 模式启动时询问一次并只保存在内存；dpapi 模式从加密文件读取。</summary>
public interface ICredentialProvider
{
    Task<string?> GetPasswordAsync(ServerConfig server, CancellationToken ct);
    Task<string?> GetKeyPassphraseAsync(ServerConfig server, CancellationToken ct);
}

public sealed class NullCredentialProvider : ICredentialProvider
{
    public Task<string?> GetPasswordAsync(ServerConfig server, CancellationToken ct) => Task.FromResult<string?>(null);
    public Task<string?> GetKeyPassphraseAsync(ServerConfig server, CancellationToken ct) => Task.FromResult<string?>(null);
}

/// <summary>远程批量采集（SSH）。一次批量只开一个 SSH 会话，覆盖该主机所有到期的低频实例。</summary>
public interface IRemoteBatchExecutor
{
    Task<BatchOutcome> ExecuteAsync(ServerConfig server, IReadOnlyList<MetricInstance> instances, CancellationToken ct);
    Task<ProbeOutcome> ProbeAsync(ServerConfig server, CancellationToken ct);
    Task ReleaseAsync(string serverId);
}

public enum AgentState
{
    /// <summary>agent.enabled=false（validator 会为 interval&lt;10s 的指标自动强制启用）。</summary>
    Disabled,
    Pending,
    Deploying,
    Active,
    DeployFailed,
    Stopped,
}

public sealed record AgentStatus(
    string ServerId,
    AgentState State,
    string? Detail,
    string? Endpoint,
    DateTimeOffset? LastHeartbeat,
    string? BinaryPath,
    string? RemotePath)
{
    public static AgentStatus Disabled(string serverId) => new(serverId, AgentState.Disabled, "agent.enabled=false", null, null, null, null);
}

/// <summary>Agent 网关：快照读取 + 部署/卸载（由 Monitor.Collectors.AgentManager 实现）。</summary>
public interface IAgentGateway
{
    AgentStatus GetStatus(string serverId);

    bool TryGetLatest(string serverId, InstanceKey key, out MetricSnapshot snapshot);

    IReadOnlyList<MetricSnapshot> GetLatestForServer(string serverId);

    Task<AgentStatus> DeployAsync(ServerConfig server, CancellationToken ct);

    Task<AgentStatus> UninstallAsync(ServerConfig server, CancellationToken ct);
}

/// <summary>SSH / Agent 的运行态（UI 可见：上次成功采集于 N 秒前、Agent 进程与路径）。</summary>
public sealed class HostRuntimeState
{
    public string ServerId { get; init; } = "";
    public DateTimeOffset? LastAttemptUtc { get; internal set; }
    public DateTimeOffset? LastSuccessUtc { get; internal set; }
    public DateTimeOffset? LastSshSuccessUtc { get; internal set; }
    public DateTimeOffset? LastAgentFrameUtc { get; internal set; }
    public string? LastError { get; internal set; }
    public int ConsecutiveFailures { get; internal set; }
    public DateTimeOffset NextAllowedUtc { get; internal set; } = DateTimeOffset.MinValue;
    public bool Busy { get; internal set; }

    public HostRuntimeState Clone() => new()
    {
        ServerId = ServerId,
        LastAttemptUtc = LastAttemptUtc,
        LastSuccessUtc = LastSuccessUtc,
        LastSshSuccessUtc = LastSshSuccessUtc,
        LastAgentFrameUtc = LastAgentFrameUtc,
        LastError = LastError,
        ConsecutiveFailures = ConsecutiveFailures,
        NextAllowedUtc = NextAllowedUtc,
        Busy = Busy,
    };

    public string AgeText(DateTimeOffset now)
    {
        if (LastSuccessUtc is null) return "尚未成功采集";
        var age = now - LastSuccessUtc.Value;
        return $"上次成功采集于 {Math.Max(0, (int)age.TotalSeconds)} 秒前";
    }
}

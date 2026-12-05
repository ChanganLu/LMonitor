using LMonitor.Core.Alerts;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;

namespace LMonitor.Collectors;

public sealed class AppRuntimeOptions
{
    public string? ConfigPath { get; init; }
    public int HistoryPoints { get; init; } = ConfigDefaults.LineHistoryPoints;
    public required ILogSink Log { get; init; }
    public ICredentialProvider Credentials { get; init; } = new NullCredentialProvider();
    public bool SeedDefaultConfig { get; init; }
    public bool EnableAgent { get; init; } = true;
    /// <summary>Load 时自动部署/更新所有 agent.enabled 服务器（CLI --agent-deploy 时可关闭）。</summary>
    public bool AutoDeployAgents { get; init; } = true;
    public string? AgentBinaryPath { get; init; }
    public bool StartScheduler { get; init; } = true;
}

/// <summary>
/// 采集编排的单一入口：CLI 与 GUI 共用同一套配置加载、校验、调度、SSH/本地/Agent 采集。
/// 同时负责热重载（FileSystemWatcher → ConfigValidator → Scheduler.ApplyInstances）。
/// </summary>
public sealed class AppRuntime : IAsyncDisposable
{
    private readonly AppRuntimeOptions _options;
    private readonly ILogSink _log;
    private readonly object _gate = new();
    private Scheduler? _scheduler;
    private LocalCollector? _local;
    private SshCollector? _ssh;
    private AgentManager? _agents;
    private bool _disposed;
    private bool _reloading;

    public AppRuntime(AppRuntimeOptions options)
    {
        _options = options;
        _log = options.Log;
        Store = new ConfigStore(options.ConfigPath, options.HistoryPoints);
        Alerts = new AlertEvaluator();
        GpuAvailability = new GpuAvailabilityTracker();
        Snapshots = new SnapshotStore(snapshot =>
        {
            try { SnapshotUpdated?.Invoke(snapshot); } catch { }
            try { GpuAvailability.Update(snapshot, Instances, Snapshots!, Alerts); } catch { }
        });
        Store.FilesChanged += OnFilesChanged;
    }

    public ConfigStore Store { get; }
    public SnapshotStore Snapshots { get; }
    public AlertEvaluator Alerts { get; }
    public GpuAvailabilityTracker GpuAvailability { get; }
    public ILogSink LogSink => _log;
    public ConfigLoadResult? Config { get; private set; }
    public Scheduler? Scheduler => _scheduler;
    public LocalCollector? Local => _local;
    public SshCollector? Ssh => _ssh;
    public AgentManager? Agents => _agents;
    public FloatingBallConfig? FloatingBall { get; private set; }
    public string? FloatingBallError { get; private set; }

    public event Action<MetricSnapshot>? SnapshotUpdated;
    public event Action<ConfigLoadResult>? ConfigReloaded;
    public event Action<HostRuntimeState>? HostStateChanged;
    public event Action<FloatingBallConfig>? FloatingBallChanged;
    public event Action<AlertEvent>? AlertRaised;
    public event Action<string>? StatusMessage;

    public IReadOnlyList<MetricInstance> Instances => _scheduler?.Instances ?? Config?.Instances ?? (IReadOnlyList<MetricInstance>)Array.Empty<MetricInstance>();

    public IReadOnlyList<ConfigDiagnostic> Diagnostics => Config?.Diagnostics ?? (IReadOnlyList<ConfigDiagnostic>)Array.Empty<ConfigDiagnostic>();

    public ConfigLoadResult Load(bool startScheduler = true)
    {
        if (_options.SeedDefaultConfig)
        {
            DefaultConfigFactory.SeedIfMissing(Store, out var createdConfig, out var createdBall);
            if (createdConfig) _log.Info("Config", $"已生成默认配置: {Store.ConfigPath}");
            if (createdBall) _log.Info("Config", $"已生成默认悬浮球配置: {Store.FloatingBallPath}");
        }

        var result = Store.Load();
        Config = result;
        if (result.LoadError != null)
        {
            _log.Error("Config", result.LoadError);
        }
        foreach (var d in result.Diagnostics)
        {
            if (d.Level == DiagnosticLevel.Error) _log.Error("Config", d.ToString());
            else if (d.Level == DiagnosticLevel.Warning) _log.Warn("Config", d.ToString());
            else _log.Debug("Config", d.ToString());
        }

        FloatingBall = Store.LoadFloatingBall(out var ballError);
        FloatingBallError = ballError;
        if (ballError != null) _log.Warn("Config", ballError);
        try { FloatingBallChanged?.Invoke(FloatingBall); } catch { }

        if (result.LoadError != null)
        {
            return result;
        }

        EnsureCollectors(result.Config);
        ApplyToScheduler(result, startScheduler);
        if (_agents != null && _options.AutoDeployAgents && result.Config.App?.DemoMode != true)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _agents.UpdateAsync(result.Config, result.Instances, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.Error("Agent", $"Agent 更新失败: {ex.Message}");
                }
            });
        }
        try { ConfigReloaded?.Invoke(result); } catch { }
        return result;
    }

    private void EnsureCollectors(MonitorConfig config)
    {
        var hasLocal = config.Local is { Enabled: true } && config.Local.Metrics.Any(m => m.Enabled != false);
        if (hasLocal && _local == null)
        {
            _local = new LocalCollector(_log);
        }
        _ssh ??= new SshCollector(config.Ssh ?? new SshSettings(), _options.Credentials, _log);

        if (_options.EnableAgent && _agents == null)
        {
            _agents = new AgentManager(_log, _options.Credentials, config.Ssh ?? new SshSettings(),
                _options.AgentBinaryPath ?? config.App?.AgentBinaryPath);
        }
        if (_agents != null)
        {
            _agents.AppBinaryPath = _options.AgentBinaryPath ?? config.App?.AgentBinaryPath;
        }
    }

    private void ApplyToScheduler(ConfigLoadResult result, bool startScheduler)
    {
        lock (_gate)
        {
            if (_scheduler == null)
            {
                _scheduler = new Scheduler(result.Instances, result.Config.Servers, Snapshots, _local, _ssh, _agents, _log, Alerts);
                _scheduler.HostStateChanged += state =>
                {
                    try { HostStateChanged?.Invoke(state); } catch { }
                };
                if (startScheduler) _scheduler.Start();
            }
            else
            {
                _scheduler.ApplyInstances(result.Instances, result.Config.Servers);
                if (startScheduler && _scheduler.Paused == false)
                {
                    // 已有的调度器继续运行
                }
            }
        }
        Alerts.AlertRaised -= OnAlert;
        Alerts.AlertRaised += OnAlert;
    }

    private void OnAlert(AlertEvent alert)
    {
        var level = alert.Level switch
        {
            AlertLevel.Critical => LogLevel.Error,
            AlertLevel.Success => LogLevel.Info,
            _ => LogLevel.Warn,
        };
        _log.Log(level, "Alert", alert.Message);
        try { AlertRaised?.Invoke(alert); } catch { }
    }

    private void OnFilesChanged(ConfigFileKind kind)
    {
        if (_disposed || _reloading) return;
        if ((kind & ConfigFileKind.Config) != 0)
        {
            _reloading = true;
            try
            {
                _log.Info("Config", "检测到 config.json 变更，热重载中…");
                Load();
                try { StatusMessage?.Invoke("配置已热重载"); } catch { }
            }
            catch (Exception ex)
            {
                _log.Error("Config", $"热重载失败: {ex.Message}");
            }
            finally
            {
                _reloading = false;
            }
        }
        if ((kind & ConfigFileKind.FloatingBall) != 0)
        {
            FloatingBall = Store.LoadFloatingBall(out var error);
            FloatingBallError = error;
            if (error != null) _log.Warn("Config", error);
            try { FloatingBallChanged?.Invoke(FloatingBall); } catch { }
        }
    }

    /// <summary>一次性采集（CLI --once / 配置编辑页测试）：本地 + 每台主机一次 SSH 批量。</summary>
    public async Task<IReadOnlyList<MetricSnapshot>> CollectOnceAsync(IReadOnlyList<MetricInstance> instances, CancellationToken ct)
    {
        var results = new List<MetricSnapshot>();
        var config = Config?.Config;
        if (config == null)
        {
            return instances.Select(i => MetricSnapshot.Failed(i.Key, "配置未加载", CollectSource.None)).ToList();
        }

        var localInstances = instances.Where(i => i.IsLocal).ToList();
        if (localInstances.Count > 0)
        {
            if (_local == null) _local = new LocalCollector(_log);
            try
            {
                var snaps = await _local.CollectAsync(localInstances, ct).ConfigureAwait(false);
                results.AddRange(snaps);
            }
            catch (Exception ex)
            {
                results.AddRange(localInstances.Select(i => MetricSnapshot.Failed(i.Key, ex.Message, CollectSource.Local)));
            }
        }

        foreach (var group in instances.Where(i => !i.IsLocal).GroupBy(i => i.ServerId, StringComparer.OrdinalIgnoreCase))
        {
            var server = config.Servers.FirstOrDefault(s => s.Id.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
            if (server == null)
            {
                results.AddRange(group.Select(i => MetricSnapshot.Failed(i.Key, $"服务器 '{group.Key}' 不存在", CollectSource.Ssh)));
                continue;
            }
            if (!server.Enabled)
            {
                results.AddRange(group.Select(i => MetricSnapshot.Failed(i.Key, $"服务器 '{group.Key}' 已禁用", CollectSource.Ssh)));
                continue;
            }
            var list = group.ToList();
            try
            {
                // 单次检测：即使 interval<10s 也允许一次 SSH（这不是高频轮询）。
                _ssh ??= new SshCollector(config.Ssh ?? new SshSettings(), _options.Credentials, _log);
                var outcome = await _ssh.ExecuteAsync(server, list, ct).ConfigureAwait(false);
                if (outcome.TransportOk)
                {
                    results.AddRange(outcome.Snapshots);
                }
                else
                {
                    results.AddRange(list.Select(i => MetricSnapshot.Failed(i.Key, outcome.Error ?? "SSH 采集失败", CollectSource.Ssh)));
                }
            }
            catch (Exception ex)
            {
                results.AddRange(list.Select(i => MetricSnapshot.Failed(i.Key, ex.Message, CollectSource.Ssh)));
            }
        }
        return results;
    }

    public async Task<ProbeOutcome> ProbeAsync(ServerConfig server, CancellationToken ct)
    {
        _ssh ??= new SshCollector(Config?.Config.Ssh ?? new SshSettings(), _options.Credentials, _log);
        return await _ssh.ProbeAsync(server, ct).ConfigureAwait(false);
    }

    public async Task<AgentStatus> DeployAgentAsync(string serverId, CancellationToken ct)
    {
        var config = Config?.Config ?? throw new InvalidOperationException("配置未加载");
        var server = config.Servers.FirstOrDefault(s => s.Id.Equals(serverId, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"服务器 '{serverId}' 不存在");
        EnsureCollectors(config);
        await _agents!.EnsureHubAsync(config, ct).ConfigureAwait(false);
        return await _agents.DeployAsync(server, ct).ConfigureAwait(false);
    }

    public async Task<AgentStatus> UninstallAgentAsync(string serverId, CancellationToken ct)
    {
        var config = Config?.Config ?? throw new InvalidOperationException("配置未加载");
        var server = config.Servers.FirstOrDefault(s => s.Id.Equals(serverId, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"服务器 '{serverId}' 不存在");
        EnsureCollectors(config);
        return await _agents!.UninstallAsync(server, ct).ConfigureAwait(false);
    }

    public void SaveConfig(MonitorConfig config) => Store.Save(config);

    public void SaveFloatingBall(FloatingBallConfig config)
    {
        Store.SaveFloatingBall(config);
        FloatingBall = config;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Store.FilesChanged -= OnFilesChanged;
        if (_scheduler != null) await _scheduler.DisposeAsync().ConfigureAwait(false);
        if (_local != null) _local.Dispose();
        if (_ssh != null) await _ssh.DisposeAsync().ConfigureAwait(false);
        if (_agents != null) await _agents.DisposeAsync().ConfigureAwait(false);
        Store.Dispose();
    }
}

using LMonitor.Core.Alerts;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;

namespace LMonitor.Core.Runtime;

/// <summary>
/// 每实例独立计时的调度器。
///
/// 关键契约（勿破坏）：
///  1. interval &lt; 10s 的服务器指标永远走 Agent，绝不发起高频 SSH；Agent 不可用时实例状态为 Blocked。
///  2. interval &gt;= 10s 的服务器指标走 SSH 批量，每台主机每轮只开一个会话（batchPerHost）。
///  3. 所有 displayMode 都维护环形历史（SnapshotStore），热重载切换 displayMode 不重建、不清空缓冲。
///  4. SSH 失败按 2s → 10s → 30s → 60s 指数退避，UI 显示“上次成功采集于 N 秒前”。
/// </summary>
public sealed class Scheduler : IAsyncDisposable
{
    private static readonly double[] BackoffSeconds = { 2, 10, 30, 60 };

    private readonly object _gate = new();
    private readonly SnapshotStore _store;
    private readonly ILocalSampler? _local;
    private readonly IRemoteBatchExecutor? _remote;
    private readonly IAgentGateway? _agents;
    private readonly AlertEvaluator? _alerts;
    private readonly ILogSink _log;
    private readonly int _fallbackHistoryCapacity;

    private readonly object _tasksGate = new();
    private readonly List<Task> _inflight = new();

    private Dictionary<InstanceKey, InstanceState> _states = new();
    private Dictionary<string, HostEntry> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile bool _paused;
    private bool _localBusy;
    private bool _disposed;

    public Scheduler(
        IReadOnlyList<MetricInstance> instances,
        IReadOnlyList<ServerConfig> servers,
        SnapshotStore store,
        ILocalSampler? local,
        IRemoteBatchExecutor? remote,
        IAgentGateway? agents,
        ILogSink log,
        AlertEvaluator? alerts = null,
        int fallbackHistoryCapacity = ConfigDefaults.LineHistoryPoints)
    {
        _store = store;
        _local = local;
        _remote = remote;
        _agents = agents;
        _log = log;
        _alerts = alerts;
        _fallbackHistoryCapacity = fallbackHistoryCapacity;
        ApplyInstancesInternal(instances, servers, logChange: false);
    }

    public event Action<HostRuntimeState>? HostStateChanged;

    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            _log.Info("Scheduler", value ? "监控已暂停" : "监控已恢复");
        }
    }

    public IReadOnlyList<MetricInstance> Instances
    {
        get { lock (_gate) return _states.Values.Select(s => s.Instance).ToList(); }
    }

    public IReadOnlyList<HostRuntimeState> GetHostStates()
    {
        lock (_gate) return _hosts.Values.Select(h => h.State.Clone()).ToList();
    }

    public HostRuntimeState? GetHostState(string serverId)
    {
        lock (_gate) return _hosts.TryGetValue(serverId, out var h) ? h.State.Clone() : null;
    }

    /// <summary>热重载：实例键增量对齐（新增启动、删除停止、修改重置计时）。</summary>
    public void ApplyInstances(IReadOnlyList<MetricInstance> instances, IReadOnlyList<ServerConfig> servers)
        => ApplyInstancesInternal(instances, servers, logChange: true);

    private void ApplyInstancesInternal(IReadOnlyList<MetricInstance> instances, IReadOnlyList<ServerConfig> servers, bool logChange)
    {
        var now = DateTimeOffset.UtcNow;
        int added = 0, removed = 0, modified = 0;
        lock (_gate)
        {
            var next = new Dictionary<InstanceKey, InstanceState>();
            foreach (var inst in instances)
            {
                if (inst.RequiresAgent && _agents == null)
                {
                    // 防御：即使调用方绕过了 ConfigValidator，这里也不会让 interval<10s 落到 SSH。
                    _log.Error("Scheduler", $"{inst.Key} interval={inst.IntervalSeconds}s < 10s 需要 Agent，但未配置 Agent 网关，实例将被 Blocked");
                }
                if (_states.TryGetValue(inst.Key, out var old))
                {
                    var intervalChanged = Math.Abs(old.Instance.IntervalSeconds - inst.IntervalSeconds) > 0.0001;
                    var changed = intervalChanged || old.Instance.DisplayMode != inst.DisplayMode || old.Instance.Enabled != inst.Enabled
                                  || !string.Equals(old.Instance.Command, inst.Command, StringComparison.Ordinal)
                                  || !old.Instance.Paths.SequenceEqual(inst.Paths);
                    if (changed) modified++;
                    next[inst.Key] = new InstanceState
                    {
                        Instance = inst,
                        NextDue = intervalChanged ? now.AddSeconds(inst.IntervalSeconds) : old.NextDue,
                    };
                    // displayMode 改变：只调整容量，不重建、不清空历史
                    _store.EnsureCapacity(inst.Key, inst.HistoryCapacity);
                }
                else
                {
                    added++;
                    next[inst.Key] = new InstanceState { Instance = inst, NextDue = now };
                }
            }

            foreach (var key in _states.Keys.Where(k => !next.ContainsKey(k)).ToList())
            {
                removed++;
                _store.Remove(key);
            }
            _states = next;

            var hostMap = new Dictionary<string, HostEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in servers.Where(s => s.Enabled))
            {
                hostMap[s.Id] = _hosts.TryGetValue(s.Id, out var oldHost)
                    ? new HostEntry { Config = s, State = oldHost.State }
                    : new HostEntry { Config = s, State = new HostRuntimeState { ServerId = s.Id } };
            }
            _hosts = hostMap;
        }

        if (logChange)
        {
            _log.Info("Scheduler",
                $"配置热重载：实例 {instances.Count} 个（新增 {added}、删除 {removed}、修改 {modified}），缓冲未清空");
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_loop != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loop = Task.Run(() => LoopAsync(token));
        }
        _log.Info("Scheduler", "调度器已启动");
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await TickAsync(DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Error("Scheduler", $"调度循环异常: {ex}");
            }

            try
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>执行一轮调度（测试可直接驱动）。</summary>
    public async Task TickAsync(DateTimeOffset now, CancellationToken external = default)
    {
        if (_paused || _disposed) return;
        var token = _cts?.Token ?? external;

        var localDue = new List<MetricInstance>();
        var agentDue = new List<MetricInstance>();
        var hostDue = new Dictionary<string, List<MetricInstance>>(StringComparer.OrdinalIgnoreCase);
        var dispatched = new List<(string ServerId, List<MetricInstance> Instances)>();

        lock (_gate)
        {
            foreach (var st in _states.Values)
            {
                if (now < st.NextDue) continue;
                var inst = st.Instance;
                if (!inst.Enabled) continue;
                if (inst.RequiresAgent)
                {
                    agentDue.Add(inst);
                    st.NextDue = now.AddSeconds(inst.IntervalSeconds);
                }
                else if (inst.IsLocal)
                {
                    localDue.Add(inst);
                }
                else
                {
                    if (!hostDue.TryGetValue(inst.ServerId, out var list))
                    {
                        list = new List<MetricInstance>();
                        hostDue[inst.ServerId] = list;
                    }
                    list.Add(inst);
                }
            }

            if (localDue.Count > 0 && !_localBusy)
            {
                _localBusy = true;
                foreach (var inst in localDue) _states[inst.Key].NextDue = now.AddSeconds(inst.IntervalSeconds);
            }
            else if (localDue.Count > 0)
            {
                localDue.Clear();
            }

            foreach (var pair in hostDue)
            {
                if (!_hosts.TryGetValue(pair.Key, out var host)) continue;
                if (host.State.Busy || now < host.State.NextAllowedUtc) continue; // 保持到期状态，下一 tick 再试
                host.State.Busy = true;
                foreach (var inst in pair.Value) _states[inst.Key].NextDue = now.AddSeconds(inst.IntervalSeconds);
                dispatched.Add((pair.Key, pair.Value));
            }
        }

        foreach (var inst in agentDue)
        {
            PublishAgentSnapshot(inst);
        }

        if (localDue.Count > 0)
        {
            Track(RunLocalAsync(localDue, token));
        }

        foreach (var (serverId, instances) in dispatched)
        {
            Track(RunHostBatchAsync(serverId, instances, token));
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private void Track(Task task)
    {
        lock (_tasksGate) _inflight.Add(task);
        _ = task.ContinueWith(t =>
        {
            lock (_tasksGate) _inflight.Remove(t);
            if (t.IsFaulted) _log.Error("Scheduler", $"采集任务异常: {t.Exception?.GetBaseException().Message}");
        }, TaskScheduler.Default);
    }

    /// <summary>等待当前所有在途采集任务结束（测试/退出时使用）。</summary>
    public async Task DrainAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            Task[] tasks;
            lock (_tasksGate) tasks = _inflight.ToArray();
            if (tasks.Length == 0) return;
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) return;
            try
            {
                await Task.WhenAll(tasks).WaitAsync(remaining).ConfigureAwait(false);
            }
            catch
            {
                return;
            }
        }
    }

    private async Task RunLocalAsync(List<MetricInstance> due, CancellationToken ct)
    {
        try
        {
            if (_local == null)
            {
                foreach (var inst in due) Publish(MetricSnapshot.Failed(inst.Key, "未配置本地采集器", CollectSource.Local), inst);
                return;
            }
            var snapshots = await _local.CollectAsync(due, ct).ConfigureAwait(false);
            var got = new HashSet<InstanceKey>();
            foreach (var snap in snapshots)
            {
                Publish(snap, FindInstance(snap.Key));
                got.Add(snap.Key);
            }
            foreach (var inst in due.Where(i => !got.Contains(i.Key)))
            {
                Publish(MetricSnapshot.Failed(inst.Key, "本地采集器未返回该指标", CollectSource.Local), inst);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.Error("Local", $"本地采集失败: {ex.Message}");
            foreach (var inst in due) Publish(MetricSnapshot.Failed(inst.Key, ex.Message, CollectSource.Local), inst);
        }
        finally
        {
            lock (_gate) _localBusy = false;
        }
    }

    private async Task RunHostBatchAsync(string serverId, List<MetricInstance> instances, CancellationToken ct)
    {
        ServerConfig server;
        HostRuntimeState state;
        lock (_gate)
        {
            if (!_hosts.TryGetValue(serverId, out var host))
            {
                return;
            }
            server = host.Config;
            state = host.State;
            state.LastAttemptUtc = DateTimeOffset.UtcNow;
        }

        try
        {
            if (_remote == null)
            {
                Fail(serverId, state, instances, "未配置 SSH 采集器", CollectSource.Ssh);
                return;
            }

            var outcome = await _remote.ExecuteAsync(server, instances, ct).ConfigureAwait(false);
            if (!outcome.TransportOk)
            {
                Fail(serverId, state, instances, outcome.Error ?? "SSH 采集失败", CollectSource.Ssh);
                return;
            }

            var now = DateTimeOffset.UtcNow;
            var got = new HashSet<InstanceKey>();
            foreach (var snap in outcome.Snapshots)
            {
                Publish(snap, FindInstance(snap.Key));
                got.Add(snap.Key);
            }

            foreach (var inst in instances.Where(i => !got.Contains(i.Key)))
            {
                if (_agents != null && _agents.TryGetLatest(serverId, inst.Key, out var agentSnap))
                {
                    Publish(WithDetail(agentSnap, "SSH 未返回该实例，显示 Agent 缓存"), inst);
                }
                else
                {
                    Publish(MetricSnapshot.Failed(inst.Key, "SSH 批量未返回该实例数据", CollectSource.Ssh), inst);
                }
            }

            lock (_gate)
            {
                state.ConsecutiveFailures = 0;
                state.LastSuccessUtc = now;
                state.LastSshSuccessUtc = now;
                state.LastError = null;
                state.NextAllowedUtc = DateTimeOffset.MinValue;
            }
            _log.Debug("Ssh", $"{serverId}: SSH 批量完成 {instances.Count} 项，耗时 {outcome.Duration.TotalMilliseconds:0}ms");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Fail(serverId, state, instances, ex.Message, CollectSource.Ssh);
        }
        finally
        {
            HostRuntimeState copy;
            lock (_gate)
            {
                state.Busy = false;
                copy = state.Clone();
            }
            try { HostStateChanged?.Invoke(copy); } catch { }
        }
    }

    private void Fail(string serverId, HostRuntimeState state, List<MetricInstance> instances, string error, CollectSource source)
    {
        var now = DateTimeOffset.UtcNow;
        double backoff;
        int failures;
        lock (_gate)
        {
            state.ConsecutiveFailures++;
            failures = state.ConsecutiveFailures;
            state.LastError = error;
            backoff = BackoffSeconds[Math.Min(failures - 1, BackoffSeconds.Length - 1)];
            state.NextAllowedUtc = now.AddSeconds(backoff);
            // 失败后按退避时间重试这些实例（而不是等到下一个完整 interval）
            foreach (var inst in instances)
            {
                if (_states.TryGetValue(inst.Key, out var st)) st.NextDue = now.AddSeconds(backoff);
            }
        }

        foreach (var inst in instances)
        {
            if (_agents != null && _agents.TryGetLatest(serverId, inst.Key, out var agentSnap))
            {
                Publish(WithDetail(agentSnap, $"SSH 失败（{backoff:0}s 后重试），显示 Agent 缓存: {Truncate(error, 120)}"), inst);
            }
            else
            {
                Publish(MetricSnapshot.Failed(inst.Key, Truncate(error, 500), source), inst);
            }
        }

        _log.Error("Ssh", $"{serverId}: {Truncate(error, 300)}（{backoff:0}s 后重试，连续失败 {failures} 次）");
    }

    private void PublishAgentSnapshot(MetricInstance inst)
    {
        var status = _agents?.GetStatus(inst.ServerId);
        var now = DateTimeOffset.UtcNow;

        if (_agents != null && status?.State == AgentState.Active &&
            _agents.TryGetLatest(inst.ServerId, inst.Key, out var snap))
        {
            var latest = _store.Latest(inst.Key);
            if (latest == null || snap.Timestamp > latest.Timestamp)
            {
                Publish(snap, inst);
                lock (_gate)
                {
                    if (_hosts.TryGetValue(inst.ServerId, out var host))
                    {
                        host.State.LastAgentFrameUtc = now;
                        host.State.LastSuccessUtc = now;
                    }
                }
                return;
            }

            var age = (DateTimeOffset.Now - snap.Timestamp).TotalSeconds;
            if (age > Math.Max(inst.IntervalSeconds * 3, 15))
            {
                PublishBlocked(inst, $"Agent 数据已 {age:0}s 未更新（心跳超时）");
            }
            return;
        }

        if (status?.State == AgentState.Active)
        {
            // Agent 已连接但还没有该实例的采样帧：显示等待，而不是误报 Blocked
            var latestWaiting = _store.Latest(inst.Key);
            if (latestWaiting is not { Status: MetricStatus.Ok })
            {
                Publish(MetricSnapshot.Waiting(inst.Key, "Agent 已连接，等待首个采样…"), inst);
            }
            return;
        }

        var reason = status switch
        {
            null => "Agent 不可用",
            { State: AgentState.DeployFailed } s => $"需 Agent 但部署失败: {s.Detail}",
            { State: AgentState.Disabled } => "interval < 10s 需要 Agent，但 Agent 未启用",
            { State: AgentState.Deploying } => "Agent 部署中…",
            { State: AgentState.Pending } => "Agent 等待部署…",
            { State: AgentState.Stopped } => "Agent 未连接（等待心跳）",
            _ => "Agent 未连接（等待心跳）",
        };
        PublishBlocked(inst, reason);
    }

    private void PublishBlocked(MetricInstance inst, string reason)
    {
        var latest = _store.Latest(inst.Key);
        if (latest is { Status: MetricStatus.Blocked } && latest.Error == reason) return;
        Publish(MetricSnapshot.Blocked(inst.Key, reason), inst);
        _log.Warn("Agent", $"{inst.Key}: {reason}");
    }

    private void Publish(MetricSnapshot snapshot, MetricInstance? instance)
    {
        try
        {
            _store.Add(snapshot, instance?.HistoryCapacity ?? _fallbackHistoryCapacity);
            if (_alerts != null && instance != null && snapshot.Status == MetricStatus.Ok)
            {
                _alerts.Evaluate(instance, snapshot);
            }
        }
        catch (Exception ex)
        {
            _log.Error("Store", $"写入快照失败 {snapshot.Key}: {ex.Message}");
        }
    }

    private MetricInstance? FindInstance(InstanceKey key)
    {
        lock (_gate) return _states.TryGetValue(key, out var st) ? st.Instance : null;
    }

    private static MetricSnapshot WithDetail(MetricSnapshot snap, string detail) => snap with
    {
        Detail = string.IsNullOrEmpty(detail) ? snap.Detail : (string.IsNullOrEmpty(snap.Detail) ? detail : $"{snap.Detail} · {detail}"),
        Timestamp = DateTimeOffset.Now,
    };

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private sealed class InstanceState
    {
        public required MetricInstance Instance { get; init; }
        public DateTimeOffset NextDue { get; set; }
    }

    private sealed class HostEntry
    {
        public required ServerConfig Config { get; init; }
        public required HostRuntimeState State { get; init; }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        CancellationTokenSource? cts;
        lock (_gate) cts = _cts;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }
        if (_loop != null)
        {
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
        }
        await DrainAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        cts?.Dispose();
    }
}

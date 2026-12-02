using LMonitor.Core.Alerts;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;
using Xunit;

namespace LMonitor.Tests;

public class SchedulerTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UtcNow.AddSeconds(1);

    private sealed class FakeRemote : IRemoteBatchExecutor
    {
        public readonly List<(string ServerId, List<MetricInstance> Instances)> Calls = new();
        public Func<ServerConfig, IReadOnlyList<MetricInstance>, BatchOutcome> Handler { get; set; } =
            (server, instances) =>
            {
                var outcome = new BatchOutcome();
                foreach (var inst in instances)
                {
                    outcome.Snapshots.Add(MetricSnapshot.Ok(inst.Key, 12.5, CollectSource.Ssh, detail: "fake-ssh"));
                }
                return outcome;
            };

        public Task<BatchOutcome> ExecuteAsync(ServerConfig server, IReadOnlyList<MetricInstance> instances, CancellationToken ct)
        {
            lock (Calls) Calls.Add((server.Id, instances.ToList()));
            return Task.FromResult(Handler(server, instances));
        }

        public Task<ProbeOutcome> ProbeAsync(ServerConfig server, CancellationToken ct) =>
            Task.FromResult(new ProbeOutcome(true, "ok", null, TimeSpan.Zero));

        public Task ReleaseAsync(string serverId) => Task.CompletedTask;
    }

    private sealed class FakeAgent : IAgentGateway
    {
        public AgentState State { get; set; } = AgentState.Disabled;
        public string? Detail { get; set; }
        public readonly Dictionary<InstanceKey, MetricSnapshot> Latest = new();

        public AgentStatus GetStatus(string serverId) =>
            new(serverId, State, Detail, "https://127.0.0.1:1", null, null, "~/.monitor-agent");

        public bool TryGetLatest(string serverId, InstanceKey key, out MetricSnapshot snapshot) =>
            Latest.TryGetValue(key, out snapshot!);

        public IReadOnlyList<MetricSnapshot> GetLatestForServer(string serverId) =>
            Latest.Values.Where(v => v.Key.ServerId == serverId).ToList();

        public Task<AgentStatus> DeployAsync(ServerConfig server, CancellationToken ct) => Task.FromResult(GetStatus(server.Id));
        public Task<AgentStatus> UninstallAsync(ServerConfig server, CancellationToken ct) => Task.FromResult(GetStatus(server.Id));
    }

    private static ServerConfig ServerCfg(string id = "s1") => new()
    {
        Id = id,
        Host = "10.0.0.5",
        User = "monitor",
        Enabled = true,
        Auth = new AuthConfig { Mode = "key", KeyPath = "x" },
        Agent = new AgentConfig { Enabled = true },
    };

    private static MetricInstance Inst(string serverId, MetricType type, double interval, string selector = "",
        bool local = false, DisplayMode mode = DisplayMode.Line)
    {
        return new MetricInstance
        {
            Key = new InstanceKey(serverId, type, selector),
            IsLocal = local,
            IntervalSeconds = interval,
            DisplayMode = mode,
            HistoryCapacity = ConfigDefaults.HistoryCapacity(mode, 300),
            ServerLabel = serverId,
            DisplayName = $"{type}{selector}",
        };
    }

    [Fact]
    public async Task HighFrequencyWithoutAgent_IsBlocked_AndNeverUsesSsh()
    {
        var key = new InstanceKey("s1", MetricType.Gpu, "0");
        var store = new SnapshotStore();
        var remote = new FakeRemote();
        var agent = new FakeAgent { State = AgentState.DeployFailed, Detail = "noexec" };
        var sched = new Scheduler(new[] { Inst("s1", MetricType.Gpu, 2, "0") }, new[] { ServerCfg() }, store, null, remote, agent, new LogHub());

        await sched.TickAsync(T0);
        await sched.DrainAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(remote.Calls);
        var snap = store.Latest(key);
        Assert.NotNull(snap);
        Assert.Equal(MetricStatus.Blocked, snap!.Status);
        Assert.Contains("部署失败", snap.Error);
    }

    [Fact]
    public async Task HighFrequencyWithActiveAgent_PublishesAgentData_AndNoSsh()
    {
        var key = new InstanceKey("s1", MetricType.Gpu, "0");
        var store = new SnapshotStore();
        var remote = new FakeRemote();
        var agent = new FakeAgent { State = AgentState.Active };
        agent.Latest[key] = MetricSnapshot.Ok(key, 42, CollectSource.Agent, detail: "agent-frame");
        var sched = new Scheduler(new[] { Inst("s1", MetricType.Gpu, 2, "0") }, new[] { ServerCfg() }, store, null, remote, agent, new LogHub());

        await sched.TickAsync(T0);
        await sched.DrainAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(remote.Calls);
        var snap = store.Latest(key);
        Assert.Equal(MetricStatus.Ok, snap!.Status);
        Assert.Equal(42, snap.Percent);
        Assert.Equal(CollectSource.Agent, snap.Source);
    }

    [Fact]
    public async Task LowFrequency_UsesSingleBatchedSshCallPerHost()
    {
        var store = new SnapshotStore();
        var remote = new FakeRemote();
        var agent = new FakeAgent();
        var instances = new[] { Inst("s1", MetricType.Cpu, 10), Inst("s1", MetricType.Disk, 60, "/data") };
        var sched = new Scheduler(instances, new[] { ServerCfg() }, store, null, remote, agent, new LogHub());

        await sched.TickAsync(T0);
        await sched.DrainAsync(TimeSpan.FromSeconds(5));

        Assert.Single(remote.Calls);
        Assert.Equal(2, remote.Calls[0].Instances.Count);
        Assert.Equal(MetricStatus.Ok, store.Latest(instances[0].Key)!.Status);
        Assert.Equal(MetricStatus.Ok, store.Latest(instances[1].Key)!.Status);
    }

    [Fact]
    public async Task SshFailure_BacksOff_AndDoesNotRetryImmediately()
    {
        var store = new SnapshotStore();
        var remote = new FakeRemote
        {
            Handler = (_, _) => new BatchOutcome { TransportOk = false, Error = "connection refused" },
        };
        var host = ServerCfg();
        var sched = new Scheduler(new[] { Inst("s1", MetricType.Cpu, 10) }, new[] { host }, store, null, remote, new FakeAgent(), new LogHub());

        await sched.TickAsync(T0);
        await sched.DrainAsync(TimeSpan.FromSeconds(5));
        Assert.Single(remote.Calls);
        var state = sched.GetHostState("s1")!;
        Assert.Equal(1, state.ConsecutiveFailures);
        Assert.Equal("connection refused", state.LastError);
        Assert.Equal(MetricStatus.Error, store.Latest(new InstanceKey("s1", MetricType.Cpu, ""))!.Status);

        // 退避期内不再发起新的 SSH
        await sched.TickAsync(T0.AddSeconds(1));
        await sched.DrainAsync(TimeSpan.FromSeconds(5));
        Assert.Single(remote.Calls);

        // 退避时间（2s）之后重试
        await sched.TickAsync(T0.AddSeconds(2.5));
        await sched.DrainAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, remote.Calls.Count);
    }

    [Fact]
    public async Task DisplayModeReload_KeepsHistory()
    {
        var key = new InstanceKey("s1", MetricType.Disk, "/");
        var store = new SnapshotStore();
        for (var i = 0; i < 40; i++) store.Add(MetricSnapshot.Ok(key, i, CollectSource.Ssh), 60);
        var before = store.Histories[key];
        Assert.Equal(40, before.PointCount);

        var sched = new Scheduler(new[] { Inst("s1", MetricType.Disk, 60, "/", mode: DisplayMode.Ring) },
            new[] { ServerCfg() }, store, null, new FakeRemote(), new FakeAgent(), new LogHub());
        sched.ApplyInstances(new[] { Inst("s1", MetricType.Disk, 60, "/", mode: DisplayMode.Line) }, new[] { ServerCfg() });

        Assert.Equal(40, store.Histories[key].PointCount);
        Assert.Equal(ConfigDefaults.LineHistoryPoints, store.Histories[key].Capacity);
    }

    [Fact]
    public async Task HotReload_AddedInstanceStarts_RemovedInstanceStops()
    {
        var store = new SnapshotStore();
        var remote = new FakeRemote();
        var sched = new Scheduler(new[] { Inst("s1", MetricType.Cpu, 10) }, new[] { ServerCfg() }, store, null, remote, new FakeAgent(), new LogHub());

        await sched.TickAsync(T0);
        await sched.DrainAsync(TimeSpan.FromSeconds(5));
        Assert.Single(remote.Calls);

        var cpu = Inst("s1", MetricType.Cpu, 10);
        var mem = Inst("s1", MetricType.Mem, 10);
        sched.ApplyInstances(new[] { mem }, new[] { ServerCfg() });
        await sched.TickAsync(T0.AddSeconds(11));
        await sched.DrainAsync(TimeSpan.FromSeconds(5));

        Assert.DoesNotContain(store.Histories.Keys, k => k == cpu.Key);
        Assert.Contains(remote.Calls, c => c.Instances.Any(i => i.Type == MetricType.Mem));
    }

    [Fact]
    public async Task LocalInstances_UseLocalSampler_NotSsh()
    {
        var store = new SnapshotStore();
        var remote = new FakeRemote();
        var local = new FakeLocal();
        var inst = Inst("local", MetricType.Cpu, 2, local: true);
        var sched = new Scheduler(new[] { inst }, Array.Empty<ServerConfig>(), store, local, remote, new FakeAgent(), new LogHub());

        await sched.TickAsync(T0);
        await sched.DrainAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(remote.Calls);
        Assert.Equal(1, local.Calls);
        Assert.Equal(MetricStatus.Ok, store.Latest(inst.Key)!.Status);
    }

    private sealed class FakeLocal : ILocalSampler
    {
        public int Calls;
        public bool RestrictedMode => false;
        public string ModeDescription => "fake";
        public Task<IReadOnlyList<MetricSnapshot>> CollectAsync(IReadOnlyList<MetricInstance> instances, CancellationToken ct)
        {
            Calls++;
            IReadOnlyList<MetricSnapshot> snaps = instances
                .Select(i => MetricSnapshot.Ok(i.Key, 50, CollectSource.Local))
                .ToList();
            return Task.FromResult(snaps);
        }
    }

    [Fact]
    public void Alerts_FireOnceWithinCooldown()
    {
        var alerts = new AlertEvaluator(TimeSpan.FromMinutes(5));
        var fired = new List<AlertEvent>();
        alerts.AlertRaised += fired.Add;
        var inst = new MetricInstance
        {
            Key = new InstanceKey("s1", MetricType.Cpu, ""),
            DisplayName = "CPU",
            Warn = 50,
            Critical = 90,
        };
        alerts.Evaluate(inst, MetricSnapshot.Ok(inst.Key, 60, CollectSource.Ssh));
        alerts.Evaluate(inst, MetricSnapshot.Ok(inst.Key, 61, CollectSource.Ssh));
        Assert.Single(fired);
        Assert.Equal(AlertLevel.Warning, fired[0].Level);
    }
}

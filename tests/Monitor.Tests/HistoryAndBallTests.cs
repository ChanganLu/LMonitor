using LMonitor.Core.Config;
using LMonitor.Core.Floating;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;
using Xunit;

namespace LMonitor.Tests;

public class HistoryAndBallTests
{
    [Fact]
    public void History_KeepsOnlyCapacity_AndNeverZero()
    {
        var store = new SnapshotStore();
        var key = new InstanceKey("s1", MetricType.Cpu, "");
        var h = store.GetOrCreate(key, 60);
        for (var i = 0; i < 100; i++)
        {
            store.Add(MetricSnapshot.Ok(key, i, CollectSource.Ssh));
        }
        Assert.Equal(60, h.PointCount);
        Assert.Equal(99, h.Latest!.Percent);

        var h2 = store.GetOrCreate(new InstanceKey("s1", MetricType.Mem, ""), 0);
        Assert.True(h2.Capacity >= 1);
    }

    [Fact]
    public void Resize_PreservesHistory_WhenSwitchingRingToLine()
    {
        var key = new InstanceKey("s1", MetricType.Disk, "/");
        var h = new MetricHistory(key, 60);
        for (var i = 0; i < 50; i++) h.Add(MetricSnapshot.Ok(key, i, CollectSource.Ssh));
        h.Resize(300);
        Assert.Equal(50, h.PointCount);
        Assert.Equal(300, h.Capacity);
        h.Resize(10);
        Assert.Equal(10, h.PointCount);
    }

    [Fact]
    public void HiddenInstances_StillAccumulateHistory()
    {
        var key = new InstanceKey("s1", MetricType.Gpu, "0");
        var h = new MetricHistory(key, ConfigDefaults.CompactHistoryPoints);
        for (var i = 0; i < 30; i++) h.Add(MetricSnapshot.Ok(key, i, CollectSource.Agent));
        Assert.Equal(30, h.PointCount);
        Assert.NotNull(h.Latest);
        // 切换到 line 后历史仍然存在，可以从完整曲线开始
        h.Resize(ConfigDefaults.LineHistoryPoints);
        Assert.Equal(30, h.PointCount);
    }

    [Fact]
    public void BallItem_HiddenMetric_IsValid()
    {
        var inst = new MetricInstance
        {
            Key = new InstanceKey("s1", MetricType.Gpu, "0"),
            DisplayMode = DisplayMode.Hidden,
            IntervalSeconds = 2,
            HistoryCapacity = 60,
            DisplayName = "GPU 0",
        };
        var server = new ServerConfig { Id = "s1", Host = "h", User = "u" };
        var config = new FloatingBallConfig
        {
            Items = new List<BallItem> { new() { Kind = "metric", ServerId = "s1", Type = "gpu", Selector = "0" } },
        };
        var resolved = BallItemResolver.Resolve(config, new[] { inst }, new[] { server });
        Assert.True(resolved[0].IsValid);
    }

    [Fact]
    public void BallItem_MissingInstance_IsInvalid()
    {
        var config = new FloatingBallConfig
        {
            Items = new List<BallItem> { new() { Kind = "metric", ServerId = "s1", Type = "gpu", Selector = "7" } },
        };
        var resolved = BallItemResolver.Resolve(config, Array.Empty<MetricInstance>(), new[] { new ServerConfig { Id = "s1" } });
        Assert.Equal(LMonitor.Core.Floating.BallItemState.Invalid, resolved[0].State);
        Assert.Contains("配置", resolved[0].Reason!); // 悬浮球占位“配置已失效”
    }

    [Fact]
    public void BallItem_ServerKind_CollectsVisibleInstances()
    {
        var instances = new[]
        {
            new MetricInstance { Key = new InstanceKey("s1", MetricType.Cpu, ""), DisplayName = "CPU", IntervalSeconds = 10 },
            new MetricInstance { Key = new InstanceKey("s1", MetricType.Mem, ""), DisplayName = "内存", DisplayMode = DisplayMode.Hidden, IntervalSeconds = 10 },
        };
        var config = new FloatingBallConfig { Items = new List<BallItem> { new() { Kind = "server", ServerId = "s1" } } };
        var resolved = BallItemResolver.Resolve(config, instances, new[] { new ServerConfig { Id = "s1" } });
        Assert.True(resolved[0].IsValid);
        Assert.Equal(2, resolved[0].ServerInstances.Count);
    }

    [Fact]
    public void BallItem_MetricKind_MultiServer_ProducesPerServerSubItems()
    {
        var instances = new[]
        {
            new MetricInstance { Key = new InstanceKey("s1", MetricType.Cpu, ""), DisplayName = "CPU", IntervalSeconds = 10 },
            new MetricInstance { Key = new InstanceKey("s2", MetricType.Cpu, ""), DisplayName = "CPU", IntervalSeconds = 10 },
        };
        var config = new FloatingBallConfig
        {
            Items = new List<BallItem> { new() { Kind = "metric", Type = "cpu", ServerIds = new List<string> { "s1", "s2" } } },
        };
        var resolved = BallItemResolver.Resolve(config, instances, new[] { new ServerConfig { Id = "s1" }, new ServerConfig { Id = "s2" } });
        Assert.True(resolved[0].IsValid);
        Assert.Equal(2, resolved[0].SubItems.Count);
        Assert.Equal("s1", resolved[0].SubItems[0].Instance.ServerId);
        Assert.Equal("s2", resolved[0].SubItems[1].Instance.ServerId);
    }

    [Fact]
    public void BallItem_MultipleGpusOfOneServer_AreMergedIntoOneLineChart()
    {
        var instances = Enumerable.Range(0, 8)
            .Select(i => new MetricInstance
            {
                Key = new InstanceKey("s1", MetricType.Gpu, i.ToString()),
                DisplayMode = DisplayMode.Ring,
                IntervalSeconds = 10,
            })
            .ToList();
        var resolved = BallItemResolver.Resolve(
            new FloatingBallConfig
            {
                Items = new List<BallItem> { new() { Kind = "metric", Type = "gpu", ServerIds = new List<string> { "s1" } } },
            },
            instances,
            new[] { new ServerConfig { Id = "s1" } });

        var sub = Assert.Single(resolved[0].SubItems);
        Assert.Equal(8, sub.Count);
        Assert.Equal(BallChartStyle.Line, sub.Style);
        Assert.Equal(8, resolved[0].ServerInstances.Count);
    }

    [Fact]
    public void BallItem_CrowdedEntry_ForcesGpuLineAndDiskBar()
    {
        var instances = new List<MetricInstance>();
        var servers = new List<ServerConfig>();
        for (var s = 0; s < 5; s++)
        {
            var serverId = "s" + s;
            servers.Add(new ServerConfig { Id = serverId });
            instances.Add(new MetricInstance
            {
                Key = new InstanceKey(serverId, MetricType.Gpu, "0"),
                DisplayMode = DisplayMode.Ring,
                IntervalSeconds = 10,
            });
            instances.Add(new MetricInstance
            {
                Key = new InstanceKey(serverId, MetricType.Disk, "/d"),
                DisplayMode = DisplayMode.Ring,
                IntervalSeconds = 60,
            });
        }
        var serverIds = servers.Select(s => s.Id).ToList();
        var gpu = BallItemResolver.Resolve(
            new FloatingBallConfig { Items = new List<BallItem> { new() { Kind = "metric", Type = "gpu", ServerIds = serverIds } } },
            instances, servers);
        var disk = BallItemResolver.Resolve(
            new FloatingBallConfig { Items = new List<BallItem> { new() { Kind = "metric", Type = "disk", ServerIds = serverIds } } },
            instances, servers);

        Assert.Equal(5, gpu[0].SubItems.Count);
        Assert.Equal(5, disk[0].SubItems.Count);
        Assert.All(gpu[0].SubItems, s => Assert.Equal(BallChartStyle.Line, s.Style));
        Assert.All(disk[0].SubItems, s => Assert.Equal(BallChartStyle.Bar, s.Style));
    }

    [Fact]
    public void BallCaption_UsesIdleRatioAndFreeSpace()
    {
        var gpu0 = new MetricInstance { Key = new InstanceKey("s1", MetricType.Gpu, "0"), IntervalSeconds = 10 };
        var gpu1 = new MetricInstance { Key = new InstanceKey("s1", MetricType.Gpu, "1"), IntervalSeconds = 10 };
        var gpuSub = new BallSubItem
        {
            Instances = new[] { gpu0, gpu1 },
            Style = BallChartStyle.Line,
            Measure = "utilization",
            CaptionPrefix = "GPU利用率",
            ServerLabel = "s1",
            Identity = "s1",
        };
        var subs = new List<BallSubItem> { gpuSub };
        var snaps = new Dictionary<InstanceKey, MetricSnapshot>
        {
            [gpu0.Key] = MetricSnapshot.Ok(gpu0.Key, 3, CollectSource.Agent),
            [gpu1.Key] = MetricSnapshot.Ok(gpu1.Key, 42, CollectSource.Agent),
        };
        Assert.Equal("GPU利用率 | 空闲 1 / 2", BallCaption.Build(gpuSub, subs, i => snaps[i.Key]));

        var disk = new MetricInstance { Key = new InstanceKey("s1", MetricType.Disk, "/"), IntervalSeconds = 60 };
        var diskSub = new BallSubItem
        {
            Instances = new[] { disk },
            Style = BallChartStyle.Bar,
            Measure = "free",
            CaptionPrefix = "磁盘剩余空间",
            ServerLabel = "s1",
            Identity = "s1",
        };
        var diskSnap = MetricSnapshot.Ok(disk.Key, 50, CollectSource.Agent,
            used: 60L * 1024 * 1024 * 1024, total: 100L * 1024 * 1024 * 1024) with
        {
            FreeBytes = 40L * 1024 * 1024 * 1024,
        };
        Assert.Equal("磁盘剩余空间 | 共剩余 40.0 GiB",
            BallCaption.Build(diskSub, new[] { diskSub }, _ => diskSnap));
    }

    [Fact]
    public void LegacyBallItem_IsMigratedToNewSchema()
    {
        var inst = new MetricInstance
        {
            Key = new InstanceKey("s1", MetricType.Gpu, "2"),
            DisplayMode = DisplayMode.Line,
            IntervalSeconds = 10,
        };
        var item = new BallItem { Kind = "metric", ServerId = "s1", Type = "gpu", Selector = "2" };
        var resolved = BallItemResolver.Resolve(
            new FloatingBallConfig { Items = new List<BallItem> { item } },
            new[] { inst },
            new[] { new ServerConfig { Id = "s1" } });
        Assert.True(resolved[0].IsValid);
        Assert.Equal("2", Assert.Single(resolved[0].SubItems).Instance.Selector);
        Assert.Contains("s1", item.ServerIds);
        Assert.Equal(new[] { "2" }, item.GpuSelectors);
    }

    [Fact]
    public void BallItem_CaptionPrefix_AvoidsRepeatingHeaderKind()
    {
        var instances = new[]
        {
            new MetricInstance { Key = new InstanceKey("s1", MetricType.Cpu, ""), IntervalSeconds = 10 },
            new MetricInstance { Key = new InstanceKey("s1", MetricType.Mem, ""), IntervalSeconds = 10 },
            new MetricInstance { Key = new InstanceKey("s1", MetricType.Gpu, "0"), IntervalSeconds = 10 },
            new MetricInstance { Key = new InstanceKey("s1", MetricType.Disk, "/"), IntervalSeconds = 60 },
        };
        var servers = new[] { new ServerConfig { Id = "s1", Label = "3090 (10.0.0.1)" } };

        var metric = BallItemResolver.Resolve(
            new FloatingBallConfig { Items = new List<BallItem> { new() { Kind = "metric", Type = "gpu", ServerIds = new List<string> { "s1" } } } },
            instances, servers);
        Assert.Equal("3090", Assert.Single(metric[0].SubItems).CaptionPrefix);

        var server = BallItemResolver.Resolve(
            new FloatingBallConfig { Items = new List<BallItem> { new() { Kind = "server", ServerId = "s1", Types = new List<string> { "cpu", "mem", "gpu", "disk" } } } },
            instances, servers);
        Assert.Collection(server[0].SubItems,
            s => Assert.Equal("CPU", s.CaptionPrefix),
            s => Assert.Equal("内存", s.CaptionPrefix),
            s => Assert.Equal("GPU利用率", s.CaptionPrefix),
            s => Assert.Equal("磁盘占用", s.CaptionPrefix));
    }

    [Fact]
    public void DefaultFloatingBall_NewSchemaParses()
    {
        var ball = DefaultConfigFactory.CreateFloatingBall();
        Assert.Equal(4, ball.Items.Count);
        Assert.True(ball.Position.Width > 0);
        Assert.All(ball.Items, item => Assert.True(item.Kind is "metric" or "server"));
        Assert.Contains(ball.Items, item => item.Kind == "server" && item.Types.Count > 0);
    }

    [Fact]
    public void BallItem_SerializesWithoutComputedOrLegacyFields()
    {
        var item = new BallItem
        {
            Kind = "server",
            ServerId = "s1",
            Types = new List<string> { "cpu", "gpu" },
            GpuMeasure = "memory",
        };
        var json = System.Text.Json.JsonSerializer.Serialize(item, ConfigJson.Options);
        Assert.DoesNotContain("isServerKind", json);
        Assert.DoesNotContain("selector", json);
        Assert.Contains("gpuMeasure", json);
        var roundtrip = System.Text.Json.JsonSerializer.Deserialize<BallItem>(json, ConfigJson.Options)!;
        Assert.Equal("s1", roundtrip.ServerId);
        Assert.Equal("memory", roundtrip.GpuMeasure);
    }
}

using LMonitor.Core.Alerts;
using LMonitor.Core.Config;
using LMonitor.Core.Metrics;
using Xunit;

namespace LMonitor.Tests;

public class GpuAvailabilityTests
{
    private static MetricSnapshot Gpu(string server, string selector, double util, long usedBytes, DateTimeOffset now) =>
        MetricSnapshot.Ok(new InstanceKey(server, MetricType.Gpu, selector), util, CollectSource.Local,
            used: usedBytes, total: 24L * 1024 * 1024 * 1024, ts: now) with
        {
            MemoryPercent = usedBytes / (24d * 1024 * 1024 * 1024) * 100,
        };

    [Fact]
    public void Idle_RequiresLowUtilizationAndLowMemory()
    {
        var now = DateTimeOffset.Now;
        Assert.True(GpuActivity.IsIdle(Gpu("s1", "0", 0, 4 * 1024 * 1024, now)));      // gdm 4 MiB
        Assert.False(GpuActivity.IsIdle(Gpu("s1", "0", 0, 64 * 1024 * 1024, now)));    // 显存仍被占用
        Assert.False(GpuActivity.IsIdle(Gpu("s1", "0", 42, 4 * 1024 * 1024, now)));    // 卡在工作
        Assert.False(GpuActivity.IsIdle(MetricSnapshot.Failed(new InstanceKey("s1", MetricType.Gpu, "0"), "x")));
    }

    [Fact]
    public void TrackGroupParser_AcceptsCommonFormats()
    {
        var groups = GpuTrackGroupParser.Parse("[0, 1, 2, 3], [4, 5, 6, 7]", out var error);
        Assert.Null(error);
        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { 0, 1, 2, 3 }, groups[0].Indices);
        Assert.Equal(new[] { 4, 5, 6, 7 }, groups[1].Indices);

        var ranges = GpuTrackGroupParser.Parse("0-3; 4-7", out error);
        Assert.Null(error);
        Assert.Equal(2, ranges.Count);

        var jsonStyle = GpuTrackGroupParser.Parse("[[0,1],[2,3]]", out error);
        Assert.Null(error);
        Assert.Equal(2, jsonStyle.Count);

        Assert.Empty(GpuTrackGroupParser.Parse("[0, a]", out error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Tracker_AlertsAtFiveThenFifteenMinutes_AndResetsWhenOneGpuBusy()
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var now = start;
        var groups = new[] { new GpuTrackGroup(new[] { 0, 1 }) };
        var instances = new[]
        {
            new MetricInstance
            {
                Key = new InstanceKey("s1", MetricType.Gpu, "0"),
                ServerLabel = "server-1",
                TrackGroups = groups,
                IntervalSeconds = 10,
            },
            new MetricInstance
            {
                Key = new InstanceKey("s1", MetricType.Gpu, "1"),
                ServerLabel = "server-1",
                TrackGroups = groups,
                IntervalSeconds = 10,
            },
        };
        var store = new SnapshotStore();
        var alerts = new AlertEvaluator();
        var fired = new List<AlertEvent>();
        alerts.AlertRaised += e => fired.Add(e);
        var tracker = new GpuAvailabilityTracker(() => now);

        void Publish(double util, long usedBytes)
        {
            foreach (var instance in instances)
            {
                store.Add(Gpu(instance.ServerId, instance.Selector, util, usedBytes, now), 60);
            }
            tracker.Update(store.Latest(instances[0].Key)!, instances, store, alerts);
        }

        Publish(0, 4L * 1024 * 1024);
        Assert.Empty(fired);

        now = start.AddMinutes(5);
        Publish(0, 4L * 1024 * 1024);
        Assert.Single(fired);
        Assert.Equal("GPU 可用", fired[0].Title);
        Assert.Contains("5 分钟", fired[0].Message);

        now = start.AddMinutes(9);
        Publish(0, 4L * 1024 * 1024);
        Assert.Single(fired);

        now = start.AddMinutes(15);
        Publish(0, 4L * 1024 * 1024);
        Assert.Equal(2, fired.Count);

        // 一张卡开始工作 → 连续空闲计时重置。
        now = start.AddMinutes(16);
        Publish(55, 0);
        now = start.AddMinutes(20);
        Publish(0, 4L * 1024 * 1024);
        Assert.Equal(2, fired.Count);
        now = start.AddMinutes(25);
        Publish(0, 4L * 1024 * 1024);
        Assert.Equal(3, fired.Count);
    }

    [Fact]
    public void Tracker_SkipsDemoSnapshots()
    {
        var now = DateTimeOffset.Now;
        var group = new GpuTrackGroup(new[] { 0 });
        var instance = new MetricInstance
        {
            Key = new InstanceKey("s1", MetricType.Gpu, "0"),
            TrackGroups = new[] { group },
            IntervalSeconds = 10,
        };
        var store = new SnapshotStore();
        var alerts = new AlertEvaluator();
        var fired = 0;
        alerts.AlertRaised += _ => fired++;
        var tracker = new GpuAvailabilityTracker(() => now);

        var demo = Gpu("s1", "0", 0, 4L * 1024 * 1024, now) with { Source = CollectSource.Demo };
        store.Add(demo, 60);
        tracker.Update(demo, new[] { instance }, store, alerts);
        now = now.AddMinutes(5);
        store.Add(demo with { Timestamp = now, Source = CollectSource.Demo }, 60);
        tracker.Update(demo, new[] { instance }, store, alerts);
        Assert.Equal(0, fired);
    }
}

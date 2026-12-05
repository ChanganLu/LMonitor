using LMonitor.Core.Localization;
using LMonitor.Core.Metrics;

namespace LMonitor.Core.Alerts;

/// <summary>
/// GPU 跟踪组可用性提醒：
///  - 组内所有 GPU 同时满足“利用率低 + 显存基本为空”即视为空闲；
///  - 首次连续空闲 5 分钟后提醒，之后在 15 分钟、1 小时、2 小时、6 小时提醒，
///    之后每 6 小时提醒一次；
///  - 任意一张卡恢复工作、数据过期或缺失都会重新计时；
///  - Demo 数据不触发提醒。
/// </summary>
public sealed class GpuAvailabilityTracker
{
    private static readonly TimeSpan MaxSnapshotAge = TimeSpan.FromMinutes(2);
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _maxSnapshotAge;
    private readonly object _gate = new();
    private readonly Dictionary<string, GroupState> _states = new();

    public GpuAvailabilityTracker(Func<DateTimeOffset>? clock = null, TimeSpan? maxSnapshotAge = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
        _maxSnapshotAge = maxSnapshotAge ?? MaxSnapshotAge;
    }

    public void Update(
        MetricSnapshot updated,
        IReadOnlyList<MetricInstance> instances,
        SnapshotStore store,
        AlertEvaluator alerts)
    {
        if (updated.Key.Type != MetricType.Gpu || updated.Status != MetricStatus.Ok) return;
        if (updated.Source == CollectSource.Demo) return;
        var source = instances.FirstOrDefault(i => i.Key == updated.Key);
        if (source == null || source.TrackGroups.Count == 0) return;

        var now = _clock();
        var alertsToRaise = new List<AlertEvent>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var group in source.TrackGroups)
            {
                var key = $"{updated.Key.ServerId}|{string.Join(",", group.Indices)}";
                if (!visited.Add(key)) continue;

                var gpuInstances = instances
                    .Where(i => i.Type == MetricType.Gpu &&
                                i.ServerId.Equals(updated.Key.ServerId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var template = gpuInstances.FirstOrDefault();
                if (template == null)
                {
                    _states.Remove(key);
                    continue;
                }

                // gpuIndices 为空时运行时只有种子实例，其余 GPU 由历史键发现；
                // 用模板为跟踪组里尚未出现在实例列表中的 GPU 生成键。
                var members = new List<MetricInstance>();
                var missing = false;
                foreach (var index in group.Indices.Distinct())
                {
                    var selector = index.ToString();
                    var member = gpuInstances.FirstOrDefault(i => i.Selector == selector)
                                 ?? template.ForRequest(MetricType.Gpu, selector);
                    if (!store.TryGet(member.Key, out _))
                    {
                        missing = true;
                        break;
                    }
                    members.Add(member);
                }
                if (missing)
                {
                    _states.Remove(key);
                    continue;
                }

                var snapshots = members.Select(m => store.Latest(m.Key)).ToArray();
                if (snapshots.Any(s => s is not { Status: MetricStatus.Ok }) ||
                    snapshots.Any(s => s is { Source: CollectSource.Demo }) ||
                    snapshots.Any(s => s is null || now - s.Timestamp > _maxSnapshotAge) ||
                    !snapshots.All(GpuActivity.IsIdle))
                {
                    _states.Remove(key);
                    continue;
                }

                if (!_states.TryGetValue(key, out var state))
                {
                    _states[key] = new GroupState(now, 0);
                    continue;
                }

                var elapsed = now - state.IdleSince;
                if (elapsed < Threshold(state.NextThresholdIndex)) continue;

                var label = members[0].ServerLabel ?? members[0].ServerId;
                var message = LanguageManager.F("{0} · GPU 组 {1} 已连续空闲 {2}，现在可用",
                    label, group.Label, FormatDuration(elapsed));
                alertsToRaise.Add(new AlertEvent(
                    AlertLevel.Success,
                    members[0].Key,
                    LanguageManager.T("GPU 可用"),
                    message,
                    0,
                    now));
                while (elapsed >= Threshold(state.NextThresholdIndex)) state.NextThresholdIndex++;
            }
        }

        foreach (var alert in alertsToRaise)
        {
            alerts.Raise(alert);
        }
    }

    private static TimeSpan Threshold(int index) => index switch
    {
        0 => TimeSpan.FromMinutes(5),
        1 => TimeSpan.FromMinutes(15),
        2 => TimeSpan.FromMinutes(60),
        3 => TimeSpan.FromMinutes(120),
        _ => TimeSpan.FromMinutes(360L * (index - 3)),
    };

    private static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed.TotalMinutes < 60)
            return LanguageManager.F("{0} 分钟", elapsed.TotalMinutes.ToString("0"));
        return LanguageManager.F("{0} 小时", elapsed.TotalHours.ToString("0.#"));
    }

    private sealed class GroupState
    {
        public GroupState(DateTimeOffset idleSince, int nextThresholdIndex)
        {
            IdleSince = idleSince;
            NextThresholdIndex = nextThresholdIndex;
        }

        public DateTimeOffset IdleSince { get; }
        public int NextThresholdIndex { get; set; }
    }
}

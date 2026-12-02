namespace LMonitor.Core.Metrics;

/// <summary>
/// 定长环形历史缓冲。
/// 所有 displayMode（line / ring / hidden）都维护历史：
///   - ring 只是渲染时取最新一点；
///   - hidden 只是不渲染；
///   - 缓冲在 displayMode 切换时不重建、不清空（容量可增可减，保留已有数据）。
/// </summary>
public sealed class MetricHistory
{
    private readonly object _gate = new();
    private readonly LinkedList<MetricSnapshot> _points = new();
    private MetricSnapshot? _latest;
    private int _capacity;
    private long _version;

    public InstanceKey Key { get; }

    public MetricHistory(InstanceKey key, int capacity)
    {
        Key = key;
        _capacity = Math.Max(1, capacity);
    }

    public int Capacity
    {
        get { lock (_gate) return _capacity; }
    }

    public long Version
    {
        get { lock (_gate) return _version; }
    }

    public MetricSnapshot? Latest
    {
        get { lock (_gate) return _latest; }
    }

    /// <summary>只包含 Ok 且带百分比的历史点，按时间顺序。</summary>
    public IReadOnlyList<MetricSnapshot> Points
    {
        get { lock (_gate) return _points.ToArray(); }
    }

    public int PointCount
    {
        get { lock (_gate) return _points.Count; }
    }

    public void Add(MetricSnapshot snapshot)
    {
        lock (_gate)
        {
            _latest = snapshot;
            if (snapshot.Status == MetricStatus.Ok && snapshot.Percent.HasValue)
            {
                if (_points.Count > 0 && snapshot.Timestamp < _points.Last!.Value.Timestamp)
                {
                    // 乱序数据不进入曲线，但仍更新最新状态
                    _version++;
                    return;
                }
                _points.AddLast(snapshot);
                while (_points.Count > _capacity) _points.RemoveFirst();
            }
            _version++;
        }
    }

    /// <summary>调整容量：保留已有数据，不清空。显示模式从 ring 改成 line 时历史仍然完整。</summary>
    public void Resize(int capacity)
    {
        lock (_gate)
        {
            _capacity = Math.Max(1, capacity);
            while (_points.Count > _capacity) _points.RemoveFirst();
            _version++;
        }
    }

    public IReadOnlyList<MetricSnapshot> Snapshot()
    {
        lock (_gate) return _points.ToArray();
    }
}

/// <summary>线程安全的快照仓库：实例键 → 历史缓冲。</summary>
public sealed class SnapshotStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<InstanceKey, MetricHistory> _histories = new();
    private readonly Action<MetricSnapshot>? _onUpdated;

    public SnapshotStore(Action<MetricSnapshot>? onUpdated = null) => _onUpdated = onUpdated;

    public IReadOnlyDictionary<InstanceKey, MetricHistory> Histories => _histories;

    public MetricHistory GetOrCreate(InstanceKey key, int capacity)
    {
        var h = _histories.GetOrAdd(key, k => new MetricHistory(k, capacity));
        if (h.Capacity < capacity) h.Resize(capacity);
        return h;
    }

    public bool TryGet(InstanceKey key, out MetricHistory history) => _histories.TryGetValue(key, out history!);

    public MetricSnapshot? Latest(InstanceKey key) =>
        _histories.TryGetValue(key, out var h) ? h.Latest : null;

    public void Add(MetricSnapshot snapshot, int capacityIfNew = 60)
    {
        var h = _histories.GetOrAdd(snapshot.Key, k => new MetricHistory(k, capacityIfNew));
        h.Add(snapshot);
        _onUpdated?.Invoke(snapshot);
    }

    public void EnsureCapacity(InstanceKey key, int capacity)
    {
        if (_histories.TryGetValue(key, out var h)) h.Resize(capacity);
    }

    public void Remove(InstanceKey key) => _histories.TryRemove(key, out _);

    public void Clear()
    {
        foreach (var h in _histories.Values) h.Resize(h.Capacity); // 不提供清空语义：历史必须连续
    }
}

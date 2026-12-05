using LMonitor.Core.Config;
using LMonitor.Core.Localization;
using LMonitor.Core.Metrics;

namespace LMonitor.Core.Floating;

public enum BallItemState
{
    Valid,
    Invalid,
    Disabled,
}

public enum BallChartStyle
{
    Ring,
    Line,
    Bar,
}

/// <summary>
/// 悬浮球条目内的一个子项。子项是一个“分组”：同一服务器的多张 GPU 合并为一张多线折线图，
/// 同一服务器的多个磁盘合并为一张多柱柱状图；CPU/内存各一个实例。
/// </summary>
public sealed class BallSubItem
{
    public required IReadOnlyList<MetricInstance> Instances { get; init; }
    public required BallChartStyle Style { get; init; }
    /// <summary>utilization | memory | temperature | usage | free。</summary>
    public required string Measure { get; init; }
    /// <summary>子项底部摘要的左侧文字：指标名或服务器名。</summary>
    public required string CaptionPrefix { get; init; }
    public string ServerLabel { get; init; } = "";
    /// <summary>拥挤条目第二行显示的分组身份（如服务器 id）。</summary>
    public string Identity { get; init; } = "";
    public MetricInstance Instance => Instances[0];
    public InstanceKey Key => Instance.Key;
    public int Count => Instances.Count;
    public bool IsGpu => Instance.Type == MetricType.Gpu;
    public bool IsDisk => Instance.Type == MetricType.Disk;
}

/// <summary>悬浮球条目解析结果。引用失效时显示灰色占位“配置已失效”，数据未到达时显示“等待数据”。</summary>
public sealed class ResolvedBallItem
{
    public required BallItem Item { get; init; }
    public BallItemState State { get; init; }
    public string? Reason { get; init; }
    public IReadOnlyList<BallSubItem> SubItems { get; init; } = Array.Empty<BallSubItem>();
    public string Title { get; init; } = "";
    /// <summary>兼容属性：条目内所有子项实例。</summary>
    public IReadOnlyList<MetricInstance> ServerInstances => SubItems.SelectMany(s => s.Instances).ToList();
    public bool IsValid => State == BallItemState.Valid;
}

public static class BallItemResolver
{
    private static readonly MetricType[] TypeOrder = { MetricType.Cpu, MetricType.Mem, MetricType.Gpu, MetricType.Disk };

    /// <summary>
    /// 解析悬浮球 items。规则：
    ///  - kind=metric：类型单选 + 服务器多选；GPU/磁盘可用 gpuSelectors/diskSelectors 进一步筛选。
    ///  - kind=server：服务器单选 + 类型多选；未选类型时使用该服务器全部启用指标。
    ///  - 子项按服务器/类型分组；同一服务器的多 GPU 合并为一张折线图，多磁盘合并为柱状图。
    ///  - 分组数 &gt; 4 时强制 GPU 折线、磁盘柱状（拥挤时仍可辨认）。
    ///  - displayMode=hidden 不阻止悬浮球引用：在悬浮球里按圆环展示。
    /// </summary>
    public static IReadOnlyList<ResolvedBallItem> Resolve(
        FloatingBallConfig config,
        IReadOnlyList<MetricInstance> instances,
        IReadOnlyList<ServerConfig> servers,
        IReadOnlyCollection<InstanceKey>? discoveredGpuKeys = null)
    {
        var all = ExpandInstances(instances, discoveredGpuKeys);
        var items = config.Items.Count > 0 ? config.Items : BuildDefaultItems(all, servers);
        var list = new List<ResolvedBallItem>(items.Count);
        foreach (var item in items)
        {
            NormalizeLegacy(item);
            list.Add(ResolveItem(item, all, servers));
        }
        return list;
    }

    private static List<MetricInstance> ExpandInstances(
        IReadOnlyList<MetricInstance> instances,
        IReadOnlyCollection<InstanceKey>? discoveredGpuKeys)
    {
        var list = instances
            .Where(i => i.Enabled && i.ServerEnabled)
            .GroupBy(i => i.Key)
            .Select(g => g.First())
            .ToList();
        if (discoveredGpuKeys == null) return list;

        var seen = list.Select(i => i.Key).ToHashSet();
        foreach (var key in discoveredGpuKeys)
        {
            if (key.Type != MetricType.Gpu || seen.Contains(key)) continue;
            var template = list.FirstOrDefault(i =>
                i.Type == MetricType.Gpu && i.ServerId.Equals(key.ServerId, StringComparison.OrdinalIgnoreCase));
            if (template == null) continue;
            var created = template.ForRequest(MetricType.Gpu, key.Selector).WithDisplayMode(template.DisplayMode);
            list.Add(created);
            seen.Add(key);
        }
        return list;
    }

    private static void NormalizeLegacy(BallItem item)
    {
        item.Kind = string.IsNullOrWhiteSpace(item.Kind) ? "metric" : item.Kind.Trim().ToLowerInvariant();
        item.ServerId = string.IsNullOrWhiteSpace(item.ServerId) ? null : item.ServerId.Trim();
        item.Type = string.IsNullOrWhiteSpace(item.Type) ? null : item.Type.Trim().ToLowerInvariant();
        item.ServerIds = item.ServerIds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        item.Types = item.Types.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim().ToLowerInvariant()).Distinct().ToList();
        item.GpuSelectors = item.GpuSelectors.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct().ToList();
        item.DiskSelectors = item.DiskSelectors.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct().ToList();

        if (item.IsServerKind)
        {
            if (item.ServerId == null && item.ServerIds.Count > 0) item.ServerId = item.ServerIds[0];
            item.ServerIds.Clear();
            item.Type = null;
            return;
        }

        // 旧版：{kind:metric, serverId, type, selector}
        if (item.ServerIds.Count == 0 && item.ServerId != null) item.ServerIds.Add(item.ServerId);
        item.ServerId = null;
        if (!string.IsNullOrWhiteSpace(item.Selector))
        {
            if (item.Type == "gpu" && item.GpuSelectors.Count == 0) item.GpuSelectors.Add(item.Selector.Trim());
            if (item.Type == "disk" && item.DiskSelectors.Count == 0) item.DiskSelectors.Add(item.Selector.Trim());
        }
        item.Selector = null;
        if (item.Types.Count == 0 && item.Type != null) item.Types.Add(item.Type);
    }

    private static ResolvedBallItem ResolveItem(BallItem item, List<MetricInstance> all, IReadOnlyList<ServerConfig> servers)
    {
        if (item.IsServerKind) return ResolveServerItem(item, all, servers);

        if (!InstanceKey.TryParseType(item.Type ?? "", out var type))
        {
            return new ResolvedBallItem
            {
                Item = item,
                State = BallItemState.Invalid,
                Reason = LanguageManager.F("指标类型 '{0}' 无法识别", item.Type),
                Title = LanguageManager.T("指标 · ?"),
            };
        }

        var serverIds = item.ServerIds.Count > 0
            ? item.ServerIds
            : all.Select(i => i.ServerId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var subs = new List<BallSubItem>();
        foreach (var serverId in serverIds)
        {
            var candidates = SelectInstances(all, serverId, type, item).ToList();
            if (candidates.Count == 0) continue;
            var label = ServerLabel(serverId, servers);
            var shortLabel = ShortServerLabel(serverId, servers);
            // 条目顶部已经显示指标类型，子项底部改为显示服务器，避免重复。
            subs.Add(MakeGroup(candidates, item, type, label, shortLabel, shortLabel));
        }

        if (subs.Count == 0)
        {
            return new ResolvedBallItem
            {
                Item = item,
                State = BallItemState.Invalid,
                Reason = LanguageManager.T("配置已失效：选中的服务器下没有启用的该类型指标（或 GPU/磁盘过滤条件不匹配）"),
                Title = LanguageManager.F("指标 · {0}", MetricLabel(type, item)),
            };
        }

        ApplyForcedStyles(subs);
        return new ResolvedBallItem
        {
            Item = item,
            State = BallItemState.Valid,
            SubItems = subs,
            Title = LanguageManager.F("指标 · {0}", MetricLabel(type, item)),
        };
    }

    private static ResolvedBallItem ResolveServerItem(BallItem item, List<MetricInstance> all, IReadOnlyList<ServerConfig> servers)
    {
        var serverId = item.ServerId ?? item.ServerIds.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(serverId))
        {
            return new ResolvedBallItem { Item = item, State = BallItemState.Invalid, Reason = LanguageManager.T("未配置 serverId"), Title = LanguageManager.T("服务器 · ?") };
        }

        var server = servers.FirstOrDefault(s => s.Id.Equals(serverId, StringComparison.OrdinalIgnoreCase));
        var label = server?.Label ?? (serverId.Equals("local", StringComparison.OrdinalIgnoreCase) ? LanguageManager.T("本机") : serverId);
        if (server != null && !server.Enabled)
        {
            return new ResolvedBallItem { Item = item, State = BallItemState.Disabled, Reason = LanguageManager.T("服务器已禁用"), Title = LanguageManager.F("服务器 · {0}", label) };
        }
        if (server == null && !serverId.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            return new ResolvedBallItem { Item = item, State = BallItemState.Invalid, Reason = LanguageManager.F("服务器 '{0}' 不存在", serverId), Title = LanguageManager.F("服务器 · {0}", serverId) };
        }

        var availableTypes = all
            .Where(i => i.ServerId.Equals(serverId, StringComparison.OrdinalIgnoreCase))
            .Select(i => i.Type)
            .Distinct()
            .ToHashSet();
        var types = item.Types.Count > 0
            ? item.Types.Select(t => InstanceKey.TryParseType(t, out var parsed) ? parsed : (MetricType?)null)
                .Where(t => t.HasValue).Select(t => t!.Value).Distinct().ToList()
            : TypeOrder.Where(availableTypes.Contains).ToList();

        var subs = new List<BallSubItem>();
        foreach (var type in TypeOrder.Where(types.Contains))
        {
            var candidates = SelectInstances(all, serverId, type, item).ToList();
            if (candidates.Count == 0) continue;
            // 条目顶部已经显示服务器，子项底部改为显示指标，避免重复。
            var prefix = MetricLabel(type, item);
            subs.Add(MakeGroup(candidates, item, type, label, prefix, prefix));
        }

        if (subs.Count == 0)
        {
            return new ResolvedBallItem
            {
                Item = item,
                State = BallItemState.Invalid,
                Reason = LanguageManager.T("配置已失效：该服务器没有选中的启用指标"),
                Title = LanguageManager.F("服务器 · {0}", label),
            };
        }

        ApplyForcedStyles(subs);
        return new ResolvedBallItem
        {
            Item = item,
            State = BallItemState.Valid,
            SubItems = subs,
            Title = LanguageManager.F("服务器 · {0}", label),
        };
    }

    private static IEnumerable<MetricInstance> SelectInstances(
        List<MetricInstance> all, string serverId, MetricType type, BallItem item)
    {
        var candidates = all
            .Where(i => i.ServerId.Equals(serverId, StringComparison.OrdinalIgnoreCase) && i.Type == type);
        if (type == MetricType.Gpu && item.GpuSelectors.Count > 0)
        {
            var set = item.GpuSelectors.ToHashSet(StringComparer.OrdinalIgnoreCase);
            candidates = candidates.Where(i => set.Contains(i.Selector));
        }
        else if (type == MetricType.Disk && item.DiskSelectors.Count > 0)
        {
            var set = item.DiskSelectors.ToHashSet(StringComparer.OrdinalIgnoreCase);
            candidates = candidates.Where(i => set.Contains(i.Selector));
        }

        return type switch
        {
            MetricType.Gpu => candidates.OrderBy(i => int.TryParse(i.Selector, out var n) ? n : int.MaxValue)
                .ThenBy(i => i.Selector, StringComparer.OrdinalIgnoreCase),
            MetricType.Disk => candidates.OrderBy(i => i.Selector, StringComparer.OrdinalIgnoreCase),
            _ => candidates,
        };
    }

    private static BallSubItem MakeGroup(
        IReadOnlyList<MetricInstance> instances,
        BallItem item,
        MetricType type,
        string serverLabel,
        string prefix,
        string identity)
    {
        var measure = type switch
        {
            MetricType.Gpu => NormalizeGpuMeasure(item.GpuMeasure),
            MetricType.Disk => NormalizeDiskMeasure(item.DiskMeasure),
            _ => "usage",
        };
        return new BallSubItem
        {
            Instances = instances,
            Style = StyleOfGroup(type, instances),
            Measure = measure,
            CaptionPrefix = prefix,
            ServerLabel = serverLabel,
            Identity = identity,
        };
    }

    /// <summary>
    /// 单实例沿用主窗口 displayMode；同一服务器的多 GPU 强制合并为一张多线折线图，
    /// 多磁盘合并为一张多柱柱状图（否则球内会变成一排各自独立的微型图表）。
    /// </summary>
    private static BallChartStyle StyleOfGroup(MetricType type, IReadOnlyList<MetricInstance> instances)
    {
        if (type == MetricType.Gpu)
        {
            if (instances.Count > 1) return BallChartStyle.Line;
            return StyleOf(instances[0].DisplayMode);
        }
        if (type == MetricType.Disk)
        {
            if (instances.Count > 1) return BallChartStyle.Bar;
            return StyleOf(instances[0].DisplayMode);
        }
        return StyleOf(instances[0].DisplayMode);
    }

    private static void ApplyForcedStyles(List<BallSubItem> subs)
    {
        if (subs.Count <= 4) return;
        for (var i = 0; i < subs.Count; i++)
        {
            var sub = subs[i];
            if (sub.IsGpu && sub.Style != BallChartStyle.Line)
            {
                subs[i] = new BallSubItem
                {
                    Instances = sub.Instances,
                    Style = BallChartStyle.Line,
                    Measure = sub.Measure,
                    CaptionPrefix = sub.CaptionPrefix,
                    ServerLabel = sub.ServerLabel,
                    Identity = sub.Identity,
                };
            }
            else if (sub.IsDisk && sub.Style != BallChartStyle.Bar)
            {
                subs[i] = new BallSubItem
                {
                    Instances = sub.Instances,
                    Style = BallChartStyle.Bar,
                    Measure = sub.Measure,
                    CaptionPrefix = sub.CaptionPrefix,
                    ServerLabel = sub.ServerLabel,
                    Identity = sub.Identity,
                };
            }
        }
    }

    private static BallChartStyle StyleOf(DisplayMode mode) => mode switch
    {
        DisplayMode.Line => BallChartStyle.Line,
        DisplayMode.Bar => BallChartStyle.Bar,
        // Ring 与 Hidden 在悬浮球中都画圆环：hidden 仅影响主窗口，不阻止悬浮球引用。
        _ => BallChartStyle.Ring,
    };

    public static string NormalizeGpuMeasure(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "memory" or "vram" or "mem" => "memory",
        "temperature" or "temp" => "temperature",
        _ => "utilization",
    };

    public static string NormalizeDiskMeasure(string? value) =>
        (value ?? "").Trim().ToLowerInvariant() == "free" ? "free" : "usage";

    private static string MetricLabel(MetricType type, BallItem item) => type switch
    {
        MetricType.Cpu => "CPU",
        MetricType.Mem => LanguageManager.T("内存"),
        MetricType.Gpu => NormalizeGpuMeasure(item.GpuMeasure) switch
        {
            "memory" => LanguageManager.T("GPU显存"),
            "temperature" => LanguageManager.T("GPU温度"),
            _ => LanguageManager.T("GPU利用率"),
        },
        MetricType.Disk => LanguageManager.T(NormalizeDiskMeasure(item.DiskMeasure) == "free" ? "磁盘剩余空间" : "磁盘占用"),
        _ => type.ToConfigName(),
    };

    public static string ServerLabel(string serverId, IReadOnlyList<ServerConfig> servers)
    {
        var server = servers.FirstOrDefault(s => s.Id.Equals(serverId, StringComparison.OrdinalIgnoreCase));
        return server?.Label ?? (serverId.Equals("local", StringComparison.OrdinalIgnoreCase) ? LanguageManager.T("本机") : serverId);
    }

    /// <summary>悬浮球子项底部的短服务器名：优先用显示名的第一个词（如 “3090 (…)” → “3090”）。</summary>
    public static string ShortServerLabel(string serverId, IReadOnlyList<ServerConfig> servers)
    {
        if (serverId.Equals("local", StringComparison.OrdinalIgnoreCase)) return "local";
        var label = ServerLabel(serverId, servers).Trim();
        var first = label.Split(new[] { ' ', '(', '（' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(first) ? serverId : first;
    }

    public static List<BallItem> BuildDefaultItems(IReadOnlyList<MetricInstance> instances, IReadOnlyList<ServerConfig> servers)
    {
        var items = new List<BallItem>();
        var serverIds = new List<string>();
        if (instances.Any(i => i.ServerId.Equals("local", StringComparison.OrdinalIgnoreCase))) serverIds.Add("local");
        serverIds.AddRange(servers.Where(s => s.Enabled).Select(s => s.Id));
        foreach (var serverId in serverIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var hasAny = instances.Any(i => i.ServerId.Equals(serverId, StringComparison.OrdinalIgnoreCase));
            if (!hasAny) continue;
            items.Add(new BallItem
            {
                Kind = "server",
                ServerId = serverId,
                Types = TypeOrder
                    .Where(t => instances.Any(i => i.ServerId.Equals(serverId, StringComparison.OrdinalIgnoreCase) && i.Type == t))
                    .Select(t => t.ToConfigName())
                    .ToList(),
            });
        }
        return items;
    }
}

using System.Windows.Media;
using LMonitor.Core.Metrics;

namespace LMonitor.Ui.Views;

/// <summary>状态/阈值颜色（随 UiTheme 切换）。</summary>
public static class UiColors
{
    public static Color Green => UiTheme.Green;
    public static Color Yellow => UiTheme.Yellow;
    public static Color Red => UiTheme.Red;
    public static Color Purple => UiTheme.Purple;
    public static Color Gray => UiTheme.Gray;
    public static Color Blue => UiTheme.Accent;

    public static Color SeverityColor(MetricInstance instance, double? percent)
    {
        if (percent is not { } p) return Gray;
        if (instance.Critical is { } c && p >= c) return Red;
        if (instance.Warn is { } w && p >= w) return Yellow;
        return Green;
    }

    public static Color StatusColor(MetricSnapshot? snapshot, MetricInstance instance)
    {
        if (snapshot == null) return Gray;
        return snapshot.Status switch
        {
            MetricStatus.Ok => SeverityColor(instance, snapshot.Percent),
            MetricStatus.Error => Red,
            MetricStatus.Unsupported => Yellow,
            MetricStatus.Blocked => Purple,
            _ => Gray,
        };
    }

    public static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static SolidColorBrush Brush(Color color) => new(color);

    public static Color SourceBadgeColor(CollectSource source) => source switch
    {
        CollectSource.Agent => UiTheme.AgentBadge,
        CollectSource.Ssh => UiTheme.SshBadge,
        CollectSource.Local => UiTheme.LocalBadge,
        CollectSource.Demo => UiTheme.DemoBadge,
        _ => UiTheme.NeutralBadge,
    };
}

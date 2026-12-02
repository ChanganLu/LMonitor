using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LMonitor.Core.Floating;
using LMonitor.Core.Metrics;
using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using OxyPlot.Wpf;

namespace LMonitor.Ui.Views;

/// <summary>
/// 悬浮球内单个子项的微图表：圆环 / 折线 / 柱状。一个子项可以是一组实例：
/// 同一服务器的多张 GPU 画在同一张折线图里（不同颜色），多个磁盘画在同一张柱状图里。
/// 图表内不绘制说明文字；数值与摘要放在子项底部 caption。折线只保留最近 50 个点。
/// </summary>
public sealed class BallChart : Grid
{
    public const int BallHistoryPoints = 50;

    private readonly RingControl _ring = new();
    private readonly TextBlock _ringValue = new();
    private readonly PlotView _plot;
    private readonly PlotModel _model;
    private MetricSnapshot?[] _snapshots = Array.Empty<MetricSnapshot?>();

    public BallChart(BallSubItem sub)
    {
        SubItem = sub;
        ClipToBounds = true;

        _model = new PlotModel
        {
            Background = OxyColors.Transparent,
            PlotAreaBorderThickness = new OxyThickness(0),
            PlotMargins = new OxyThickness(0),
            Padding = new OxyThickness(0),
            IsLegendVisible = false,
        };
        _plot = new PlotView
        {
            Model = _model,
            Background = Brushes.Transparent,
            IsHitTestVisible = false,
            Margin = new Thickness(0),
        };

        if (sub.Style == BallChartStyle.Ring)
        {
            _ringValue.FontSize = 10;
            _ringValue.FontWeight = System.Windows.FontWeights.SemiBold;
            _ringValue.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            _ringValue.VerticalAlignment = System.Windows.VerticalAlignment.Center;
            Children.Add(_ring);
            Children.Add(_ringValue);
        }
        else
        {
            Children.Add(_plot);
        }
    }

    public BallSubItem SubItem { get; }

    public void Render(
        Func<MetricInstance, MetricSnapshot?> latest,
        Func<MetricInstance, IReadOnlyList<MetricSnapshot>> history)
    {
        _snapshots = SubItem.Instances.Select(latest).ToArray();
        if (SubItem.Style == BallChartStyle.Ring)
        {
            RenderRing(_snapshots[0]);
            return;
        }

        _model.Series.Clear();
        _model.Axes.Clear();
        _model.TextColor = UiTheme.Oxy(UiTheme.Muted);
        if (SubItem.Style == BallChartStyle.Bar)
        {
            RenderBar();
            return;
        }
        RenderLine(history);
    }

    private void RenderRing(MetricSnapshot? snapshot)
    {
        var color = ColorOf(SubItem.Instance, snapshot);
        var percent = RingPercent(snapshot);
        _ring.Value = percent ?? 0;
        _ring.RingColor = color;
        _ring.TrackColor = UiTheme.Border;
        _ringValue.Text = LabelText(snapshot);
        _ringValue.Foreground = UiColors.Brush(snapshot is { Status: MetricStatus.Ok } ? color : UiTheme.Muted);
    }

    private void RenderLine(Func<MetricInstance, IReadOnlyList<MetricSnapshot>> history)
    {
        var yMax = LineYMax();
        _model.Axes.Add(new LinearAxis
        {
            Position = AxisPosition.Left,
            Minimum = 0,
            Maximum = yMax,
            IsAxisVisible = false,
            IsPanEnabled = false,
            IsZoomEnabled = false,
            TickStyle = TickStyle.None,
        });
        _model.Axes.Add(new LinearAxis
        {
            Position = AxisPosition.Bottom,
            Minimum = 0,
            Maximum = BallHistoryPoints,
            IsAxisVisible = false,
            IsPanEnabled = false,
            IsZoomEnabled = false,
            TickStyle = TickStyle.None,
        });

        var maxPoints = 0;
        var hasPoints = false;
        for (var i = 0; i < SubItem.Instances.Count; i++)
        {
            var instance = SubItem.Instances[i];
            var color = SeriesColor(i);
            var series = new LineSeries
            {
                Color = UiTheme.Oxy(color),
                StrokeThickness = SubItem.Instances.Count > 1 ? 1.2 : 1.4,
                MarkerType = MarkerType.None,
            };
            var points = history(instance);
            var start = Math.Max(0, points.Count - BallHistoryPoints);
            var index = 0;
            for (var p = start; p < points.Count; p++)
            {
                var value = ChartValue(points[p]);
                if (value.HasValue) series.Points.Add(new DataPoint(index++, value.Value));
            }
            maxPoints = Math.Max(maxPoints, index);
            if (index > 0) hasPoints = true;
            if (index <= 2 && index > 0)
            {
                series.MarkerType = MarkerType.Circle;
                series.MarkerSize = 2;
                series.MarkerFill = UiTheme.Oxy(color);
            }
            _model.Series.Add(series);
        }
        // 历史点不足 50 时按实际点数拉伸 x 轴，避免短历史只占左侧一小段。
        _model.Axes[1].Maximum = Math.Max(2, maxPoints - 1);
        try { _model.InvalidatePlot(true); } catch { }
        _plot.Visibility = hasPoints ? Visibility.Visible : Visibility.Hidden;
    }

    private void RenderBar()
    {
        var count = SubItem.Instances.Count;
        var values = _snapshots.Select(s => ChartValue(s) ?? 0).ToArray();
        var yMax = BarYMax(values);
        var xAxis = new LinearAxis
        {
            Position = AxisPosition.Bottom,
            Minimum = -0.5,
            Maximum = Math.Max(0.5, count - 0.5),
            IsAxisVisible = false,
            IsPanEnabled = false,
            IsZoomEnabled = false,
            TickStyle = TickStyle.None,
        };
        var valueAxis = new LinearAxis
        {
            Position = AxisPosition.Left,
            Minimum = 0,
            Maximum = yMax,
            IsAxisVisible = false,
            IsPanEnabled = false,
            IsZoomEnabled = false,
            TickStyle = TickStyle.None,
        };
        _model.Axes.Add(xAxis);
        _model.Axes.Add(valueAxis);

        var bars = new RectangleBarSeries { StrokeThickness = 0 };
        for (var i = 0; i < count; i++)
        {
            bars.Items.Add(new RectangleBarItem(i - 0.32, 0, i + 0.32, values[i])
            {
                Color = UiTheme.Oxy(SeriesColor(i)),
            });
        }
        _model.Series.Add(bars);
        try { _model.InvalidatePlot(true); } catch { }
    }

    private double LineYMax()
    {
        if (SubItem.Instance.Type == MetricType.Disk && SubItem.Measure == "free")
        {
            return Math.Max(1, _snapshots.Where(s => s?.Total is > 0)
                .Select(s => s!.Total!.Value / 1024d / 1024 / 1024)
                .DefaultIfEmpty(1)
                .Max());
        }
        return 100;
    }

    private double BarYMax(double[] values)
    {
        if (SubItem.Instance.Type == MetricType.Disk && SubItem.Measure == "free")
        {
            var total = _snapshots.Where(s => s?.Total is > 0)
                .Select(s => s!.Total!.Value / 1024d / 1024 / 1024)
                .DefaultIfEmpty(1)
                .Max();
            return Math.Max(Math.Max(1, values.DefaultIfEmpty(0).Max() * 1.05), total);
        }
        return 100;
    }

    private double? ChartValue(MetricSnapshot? snapshot)
    {
        if (snapshot is not { Status: MetricStatus.Ok }) return null;
        if (SubItem.Instance.Type == MetricType.Disk && SubItem.Measure == "free")
        {
            var free = FreeBytes(snapshot);
            return free.HasValue ? free.Value / 1024d / 1024 / 1024 : null;
        }
        return PercentValue(snapshot);
    }

    private double? RingPercent(MetricSnapshot? snapshot)
    {
        if (snapshot is not { Status: MetricStatus.Ok }) return null;
        return SubItem.Instance.Type switch
        {
            MetricType.Gpu => SubItem.Measure switch
            {
                "memory" => snapshot.MemoryPercent,
                "temperature" => snapshot.TemperatureC,
                _ => snapshot.Percent,
            },
            MetricType.Disk when SubItem.Measure == "free" => snapshot.Percent.HasValue
                ? Math.Clamp(100 - snapshot.Percent.Value, 0, 100)
                : null,
            _ => snapshot.Percent,
        };
    }

    private double? PercentValue(MetricSnapshot? snapshot)
    {
        if (snapshot is not { Status: MetricStatus.Ok }) return null;
        return SubItem.Instance.Type switch
        {
            MetricType.Gpu => SubItem.Measure switch
            {
                "memory" => snapshot.MemoryPercent,
                "temperature" => snapshot.TemperatureC,
                _ => snapshot.Percent,
            },
            MetricType.Disk when SubItem.Measure == "free" => snapshot.Percent.HasValue
                ? Math.Clamp(100 - snapshot.Percent.Value, 0, 100)
                : null,
            _ => snapshot.Percent,
        };
    }

    private string LabelText(MetricSnapshot? snapshot)
    {
        if (snapshot is not { Status: MetricStatus.Ok }) return "--";
        if (SubItem.Instance.Type == MetricType.Gpu && SubItem.Measure == "temperature")
        {
            return snapshot.TemperatureC.HasValue ? $"{snapshot.TemperatureC.Value:0}°" : "--";
        }
        var percent = RingPercent(snapshot);
        return percent.HasValue ? $"{percent.Value:0}" : "--";
    }

    private static double? FreeBytes(MetricSnapshot snapshot) =>
        snapshot.FreeBytes ?? (snapshot.Total.HasValue && snapshot.Used.HasValue ? snapshot.Total.Value - snapshot.Used.Value : null);

    private Color SeriesColor(int index) =>
        SubItem.Instances.Count > 1 ? UiTheme.SeriesColor(index) : ColorOf(SubItem.Instance, _snapshots.FirstOrDefault());

    private Color ColorOf(MetricInstance instance, MetricSnapshot? snapshot)
    {
        if (snapshot is not { Status: MetricStatus.Ok }) return UiColors.StatusColor(snapshot, instance);
        if (instance.Type == MetricType.Gpu && SubItem.Measure == "temperature")
        {
            return snapshot.TemperatureC switch
            {
                < 60 => UiTheme.Green,
                < 75 => UiTheme.Yellow,
                _ => UiTheme.Red,
            };
        }
        return UiColors.SeverityColor(instance, PercentValue(snapshot));
    }
}

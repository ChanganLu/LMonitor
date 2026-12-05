using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LMonitor.Core.Localization;
using LMonitor.Core.Metrics;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using OxyPlot.Wpf;

namespace LMonitor.Ui.Views;

/// <summary>
/// 同类指标聚合卡片：同一服务器的多张 GPU / 多个磁盘画在同一个折线图或柱状图里。
/// 折线图在线条末端用同色文字标出 GPU 0/1/…，并做纵向防重叠；旁边显式标出索引与空闲数量。
/// </summary>
public sealed class GroupMetricCard : UserControl
{
    private sealed record MeasureOption(string Label, string Value)
    {
        public override string ToString() => Label;
    }

    private readonly MetricType _type;
    private readonly IReadOnlyList<MetricInstance> _instances;
    private readonly Border _root;
    private readonly PlotModel _model;
    private readonly PlotView _plot;
    private readonly TextBlock _summary;
    private readonly TextBlock _status;
    private readonly Border _sourceBadge;
    private readonly TextBlock _sourceText;
    private readonly ComboBox _measureBox;
    private readonly Dictionary<InstanceKey, IReadOnlyList<MetricSnapshot>> _history = new();
    private string _measure;
    private bool _suppressMeasure;
    private DateTimeOffset _now;
    private MetricSnapshot?[] _latest;

    public GroupMetricCard(MetricType type, IReadOnlyList<MetricInstance> instances)
    {
        _type = type;
        _instances = instances.OrderBy(i => SelectorOrder(i.Selector)).ToList();
        _latest = new MetricSnapshot?[_instances.Count];
        _measure = type switch
        {
            MetricType.Gpu => (instances.FirstOrDefault()?.Measure ?? "utilization") switch
            {
                "memory" => "memory",
                "temperature" => "temperature",
                _ => "utilization",
            },
            MetricType.Disk => instances.FirstOrDefault()?.Measure == "free" ? "free" : "usage",
            _ => "usage",
        };

        var root = new Border
        {
            Background = UiTheme.Brush(UiTheme.Card),
            BorderBrush = UiTheme.Brush(UiTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Width = 610,
        };
        _root = root;

        var title = new TextBlock
        {
            Text = type == MetricType.Gpu ? "GPU" : LanguageManager.T("磁盘"),
            FontSize = 13,
            FontWeight = System.Windows.FontWeights.SemiBold,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        };
        _sourceBadge = new Border
        {
            Padding = new System.Windows.Thickness(4, 1, 4, 1),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Margin = new System.Windows.Thickness(8, 0, 0, 0),
        };
        _sourceText = new TextBlock { FontSize = 9 };
        _sourceBadge.Child = _sourceText;
        _measureBox = new ComboBox
        {
            Width = 130,
            Height = 24,
            FontSize = 10,
            Margin = new System.Windows.Thickness(8, 0, 0, 0),
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        };
        BuildMeasureOptions();
        var header = new DockPanel { LastChildFill = false };
        header.Children.Add(title);
        header.Children.Add(_measureBox);
        DockPanel.SetDock(_measureBox, Dock.Right);
        header.Children.Add(_sourceBadge);
        DockPanel.SetDock(_sourceBadge, Dock.Right);

        _summary = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(0, 3, 0, 2),
            Foreground = UiTheme.Brush(UiTheme.Muted),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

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
            Height = 122,
            Background = Brushes.Transparent,
            IsHitTestVisible = false,
        };

        _status = new TextBlock
        {
            FontSize = 10,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = UiTheme.Brush(UiTheme.Muted),
        };

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(_summary);
        stack.Children.Add(_plot);
        stack.Children.Add(_status);
        root.Child = stack;
        Content = root;

        _measureBox.SelectionChanged += (_, _) =>
        {
            if (_suppressMeasure || _measureBox.SelectedValue is not string value || value == _measure) return;
            _measure = value;
            Render();
        };
        UiTheme.Changed += OnThemeChanged;
        Render();
    }

    public MetricType Type => _type;
    public IReadOnlyList<MetricInstance> Instances => _instances;
    public IReadOnlyList<InstanceKey> Keys => _instances.Select(i => i.Key).ToList();

    private void OnThemeChanged()
    {
        try { Render(); } catch { }
    }

    public void Detach() => UiTheme.Changed -= OnThemeChanged;

    private void BuildMeasureOptions()
    {
        var options = _type == MetricType.Gpu
            ? new List<MeasureOption>
            {
                new(LanguageManager.T("GPU 利用率"), "utilization"),
                new(LanguageManager.T("显存利用率"), "memory"),
                new(LanguageManager.T("GPU 温度"), "temperature"),
            }
            : new List<MeasureOption>
            {
                new(LanguageManager.T("占用率"), "usage"),
                new(LanguageManager.T("剩余空间"), "free"),
            };
        _suppressMeasure = true;
        _measureBox.ItemsSource = options;
        _measureBox.DisplayMemberPath = nameof(MeasureOption.Label);
        _measureBox.SelectedValuePath = nameof(MeasureOption.Value);
        _measureBox.SelectedValue = _measure;
        _suppressMeasure = false;
    }

    public void Update(SnapshotStore store, DateTimeOffset now)
    {
        _now = now;
        _latest = _instances.Select(i => store.Latest(i.Key)).ToArray();
        _history.Clear();
        foreach (var instance in _instances)
        {
            _history[instance.Key] = store.TryGet(instance.Key, out var history)
                ? history.Points
                : Array.Empty<MetricSnapshot>();
        }
        Render();
    }

    private void Render()
    {
        _suppressMeasure = true;
        _measureBox.SelectedValue = _measure;
        _suppressMeasure = false;
        _root.Background = UiTheme.Brush(UiTheme.Card);
        _root.BorderBrush = UiTheme.Brush(UiTheme.Border);
        _sourceBadge.Background = UiColors.Brush(UiColors.SourceBadgeColor(ResolveSource()));
        _sourceText.Text = ResolveSourceTag();
        _sourceText.Foreground = UiTheme.Brush(UiTheme.Muted);

        var maxValue = BuildChart();
        _summary.Text = BuildSummary();
        _summary.Foreground = UiTheme.Brush(UiTheme.Muted);
        _status.Text = BuildStatus();
        _status.Foreground = UiTheme.Brush(UiTheme.Muted);
        if (Content is Border border) border.BorderBrush = new SolidColorBrush(ResolveBorderColor(maxValue));
        _plot.Background = Brushes.Transparent;
    }

    private CollectSource ResolveSource()
    {
        var sources = _latest.Where(s => s != null).Select(s => s!.Source).Distinct().ToList();
        return sources.Count == 1 ? sources[0] : CollectSource.None;
    }

    private string ResolveSourceTag()
    {
        var sources = _latest.Where(s => s != null).Select(s => s!.Source).Distinct().ToList();
        if (sources.Count == 0) return "—";
        if (sources.Count == 1) return sources[0].ToDisplayTag();
        return "MIX";
    }

    private Color ResolveBorderColor(double maxValue)
    {
        if (_latest.Any(s => s?.Status == MetricStatus.Error)) return UiTheme.Red;
        if (_latest.Any(s => s?.Status == MetricStatus.Unsupported)) return UiTheme.Yellow;
        if (_latest.Any(s => s?.Status == MetricStatus.Blocked)) return UiTheme.Purple;
        if (_type == MetricType.Gpu && _measure == "temperature")
        {
            return maxValue >= 75 ? UiTheme.Red : maxValue >= 60 ? UiTheme.Yellow : UiTheme.Border;
        }
        var instance = _instances.FirstOrDefault();
        if (instance == null) return UiTheme.Border;
        return maxValue >= (instance.Critical ?? double.MaxValue)
            ? UiTheme.Red
            : maxValue >= (instance.Warn ?? double.MaxValue) ? UiTheme.Yellow : UiTheme.Border;
    }

    private bool IsBarMode => _instances.FirstOrDefault()?.DisplayMode == DisplayMode.Bar;

    private double BuildChart()
    {
        _model.Series.Clear();
        _model.Annotations.Clear();
        _model.Axes.Clear();
        _model.TextColor = UiTheme.Oxy(UiTheme.Muted);

        var values = _latest.Select((s, i) => (Value: MeasureValue(s), Index: i)).Where(v => v.Value.HasValue).ToList();
        var maxValue = values.Count > 0 ? values.Max(v => v.Value!.Value) : 0;
        var isFree = _type == MetricType.Disk && _measure == "free";
        var yMax = isFree ? Math.Max(1, Math.Max(maxValue * 1.1, TotalDiskGiB())) : 100;

        if (_instances.Count == 0)
        {
            _model.InvalidatePlot(true);
            return maxValue;
        }

        if (IsBarMode)
        {
            var xAxis = new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Minimum = -0.7,
                Maximum = Math.Max(0.7, _instances.Count - 0.3),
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
            for (var i = 0; i < _instances.Count; i++)
            {
                var value = values.FirstOrDefault(v => v.Index == i).Value ?? 0;
                bars.Items.Add(new RectangleBarItem(i - 0.32, 0, i + 0.32, value)
                {
                    Color = SeriesColor(i),
                });
            }
            _model.Series.Add(bars);
        }
        else
        {
            var xAxis = new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Minimum = 0,
                Maximum = 60,
                IsAxisVisible = false,
                IsPanEnabled = false,
                IsZoomEnabled = false,
                TickStyle = TickStyle.None,
            };
            var yAxis = new LinearAxis
            {
                Position = AxisPosition.Left,
                Minimum = 0,
                Maximum = yMax,
                IsAxisVisible = false,
                IsPanEnabled = false,
                IsZoomEnabled = false,
                TickStyle = TickStyle.None,
            };
            _model.Axes.Add(yAxis);
            _model.Axes.Add(xAxis);

            var maxPoints = 0;
            var labels = new List<(double Value, OxyColor Color, string Text)>();
            for (var i = 0; i < _instances.Count; i++)
            {
                var instance = _instances[i];
                var color = SeriesColor(i);
                var line = new LineSeries
                {
                    Color = color,
                    StrokeThickness = 1.7,
                    MarkerType = MarkerType.None,
                };
                var history = _history.TryGetValue(instance.Key, out var points) ? points : Array.Empty<MetricSnapshot>();
                var start = Math.Max(0, history.Count - 300);
                var pointIndex = 0;
                double? last = null;
                for (var h = start; h < history.Count; h++)
                {
                    var value = MeasureValue(history[h]);
                    if (value is { } v)
                    {
                        line.Points.Add(new DataPoint(pointIndex++, v));
                        last = v;
                    }
                }
                maxPoints = Math.Max(maxPoints, pointIndex);
                if (last.HasValue) labels.Add((last.Value, color, ShortLabel(instance)));
                _model.Series.Add(line);
            }
            xAxis.Maximum = Math.Max(10, maxPoints + Math.Max(4, maxPoints * 0.25));
            if (isFree) yMax = Math.Max(1, Math.Max(maxValue * 1.1, TotalDiskGiB()));
            yAxis.Maximum = yMax;

            foreach (var label in AdjustLabelPositions(labels, yMax))
            {
                _model.Annotations.Add(new TextAnnotation
                {
                    Text = label.Text,
                    TextPosition = new DataPoint(Math.Max(0, maxPoints - 1) + 0.35, label.Y),
                    TextColor = label.Color,
                    Stroke = OxyColors.Transparent,
                    TextHorizontalAlignment = OxyPlot.HorizontalAlignment.Left,
                    TextVerticalAlignment = OxyPlot.VerticalAlignment.Middle,
                    FontSize = 9,
                });
            }
        }

        _model.InvalidatePlot(true);
        return maxValue;
    }

    private List<(string Text, double Y, OxyColor Color)> AdjustLabelPositions(
        List<(double Value, OxyColor Color, string Text)> labels, double yMax)
    {
        var result = new List<(string Text, double Y, OxyColor Color)>();
        if (labels.Count == 0) return result;
        var gap = yMax * 0.105;
        var ordered = labels.OrderBy(l => l.Value).ToList();
        var positions = new double[ordered.Count];
        var prev = double.MinValue;
        for (var i = 0; i < ordered.Count; i++)
        {
            var y = Math.Max(ordered[i].Value, prev + gap);
            positions[i] = y;
            prev = y;
        }
        var overflow = positions[^1] - (yMax - gap * 0.4);
        if (overflow > 0)
        {
            for (var i = 0; i < positions.Length; i++) positions[i] -= overflow;
            for (var i = 1; i < positions.Length; i++) positions[i] = Math.Max(positions[i], positions[i - 1] + gap);
            if (positions[0] < gap * 0.4)
            {
                var shift = gap * 0.4 - positions[0];
                for (var i = 0; i < positions.Length; i++) positions[i] += shift;
            }
        }
        for (var i = 0; i < ordered.Count; i++)
        {
            var y = Math.Clamp(positions[i], gap * 0.4, Math.Max(gap * 0.4, yMax - gap * 0.4));
            result.Add((ordered[i].Text, y, ordered[i].Color));
        }
        return result;
    }

    private double TotalDiskGiB()
    {
        var totals = _latest.Where(s => s?.Total != null).Select(s => s!.Total!.Value / 1024 / 1024 / 1024).ToList();
        return totals.Count > 0 ? totals.Max() : 1;
    }

    private double? MeasureValue(MetricSnapshot? snapshot)
    {
        if (snapshot is not { Status: MetricStatus.Ok }) return null;
        if (_type == MetricType.Gpu)
        {
            return _measure switch
            {
                "memory" => snapshot.MemoryPercent,
                "temperature" => snapshot.TemperatureC,
                _ => snapshot.Percent,
            };
        }
        if (_measure == "free")
        {
            var free = snapshot.FreeBytes ?? (snapshot.Total.HasValue && snapshot.Used.HasValue ? snapshot.Total - snapshot.Used : null);
            return free / 1024 / 1024 / 1024;
        }
        return snapshot.Percent;
    }

    private OxyColor SeriesColor(int index) => UiTheme.Oxy(UiTheme.SeriesColor(index));

    private string ShortLabel(MetricInstance instance) => _type switch
    {
        MetricType.Gpu => $"GPU {instance.Selector}",
        MetricType.Disk => instance.Selector,
        _ => instance.DisplayName,
    };

    private string BuildSummary()
    {
        if (_type == MetricType.Gpu)
        {
            var indices = _instances.Select(i => i.Selector).ToList();
            var idle = _latest.Count(GpuActivity.IsIdle);
            return LanguageManager.F("GPU [{0}] | 空闲 {1} / {2}", string.Join(", ", indices), idle, _instances.Count);
        }
        var paths = _instances.Select(i => i.Selector).ToList();
        if (_measure == "free")
        {
            var freeGiB = _latest.Sum(s => s?.FreeBytes ?? 0) / 1024 / 1024 / 1024;
            return LanguageManager.F("磁盘 [{0}] | 共剩余 {1} GiB",
                string.Join(", ", paths), freeGiB.ToString("0.0", CultureInfo.InvariantCulture));
        }
        var percent = _latest.Where(s => s?.Percent != null).Select(s => s!.Percent!.Value).DefaultIfEmpty(0).Average();
        return LanguageManager.F("磁盘 [{0}] | 平均占用 {1}%",
            string.Join(", ", paths), percent.ToString("0.0", CultureInfo.InvariantCulture));
    }

    private string BuildStatus()
    {
        var ok = _latest.Count(s => s?.Status == MetricStatus.Ok);
        var errors = _latest.Count(s => s?.Status == MetricStatus.Error);
        var blocked = _latest.Count(s => s?.Status == MetricStatus.Blocked);
        var unsupported = _latest.Count(s => s?.Status == MetricStatus.Unsupported);
        var parts = new List<string>();
        if (errors > 0)
        {
            var firstError = _latest.FirstOrDefault(s => s?.Status == MetricStatus.Error && !string.IsNullOrWhiteSpace(s.Error))?.Error;
            parts.Add(string.IsNullOrWhiteSpace(firstError)
                ? LanguageManager.F("错误 {0}", errors)
                : LanguageManager.F("错误 {0}: {1}", errors, TruncateError(LanguageManager.TranslateDynamic(firstError!))));
        }
        if (blocked > 0) parts.Add(LanguageManager.F("阻塞 {0}", blocked));
        if (unsupported > 0) parts.Add(LanguageManager.F("不支持 {0}", unsupported));
        if (ok == 0 && parts.Count == 0) parts.Add(LanguageManager.T("等待数据"));
        if (ok > 0)
        {
            var latest = _latest.Where(s => s != null).Max(s => s!.Timestamp);
            var age = _now - latest;
            parts.Add(age.TotalSeconds < 2
                ? LanguageManager.T("更新于刚刚")
                : LanguageManager.F("更新于 {0} 前", FormatAge(age)));
        }
        _status.ToolTip = string.Join("\n", _latest
            .Where(s => s?.Status is MetricStatus.Error or MetricStatus.Blocked or MetricStatus.Unsupported)
            .Select(s => $"{s!.Key}\n{s.Status}\n{LanguageManager.TranslateDynamic(s.Error ?? "")}"));
        return string.Join(" · ", parts);
    }

    private static string TruncateError(string error)
    {
        var oneLine = error.Replace('\n', ' ').Trim();
        return oneLine.Length <= 140 ? oneLine : oneLine[..140] + "…";
    }

    private static string FormatAge(TimeSpan age)
    {
        if (age.TotalSeconds < 60) return $"{age.TotalSeconds:0}s";
        if (age.TotalMinutes < 60) return $"{age.TotalMinutes:0}m";
        return $"{age.TotalHours:0.0}h";
    }

    private static int SelectorOrder(string selector) =>
        int.TryParse(selector, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
}

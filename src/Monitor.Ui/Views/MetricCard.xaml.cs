using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LMonitor.Core.Localization;
using LMonitor.Core.Metrics;
using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;

namespace LMonitor.Ui.Views;

public partial class MetricCard : UserControl
{
    private sealed record MeasureOption(string Label, string Value)
    {
        public override string ToString() => Label;
    }

    private readonly PlotModel _plotModel;
    private readonly LineSeries _lineSeries;
    private readonly LinearAxis _xAxis;
    private readonly LinearAxis _yAxis;
    private readonly RectangleBarSeries _barSeries;
    private MetricSnapshot? _snapshot;
    private IReadOnlyList<MetricSnapshot> _points = Array.Empty<MetricSnapshot>();
    private DateTimeOffset _now;
    private string _measure = "usage";
    private bool _suppressMeasureChange;
    private bool _isBar;

    public MetricInstance Instance { get; private set; }

    public MetricCard(MetricInstance instance)
    {
        InitializeComponent();
        Instance = instance;

        _plotModel = new PlotModel
        {
            Background = OxyColors.Transparent,
            PlotAreaBorderThickness = new OxyThickness(0),
            PlotMargins = new OxyThickness(0),
            Padding = new OxyThickness(0),
        };
        _yAxis = new LinearAxis
        {
            Position = AxisPosition.Left,
            Minimum = 0,
            Maximum = 100,
            IsAxisVisible = false,
            IsPanEnabled = false,
            IsZoomEnabled = false,
            TickStyle = TickStyle.None,
            MinorTickSize = 0,
            MajorTickSize = 0,
        };
        _xAxis = new LinearAxis
        {
            Position = AxisPosition.Bottom,
            Minimum = 0,
            Maximum = 120,
            IsAxisVisible = false,
            IsPanEnabled = false,
            IsZoomEnabled = false,
            TickStyle = TickStyle.None,
            MinorTickSize = 0,
            MajorTickSize = 0,
        };
        _plotModel.Axes.Add(_yAxis);
        _plotModel.Axes.Add(_xAxis);
        _lineSeries = new LineSeries
        {
            StrokeThickness = 1.8,
            Color = UiTheme.Oxy(UiTheme.Green),
            MarkerType = MarkerType.None,
        };
        _barSeries = new RectangleBarSeries
        {
            StrokeThickness = 0,
            FillColor = UiTheme.Oxy(UiTheme.Green),
        };
        Plot.Model = _plotModel;

        _measure = NormalizeMeasure(instance.Measure, instance.Type);
        BuildMeasureOptions(instance);
        ApplyLayout(instance);
        NameText.Text = LanguageManager.T(instance.DisplayName);
        SubText.Text = BuildSubText(instance);
        DetailText.Text = "";
        StatusText.Text = LanguageManager.T("等待数据");
        ValueText.Text = "--";
        ApplyThemeColors();
        UiTheme.Changed += OnThemeChanged;
    }

    private void OnThemeChanged()
    {
        ApplyThemeColors();
        Render();
    }

    public void Detach() => UiTheme.Changed -= OnThemeChanged;

    private void ApplyThemeColors()
    {
        RootBorder.Background = UiTheme.Brush(UiTheme.Card);
        RootBorder.BorderBrush = UiTheme.Brush(UiTheme.Border);
        SourceBadge.Background = UiColors.Brush(UiColors.SourceBadgeColor(_snapshot?.Source ?? CollectSource.None));
        SourceText.Foreground = UiTheme.Brush(UiTheme.Muted);
        StatusText.Foreground = UiTheme.Brush(UiTheme.Muted);
        CoreText.Foreground = UiTheme.Brush(UiTheme.Muted);
        DetailText.Foreground = UiTheme.Brush(UiTheme.Muted);
    }

    private static string NormalizeMeasure(string? measure, MetricType type)
    {
        var value = (measure ?? "").Trim().ToLowerInvariant();
        if (type == MetricType.Gpu)
        {
            return value switch
            {
                "memory" => "memory",
                "temperature" or "temp" => "temperature",
                _ => "utilization",
            };
        }
        if (type == MetricType.Disk) return value == "free" ? "free" : "usage";
        return "usage";
    }

    private void BuildMeasureOptions(MetricInstance instance)
    {
        if (instance.Type is not (MetricType.Gpu or MetricType.Disk))
        {
            MeasureBox.Visibility = Visibility.Collapsed;
            return;
        }
        var options = instance.Type == MetricType.Gpu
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
        _suppressMeasureChange = true;
        MeasureBox.ItemsSource = options;
        MeasureBox.DisplayMemberPath = nameof(MeasureOption.Label);
        MeasureBox.SelectedValuePath = nameof(MeasureOption.Value);
        MeasureBox.SelectedValue = _measure;
        _suppressMeasureChange = false;
        MeasureBox.Visibility = Visibility.Visible;
        MeasureBox.SelectionChanged += (_, _) =>
        {
            if (_suppressMeasureChange) return;
            if (MeasureBox.SelectedValue is string value && value != _measure)
            {
                _measure = value;
                Render();
            }
        };
    }

    private static string BuildSubText(MetricInstance instance)
    {
        var parts = new List<string>
        {
            $"{instance.IntervalSeconds.ToString("0.##", CultureInfo.InvariantCulture)}s",
            instance.DisplayMode.ToConfigName(),
        };
        if (instance.Warn.HasValue) parts.Add($"warn {instance.Warn.Value.ToString("0.#", CultureInfo.InvariantCulture)}%");
        if (instance.Critical.HasValue) parts.Add($"crit {instance.Critical.Value.ToString("0.#", CultureInfo.InvariantCulture)}%");
        return string.Join(" · ", parts);
    }

    private void ApplyLayout(MetricInstance instance)
    {
        _isBar = instance.DisplayMode == DisplayMode.Bar;
        if (instance.DisplayMode is DisplayMode.Line or DisplayMode.Bar)
        {
            Plot.Visibility = Visibility.Visible;
            RingHost.Visibility = Visibility.Collapsed;
        }
        else
        {
            Plot.Visibility = Visibility.Collapsed;
            RingHost.Visibility = Visibility.Visible;
        }
    }

    public void Bind(MetricInstance instance)
    {
        Instance = instance;
        NameText.Text = LanguageManager.T(instance.DisplayName);
        SubText.Text = BuildSubText(instance);
        _measure = NormalizeMeasure(instance.Measure, instance.Type);
        BuildMeasureOptions(instance);
        ApplyLayout(instance);
        Render();
    }

    public void Update(MetricSnapshot? snapshot, IReadOnlyList<MetricSnapshot> points, DateTimeOffset now)
    {
        _snapshot = snapshot;
        _points = points;
        _now = now;
        Render();
    }

    private void Render()
    {
        var instance = Instance;
        var snapshot = _snapshot;
        var (value, unit, valueText, detail, color) = Describe(snapshot);

        SourceText.Text = snapshot == null ? "—" : snapshot.Source.ToDisplayTag();
        SourceBadge.Background = UiColors.Brush(UiColors.SourceBadgeColor(snapshot?.Source ?? CollectSource.None));
        CoreText.Text = instance.Type == MetricType.Cpu && snapshot?.Cores is > 0
            ? LanguageManager.F("{0} 逻辑核", snapshot.Cores)
            : "";

        if (instance.DisplayMode == DisplayMode.Ring)
        {
            var ringPercent = RingPercent(snapshot);
            Ring.Value = ringPercent ?? 0;
            Ring.RingColor = color;
            Ring.TrackColor = UiTheme.Border;
            RingValue.Text = RingLabel(snapshot);
            RingValue.Foreground = UiColors.Brush(color);
        }
        else if (_isBar)
        {
            RenderBar(value, color);
        }
        else
        {
            RenderLine(color);
        }

        if (snapshot == null || snapshot.Status == MetricStatus.Waiting)
        {
            ValueText.Text = "--";
            DetailText.Text = LanguageManager.TranslateDynamic(snapshot?.Detail ?? "");
            StatusText.Text = LanguageManager.T("等待数据");
            StatusText.Foreground = UiTheme.Brush(UiTheme.Muted);
            RootBorder.BorderBrush = UiTheme.Brush(UiTheme.Border);
            ShowOverlay(LanguageManager.T("等待数据"), UiTheme.Gray);
            return;
        }

        if (snapshot.Status == MetricStatus.Ok)
        {
            ShowOverlay(null, color);
            ValueText.Text = valueText;
            ValueText.Foreground = UiColors.Brush(color);
            DetailText.Text = LanguageManager.TranslateDynamic(detail);
            var age = _now - snapshot.Timestamp;
            StatusText.Text = age.TotalSeconds < 2
                ? LanguageManager.T("更新于刚刚")
                : LanguageManager.F("更新于 {0} 前", FormatAge(age));
            StatusText.Foreground = UiTheme.Brush(UiTheme.Muted);
            RootBorder.BorderBrush = color == UiTheme.Green
                ? UiTheme.Brush(UiTheme.Border)
                : UiColors.Brush(color);
            ToolTip = LanguageManager.F("{0}\n{1}\n来源: {2}\n状态: {3}",
                instance.Key, LanguageManager.TranslateDynamic(snapshot.Detail ?? ""), snapshot.Source.ToDisplayTag(), snapshot.Status);
            return;
        }

        ShowOverlay(snapshot.Status switch
        {
            MetricStatus.Blocked => LanguageManager.T("Agent 不可用"),
            MetricStatus.Unsupported => LanguageManager.T("不支持的输出格式"),
            MetricStatus.Error => LanguageManager.T("采集失败"),
            _ => LanguageManager.T(snapshot.Status.ToDisplayText()),
        }, color);
        ValueText.Text = snapshot.Status == MetricStatus.Unsupported ? "N/A" : "!";
        ValueText.Foreground = UiColors.Brush(color);
        DetailText.Text = "";
        StatusText.Text = snapshot.Status switch
        {
            MetricStatus.Unsupported => "Unsupported: " + LanguageManager.TranslateDynamic(snapshot.Error ?? ""),
            MetricStatus.Blocked => LanguageManager.TranslateDynamic(snapshot.Error ?? ""),
            MetricStatus.Error => "Error: " + LanguageManager.TranslateDynamic(snapshot.Error ?? ""),
            _ => LanguageManager.TranslateDynamic(snapshot.Error ?? ""),
        };
        StatusText.Foreground = UiColors.Brush(color);
        RootBorder.BorderBrush = UiColors.Brush(color);
        ToolTip = $"{instance.Key}\n{snapshot.Status}\n{LanguageManager.TranslateDynamic(snapshot.Error ?? "")}";
    }

    private (double? value, string unit, string valueText, string detail, Color color) Describe(MetricSnapshot? snapshot)
    {
        var instance = Instance;
        if (snapshot is not { Status: MetricStatus.Ok })
        {
            return (null, "", "--", snapshot?.Detail ?? "", UiColors.StatusColor(snapshot, instance));
        }

        if (instance.Type == MetricType.Gpu)
        {
            switch (_measure)
            {
                case "memory":
                {
                    var memoryPercent = snapshot.MemoryPercent;
                    var detail = snapshot.Used.HasValue && snapshot.Total is > 0
                        ? $"{snapshot.Used.Value / 1024 / 1024:0} / {snapshot.Total.Value / 1024 / 1024:0} MiB"
                        : snapshot.Detail;
                    return (memoryPercent, "%",
                        memoryPercent.HasValue ? $"{memoryPercent.Value.ToString("0.0", CultureInfo.InvariantCulture)}%" : "--",
                        detail ?? "", UiColors.SeverityColor(instance, memoryPercent));
                }
                case "temperature":
                {
                    var temperature = snapshot.TemperatureC;
                    var color = temperature switch
                    {
                        < 60 => UiTheme.Green,
                        < 75 => UiTheme.Yellow,
                        _ => UiTheme.Red,
                    };
                    return (temperature, "°C",
                        temperature.HasValue ? $"{temperature.Value.ToString("0", CultureInfo.InvariantCulture)}°C" : "--",
                        snapshot.Detail ?? "", color);
                }
                default:
                {
                    var percent = snapshot.Percent;
                    return (percent, "%",
                        percent.HasValue ? $"{percent.Value.ToString("0.0", CultureInfo.InvariantCulture)}%" : "--",
                        snapshot.Detail ?? "", UiColors.SeverityColor(instance, percent));
                }
            }
        }

        if (instance.Type == MetricType.Disk)
        {
            if (_measure == "free")
            {
                var free = snapshot.FreeBytes ?? (snapshot.Total.HasValue && snapshot.Used.HasValue ? snapshot.Total - snapshot.Used : null);
                var freeText = free.HasValue
                    ? LanguageManager.F("剩余 {0} GiB", (free.Value / 1024 / 1024 / 1024).ToString("0.0", CultureInfo.InvariantCulture))
                    : "--";
                return (free, "GiB", freeText, snapshot.Detail ?? "", UiColors.SeverityColor(instance, snapshot.Percent));
            }
            var percent = snapshot.Percent;
            return (percent, "%",
                percent.HasValue ? $"{percent.Value.ToString("0.0", CultureInfo.InvariantCulture)}%" : "--",
                snapshot.Detail ?? "", UiColors.SeverityColor(instance, percent));
        }

        var p = snapshot.Percent;
        return (p, "%",
            p.HasValue ? $"{p.Value.ToString("0.0", CultureInfo.InvariantCulture)}%" : "--",
            snapshot.Detail ?? "", UiColors.SeverityColor(instance, p));
    }

    private double? RingPercent(MetricSnapshot? snapshot)
    {
        if (snapshot is not { Status: MetricStatus.Ok }) return null;
        if (Instance.Type == MetricType.Gpu)
        {
            return _measure switch
            {
                "memory" => snapshot.MemoryPercent,
                "temperature" => snapshot.TemperatureC,
                _ => snapshot.Percent,
            };
        }
        if (Instance.Type == MetricType.Disk && _measure == "free")
        {
            return snapshot.Percent.HasValue ? Math.Clamp(100 - snapshot.Percent.Value, 0, 100) : null;
        }
        return snapshot.Percent;
    }

    private string RingLabel(MetricSnapshot? snapshot)
    {
        if (snapshot is not { Status: MetricStatus.Ok }) return "--";
        if (Instance.Type == MetricType.Gpu)
        {
            if (_measure == "temperature") return snapshot.TemperatureC.HasValue ? $"{snapshot.TemperatureC.Value:0}°C" : "--";
            if (_measure == "memory") return snapshot.MemoryPercent.HasValue ? $"{snapshot.MemoryPercent.Value:0}%" : "--";
        }
        if (Instance.Type == MetricType.Disk && _measure == "free" && snapshot.Percent.HasValue)
        {
            return $"{Math.Clamp(100 - snapshot.Percent.Value, 0, 100):0}%";
        }
        return snapshot.Percent.HasValue ? $"{snapshot.Percent.Value:0}%" : "--";
    }

    private void RenderLine(Color color)
    {
        _plotModel.Series.Clear();
        _plotModel.Axes.Clear();
        _plotModel.Axes.Add(_yAxis);
        _plotModel.Axes.Add(_xAxis);
        _lineSeries.Points.Clear();

        var window = 300;
        var start = Math.Max(0, _points.Count - window);
        var index = 0;
        double? maxValue = null;
        for (var i = start; i < _points.Count; i++)
        {
            var value = MeasureValue(_points[i]);
            if (value is { } v)
            {
                _lineSeries.Points.Add(new DataPoint(index++, v));
                maxValue = Math.Max(maxValue ?? 0, v);
            }
        }
        _xAxis.Maximum = Math.Max(60, index);
        if (Instance.Type == MetricType.Disk && _measure == "free")
        {
            var totalGiB = _snapshot?.Total.HasValue == true ? _snapshot.Total.Value / 1024 / 1024 / 1024 : 100;
            _yAxis.Maximum = Math.Max(totalGiB, maxValue ?? 1);
        }
        else
        {
            _yAxis.Maximum = 100;
        }
        _plotModel.Series.Add(_lineSeries);
        _lineSeries.Color = UiTheme.Oxy(color);
        _lineSeries.MarkerType = index <= 1 ? MarkerType.Circle : MarkerType.None;
        _lineSeries.MarkerSize = 3;
        _lineSeries.MarkerFill = UiTheme.Oxy(color);
        InvalidatePlot();
    }

    private void RenderBar(double? value, Color color)
    {
        _plotModel.Series.Clear();
        _plotModel.Axes.Clear();
        var xAxis = new LinearAxis
        {
            Position = AxisPosition.Bottom,
            Minimum = -0.6,
            Maximum = 0.6,
            IsAxisVisible = false,
            IsPanEnabled = false,
            IsZoomEnabled = false,
            TickStyle = TickStyle.None,
        };
        var valueAxis = new LinearAxis
        {
            Position = AxisPosition.Left,
            Minimum = 0,
            Maximum = Instance.Type == MetricType.Disk && _measure == "free"
                ? Math.Max(1, _snapshot?.Total ?? 100)
                : 100,
            IsAxisVisible = false,
            IsPanEnabled = false,
            IsZoomEnabled = false,
            TickStyle = TickStyle.None,
        };
        _plotModel.Axes.Add(xAxis);
        _plotModel.Axes.Add(valueAxis);
        _barSeries.Items.Clear();
        _barSeries.FillColor = UiTheme.Oxy(color);
        _barSeries.Items.Add(new RectangleBarItem(-0.3, 0, 0.3, value ?? 0) { Color = UiTheme.Oxy(color) });
        _plotModel.Series.Add(_barSeries);
        InvalidatePlot();
    }

    private double? MeasureValue(MetricSnapshot snapshot)
    {
        if (snapshot.Status != MetricStatus.Ok) return null;
        if (Instance.Type == MetricType.Gpu)
        {
            return _measure switch
            {
                "memory" => snapshot.MemoryPercent,
                "temperature" => snapshot.TemperatureC,
                _ => snapshot.Percent,
            };
        }
        if (Instance.Type == MetricType.Disk && _measure == "free")
        {
            return snapshot.FreeBytes ?? (snapshot.Total.HasValue && snapshot.Used.HasValue ? snapshot.Total - snapshot.Used : null);
        }
        return snapshot.Percent;
    }

    private void InvalidatePlot()
    {
        try
        {
            _plotModel.InvalidatePlot(true);
        }
        catch
        {
            // 绘制异常不影响数据刷新
        }
    }

    private void ShowOverlay(string? text, Color color)
    {
        if (text == null)
        {
            PlotOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        PlotOverlay.Text = text;
        PlotOverlay.Foreground = UiColors.Brush(color);
        PlotOverlay.Visibility = Visibility.Visible;
    }

    private static string FormatAge(TimeSpan age)
    {
        if (age.TotalSeconds < 2) return "刚刚";
        if (age.TotalSeconds < 60) return $"{age.TotalSeconds:0}s";
        if (age.TotalMinutes < 60) return $"{age.TotalMinutes:0}m";
        return $"{age.TotalHours:0.0}h";
    }
}

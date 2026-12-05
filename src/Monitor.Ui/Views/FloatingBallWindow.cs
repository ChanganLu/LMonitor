using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using LMonitor.Collectors;
using LMonitor.Core.Config;
using LMonitor.Core.Floating;
using LMonitor.Core.Localization;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;

namespace LMonitor.Ui.Views;

/// <summary>
/// 桌面悬浮球（矩形）。宽高比约 4:1，轮播条目固定在球宽内，子项按数量平分宽度。
/// 支持悬停暂停、单击下一项、拖动、右键菜单、位置持久化；dark/light 主题即时生效。
/// </summary>
public sealed class FloatingBallWindow : Window
{
    private sealed class SubView
    {
        public required BallChart Chart { get; init; }
        public required TextBlock Caption { get; init; }
        public required BallSubItem SubItem { get; init; }
    }

    private sealed class EntryView
    {
        public required UIElement Root { get; init; }
        public required List<SubView> Subs { get; init; }
    }

    private readonly AppRuntime _runtime;
    private readonly LogHub _log;
    private readonly MonitorApp _app;
    private readonly DispatcherTimer _rotateTimer = new();
    private readonly DispatcherTimer _refreshTimer = new();
    private readonly Border _root;
    private readonly Grid _host;
    private FloatingBallConfig _config;
    private readonly List<ResolvedBallItem> _items = new();
    private EntryView? _view;
    private int _index = -1;
    private bool _hoverPaused;
    private bool _locked;
    private bool _clickThrough;
    private bool _down;
    private bool _moved;
    private Point _downScreen;
    private double _downLeft, _downTop;
    private DateTimeOffset _suppressReloadUntil;
    private double _width = 360;

    public FloatingBallWindow(AppRuntime runtime, LogHub log, MonitorApp app)
    {
        _runtime = runtime;
        _log = log;
        _app = app;
        _config = runtime.FloatingBall ?? FloatingBallConfig.CreateDefault();

        Title = LanguageManager.T("LMonitor 悬浮球");
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;

        _host = new Grid();
        _root = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = UiTheme.Brush(UiTheme.Border),
            Background = UiTheme.Brush(UiTheme.Card),
            Effect = new DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 2,
                Opacity = 0.45,
                Color = Colors.Black,
            },
            Child = _host,
        };
        Content = _root;

        ApplySize();
        ApplyPosition();
        _locked = _config.Position.Locked;
        _clickThrough = _config.Position.ClickThrough;

        BuildContextMenu();
        ResolveItems();
        BuildView(animate: false);

        _rotateTimer.Tick += (_, _) => RotateNext(animated: true);
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(400);
        _refreshTimer.Tick += (_, _) => RefreshView();
        _refreshTimer.Start();
        RestartRotation();

        RuntimeEvents();
        UiTheme.Changed += OnThemeChanged;
        LanguageManager.Changed += OnLanguageChanged;
        SourceInitialized += (_, _) => ApplyClickThrough();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                RestartRotation();
                RefreshView();
            }
            else
            {
                _rotateTimer.Stop();
            }
        };
        Closed += (_, _) =>
        {
            UiTheme.Changed -= OnThemeChanged;
            LanguageManager.Changed -= OnLanguageChanged;
        };

        MouseEnter += (_, _) => _hoverPaused = true;
        MouseLeave += (_, _) => _hoverPaused = false;
        MouseLeftButtonDown += OnMouseLeftDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseLeftUp;
        LocationChanged += OnLocationChanged;
    }

    public bool ClickThrough => _clickThrough;
    public bool Locked => _locked;

    private void RuntimeEvents()
    {
        _runtime.FloatingBallChanged += cfg => Dispatcher.BeginInvoke(() => OnBallConfigChanged(cfg));
        _runtime.ConfigReloaded += _ => Dispatcher.BeginInvoke(() =>
        {
            ResolveItems();
            BuildView(animate: false);
        });
    }

    private void OnBallConfigChanged(FloatingBallConfig cfg)
    {
        if (DateTimeOffset.Now < _suppressReloadUntil) return;
        if (cfg == _config) return;
        _config = cfg;
        _locked = cfg.Position.Locked;
        _clickThrough = cfg.Position.ClickThrough;
        ApplyClickThrough();
        ApplySize();
        ApplyPosition();
        ResolveItems();
        BuildView(animate: false);
        RestartRotation();
        _log.Info("Ball", "悬浮球配置已热重载");
    }

    private void OnThemeChanged()
    {
        try
        {
            _root.Background = UiTheme.Brush(UiTheme.Card);
            _root.BorderBrush = UiTheme.Brush(UiTheme.Border);
            BuildView(animate: false);
        }
        catch
        {
            // 主题切换失败不影响悬浮球
        }
    }

    private void OnLanguageChanged() => Dispatcher.BeginInvoke(() =>
    {
        Title = LanguageManager.T("LMonitor 悬浮球");
        BuildContextMenu();
        ResolveItems();
        BuildView(animate: false);
    });

    private void ResolveItems()
    {
        _items.Clear();
        var config = _runtime.Config?.Config;
        if (config == null) return;
        _items.AddRange(BallItemResolver.Resolve(
            _config,
            _runtime.Instances,
            config.Servers,
            _runtime.Snapshots.Histories.Keys.ToList()));
        _index = Math.Clamp(_index, -1, _items.Count - 1);
        if (_index < 0 && _items.Count > 0) _index = 0;
    }

    private void RestartRotation()
    {
        _rotateTimer.Stop();
        var seconds = Math.Clamp(_config.Rotation.IntervalSeconds, 1, 3600);
        _rotateTimer.Interval = TimeSpan.FromSeconds(seconds);
        if (_items.Count > 1) _rotateTimer.Start();
    }

    private void ApplySize()
    {
        var legacy = _config.Position.Size > 0 ? _config.Position.Size * 2.4 : 0;
        var raw = _config.Position.Width > 0 ? _config.Position.Width : legacy;
        _width = Math.Clamp(raw <= 0 ? 360 : raw, 240, 900);
        Width = _width;
        Height = Math.Round(_width / 4);
        _root.CornerRadius = new CornerRadius(10);
        _root.Padding = new Thickness(0);
    }

    private void ApplyPosition()
    {
        var x = _config.Position.X;
        var y = _config.Position.Y;
        var area = SystemParameters.WorkArea;
        x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - Width));
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - Height));
        Left = x;
        Top = y;
    }

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        _config.Position.X = Left;
        _config.Position.Y = Top;
        _suppressReloadUntil = DateTimeOffset.Now.AddSeconds(1.5);
        try
        {
            _runtime.SaveFloatingBall(_config);
        }
        catch (Exception ex)
        {
            _log.Warn("Ball", $"保存悬浮球位置失败: {ex.Message}");
        }
    }

    private void RotateNext(bool animated)
    {
        if (_items.Count == 0) return;
        if (_config.Rotation.PauseOnHover && _hoverPaused) return;
        int next;
        if (string.Equals(_config.Rotation.Mode, "random", StringComparison.OrdinalIgnoreCase) && _items.Count > 1)
        {
            var rnd = new Random();
            do next = rnd.Next(_items.Count); while (next == _index);
        }
        else
        {
            next = (_index + 1) % _items.Count;
        }
        _index = next;
        BuildView(animated);
    }

    private void BuildView(bool animate)
    {
        _view = null;
        if (_items.Count == 0 || _index < 0)
        {
            SetContent(BuildEmptyView(LanguageManager.T("未配置悬浮球条目")), animate);
            return;
        }
        var item = _items[_index];
        var view = item.State == BallItemState.Valid ? BuildItemView(item) : BuildInvalidView(item);
        SetContent(view, animate);
        RefreshView();
    }

    private void SetContent(UIElement view, bool animate)
    {
        if (!animate)
        {
            _host.Children.Clear();
            _host.Children.Add(view);
            _host.Opacity = 1;
            return;
        }
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(80));
        fadeOut.Completed += (_, _) =>
        {
            _host.Children.Clear();
            _host.Children.Add(view);
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(100));
            _host.BeginAnimation(OpacityProperty, fadeIn);
        };
        _host.BeginAnimation(OpacityProperty, fadeOut);
    }

    private UIElement BuildItemView(ResolvedBallItem item)
    {
        var margin = _width < 300 ? 6 : 8;
        var grid = new Grid { Margin = new Thickness(margin, 4, margin, 4) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());

        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = _width < 300 ? 8 : 8.5,
            Foreground = UiTheme.Brush(UiTheme.Muted),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        grid.Children.Add(title);

        var body = new UniformGrid { Rows = 1, Columns = Math.Max(1, item.SubItems.Count) };
        var subs = new List<SubView>(item.SubItems.Count);
        foreach (var sub in item.SubItems)
        {
            var cell = new Grid { Margin = new Thickness(2, 1, 2, 0) };
            cell.RowDefinitions.Add(new RowDefinition());
            cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var chart = new BallChart(sub) { Margin = new Thickness(0, 0, 0, 1) };
            cell.Children.Add(chart);
            var caption = new TextBlock
            {
                FontSize = _width < 300 || item.SubItems.Count > 4 ? 6.5 : 7.5,
                Foreground = UiTheme.Brush(UiTheme.Muted),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MaxHeight = item.SubItems.Count > 4 ? 24 : 14,
                Margin = new Thickness(0, 0, 0, 0),
            };
            Grid.SetRow(caption, 1);
            cell.Children.Add(caption);
            cell.ToolTip = string.Join(", ", sub.Instances.Select(i => i.Key.ToString()));
            body.Children.Add(cell);
            subs.Add(new SubView { Chart = chart, Caption = caption, SubItem = sub });
        }
        Grid.SetRow(body, 1);
        grid.Children.Add(body);

        _view = new EntryView { Root = grid, Subs = subs };
        return grid;
    }

    private UIElement BuildInvalidView(ResolvedBallItem item)
    {
        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 2, 10, 2),
        };
        stack.Children.Add(new TextBlock
        {
            Text = item.Title,
            FontSize = 9,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        stack.Children.Add(new TextBlock
        {
            Text = LanguageManager.T("配置已失效"),
            FontSize = 8,
            Foreground = UiTheme.Brush(UiTheme.Gray),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 0),
        });
        stack.Children.Add(new TextBlock
        {
            Text = item.Reason ?? "",
            FontSize = 7,
            Foreground = UiTheme.Brush(UiTheme.Gray),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
        });
        return new Border { Child = stack, ToolTip = $"{item.Item}\n{item.Reason}" };
    }

    private UIElement BuildEmptyView(string message) => new TextBlock
    {
        Text = message,
        FontSize = 9,
        Foreground = UiTheme.Brush(UiTheme.Muted),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        Margin = new Thickness(8),
    };

    private void RefreshView()
    {
        if (_items.Count == 0 || _index < 0) return;
        var item = _items[_index];
        if (item.State != BallItemState.Valid || _view == null) return;

        MetricSnapshot? Latest(MetricInstance instance) => _runtime.Snapshots.Latest(instance.Key);
        IReadOnlyList<MetricSnapshot> History(MetricInstance instance) =>
            _runtime.Snapshots.TryGet(instance.Key, out var history)
                ? history.Points
                : Array.Empty<MetricSnapshot>();

        foreach (var view in _view.Subs)
        {
            var snaps = view.SubItem.Instances.Select(Latest).ToArray();
            view.Chart.Render(Latest, History);
            var crowded = item.SubItems.Count > 4;
            var summary = BallCaption.Build(view.SubItem, item.SubItems, Latest, includePrefix: !crowded);
            view.Caption.Text = crowded ? $"{BallCaption.Identity(view.SubItem)}\n{summary}" : summary;
            var firstBad = snaps.Select((snap, index) => (snap, index))
                .FirstOrDefault(pair => pair.snap is not { Status: MetricStatus.Ok });
            view.Caption.Foreground = firstBad.snap == null || snaps.Any(s => s is { Status: MetricStatus.Ok })
                ? UiTheme.Brush(UiTheme.Muted)
                : UiColors.Brush(UiColors.StatusColor(firstBad.snap, view.SubItem.Instances[firstBad.index]));
            view.Caption.ToolTip = string.Join("\n", view.SubItem.Instances.Select(instance =>
            {
                var snap = Latest(instance);
                return snap == null
                    ? $"{instance.Key}\n{LanguageManager.T("等待数据")}"
                    : $"{instance.Key}\n{snap.Status.ToDisplayText()} {snap.Percent:0.0}%\n{snap.Detail}\n{LanguageManager.TranslateDynamic(snap.Error ?? "")}";
            }));
        }
        ToolTip = LanguageManager.F("{0}\n{1} · {2} · {3}",
            item.Title,
            LanguageManager.T("单击切换下一项"),
            LanguageManager.T("拖动移动"),
            LanguageManager.T("右键菜单"));
    }

    private void OnMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        _down = true;
        _moved = false;
        _downScreen = PointToScreen(e.GetPosition(this));
        _downLeft = Left;
        _downTop = Top;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_down || _locked || e.LeftButton != MouseButtonState.Pressed) return;
        var p = PointToScreen(e.GetPosition(this));
        if (Math.Abs(p.X - _downScreen.X) < 3 && Math.Abs(p.Y - _downScreen.Y) < 3) return;
        _moved = true;
        _down = false;
        try
        {
            DragMove();
        }
        catch
        {
            // 拖拽中断忽略
        }
        _config.Position.X = Left;
        _config.Position.Y = Top;
        SaveConfig();
    }

    private void OnMouseLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (!_down) return;
        _down = false;
        if (_moved || _locked) return;
        RotateNext(animated: true);
    }

    private void BuildContextMenu()
    {
        var menu = new ContextMenu();

        var lockItem = new MenuItem { Header = LanguageManager.T("锁定位置"), IsCheckable = true, IsChecked = _locked };
        lockItem.Click += (_, _) =>
        {
            _locked = lockItem.IsChecked;
            _config.Position.Locked = _locked;
            SaveConfig();
            _log.Info("Ball", _locked ? "悬浮球位置已锁定" : "悬浮球位置已解锁");
        };

        var nextItem = new MenuItem { Header = LanguageManager.T("下一项") };
        nextItem.Click += (_, _) => RotateNext(animated: true);

        var throughItem = new MenuItem { Header = LanguageManager.T("鼠标穿透"), IsCheckable = true, IsChecked = _clickThrough };
        throughItem.Click += (_, _) =>
        {
            SetClickThrough(throughItem.IsChecked);
            _config.Position.ClickThrough = _clickThrough;
            SaveConfig();
            _log.Info("Ball", _clickThrough ? "悬浮球已开启鼠标穿透（可从托盘菜单关闭）" : "悬浮球已关闭鼠标穿透");
        };

        var cleanupItem = new MenuItem { Header = LanguageManager.T("清理失效项") };
        cleanupItem.Click += (_, _) => CleanupInvalid();

        var hideItem = new MenuItem { Header = LanguageManager.T("隐藏悬浮球") };
        hideItem.Click += (_, _) => _app.ShowBall(false);

        menu.Items.Add(lockItem);
        menu.Items.Add(nextItem);
        menu.Items.Add(throughItem);
        menu.Items.Add(cleanupItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(hideItem);
        menu.Opened += (_, _) =>
        {
            lockItem.IsChecked = _locked;
            throughItem.IsChecked = _clickThrough;
            nextItem.IsEnabled = _items.Count > 1;
            cleanupItem.IsEnabled = _items.Any(i => i.State != BallItemState.Valid);
        };
        UiTheme.StyleMenu(menu);
        ContextMenu = menu;
    }

    private void CleanupInvalid()
    {
        var invalid = _items.Where(i => i.State != BallItemState.Valid).Select(i => i.Item).ToHashSet();
        if (invalid.Count == 0) return;
        _config.Items.RemoveAll(i => invalid.Contains(i));
        ResolveItems();
        BuildView(animate: false);
        SaveConfig();
        _log.Info("Ball", $"已清理 {invalid.Count} 个失效条目");
    }

    private void SetClickThrough(bool enabled)
    {
        _clickThrough = enabled;
        ApplyClickThrough();
        _app.UpdateUi();
    }

    public void ToggleClickThrough()
    {
        SetClickThrough(!_clickThrough);
        _config.Position.ClickThrough = _clickThrough;
        SaveConfig();
    }

    public void ToggleLock()
    {
        _locked = !_locked;
        _config.Position.Locked = _locked;
        SaveConfig();
        _app.UpdateUi();
    }

    private void ApplyClickThrough()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var exStyle = GetWindowLong(handle, GWL_EXSTYLE);
        if (_clickThrough) exStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED;
        else exStyle &= ~WS_EX_TRANSPARENT;
        SetWindowLong(handle, GWL_EXSTYLE, exStyle);
    }

    private void SaveConfig()
    {
        _suppressReloadUntil = DateTimeOffset.Now.AddSeconds(1.5);
        try
        {
            _runtime.SaveFloatingBall(_config);
        }
        catch (Exception ex)
        {
            _log.Warn("Ball", $"保存悬浮球配置失败: {ex.Message}");
        }
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}

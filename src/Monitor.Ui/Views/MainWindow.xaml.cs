using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LMonitor.Collectors;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;

namespace LMonitor.Ui.Views;

public partial class MainWindow : Window
{
    private sealed class ServerSection
    {
        public string ServerId = "";
        public required Border Root;
        public required WrapPanel CardPanel;
        public required TextBlock Title;
        public required TextBlock Status;
    }

    private readonly AppRuntime _runtime;
    private readonly LogHub _log;
    private readonly MonitorApp _app;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<InstanceKey, MetricCard> _cards = new();
    private readonly List<GroupMetricCard> _groupCards = new();
    private readonly Dictionary<string, ServerSection> _sections = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<LogEntry> _logEntries = new();
    private readonly DemoFallbackService _demo;
    private int _lastLogCount;
    private int _discoveredGpuCount = -1;
    private bool _logCollapsed;
    private bool _exiting;

    public MainWindow(AppRuntime runtime, LogHub log, MonitorApp app)
    {
        InitializeComponent();
        _runtime = runtime;
        _log = log;
        _app = app;
        _demo = new DemoFallbackService(runtime, log, app.Options.DemoMode);
        _logEntries.AddRange(log.Snapshot());
        _lastLogCount = _logEntries.Count;

        _log.EntryAdded += entry => Dispatcher.BeginInvoke(() =>
        {
            AppendLog(entry);
            while (_logEntries.Count > 1500) _logEntries.RemoveAt(0);
        });
        _runtime.ConfigReloaded += _ => Dispatcher.BeginInvoke(Rebuild);
        _runtime.FloatingBallChanged += _ => Dispatcher.BeginInvoke(UpdateButtons);

        Rebuild();
        AppendPendingLogs();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();

        Closing += OnClosing;
        Closed += (_, _) => UiTheme.Changed -= OnThemeChanged;
        UiTheme.Changed += OnThemeChanged;
        Loaded += (_, _) =>
        {
            Rebuild();
            ContentScroll.ScrollToTop();
        };
        LocationChanged += (_, _) => { };
    }

    public void RefreshNow() => Refresh();

    private void OnThemeChanged()
    {
        try
        {
            UpdateButtons();
            RenderLog();
        }
        catch
        {
            // 主题切换失败不影响刷新
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true;
        Hide();
    }

    public void RequestExit()
    {
        _exiting = true;
        Close();
    }

    private void Rebuild()
    {
        foreach (var card in _cards.Values) card.Detach();
        foreach (var card in _groupCards) card.Detach();
        ServersPanel.Children.Clear();
        _cards.Clear();
        _groupCards.Clear();
        _sections.Clear();

        var instances = VisibleInstances();
        _discoveredGpuCount = instances.Count(i => i.Type == MetricType.Gpu);

        var config = _runtime.Config?.Config;
        var orderedServerIds = new List<string> { "local" };
        if (config != null) orderedServerIds.AddRange(config.Servers.Select(s => s.Id));

        foreach (var serverId in orderedServerIds)
        {
            var serverInstances = instances.Where(i => i.ServerId.Equals(serverId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (serverInstances.Count == 0) continue;

            var configServer = config?.Servers.FirstOrDefault(s => s.Id.Equals(serverId, StringComparison.OrdinalIgnoreCase));
            var title = new TextBlock
            {
                Text = serverId.Equals("local", StringComparison.OrdinalIgnoreCase)
                    ? "本机 (Windows)"
                    : configServer?.Label ?? serverId,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var status = new TextBlock
            {
                Text = "",
                FontSize = 11,
                Foreground = UiTheme.Brush(UiTheme.Muted),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(title, Dock.Left);
            header.Children.Add(title);
            header.Children.Add(status);

            var cardPanel = new WrapPanel();
            // 卡片顺序固定为：GPU → 磁盘 → CPU → 内存。
            // 同一服务器的同类型 GPU/磁盘在 line/bar 模式下合并到一张分组图表；ring/hidden 仍逐实例展示。
            Action<MetricType> addGrouped = type =>
            {
                var group = serverInstances
                    .Where(i => i.Type == type)
                    .OrderBy(SelectorOrder)
                    .ToList();
                if (group.Count == 0) return;
                var modes = group.Select(i => i.DisplayMode).Distinct().ToList();
                var canGroup = modes.Count == 1 && modes[0] is DisplayMode.Line or DisplayMode.Bar;
                if (canGroup)
                {
                    var card = new GroupMetricCard(type, group) { Margin = new Thickness(0, 0, 10, 10) };
                    cardPanel.Children.Add(card);
                    _groupCards.Add(card);
                    return;
                }
                foreach (var inst in group) AddMetricCard(cardPanel, inst);
            };

            addGrouped(MetricType.Gpu);
            addGrouped(MetricType.Disk);
            foreach (var inst in serverInstances.Where(i => i.Type == MetricType.Cpu).OrderBy(SelectorOrder))
                AddMetricCard(cardPanel, inst);
            foreach (var inst in serverInstances.Where(i => i.Type == MetricType.Mem).OrderBy(SelectorOrder))
                AddMetricCard(cardPanel, inst);
            foreach (var inst in serverInstances.Where(i => i.Type is not (MetricType.Gpu or MetricType.Disk or MetricType.Cpu or MetricType.Mem)))
                AddMetricCard(cardPanel, inst);

            var content = new StackPanel();
            content.Children.Add(header);
            content.Children.Add(cardPanel);
            var border = new Border
            {
                Style = (Style)FindResource("SectionBorder"),
                Child = content,
            };

            ServersPanel.Children.Add(border);
            _sections[serverId] = new ServerSection
            {
                ServerId = serverId,
                Root = border,
                CardPanel = cardPanel,
                Title = title,
                Status = status,
            };
        }

        UpdateButtons();
        Refresh();
    }

    private void AddMetricCard(WrapPanel panel, MetricInstance inst)
    {
        var card = new MetricCard(inst) { Margin = new Thickness(0, 0, 10, 10) };
        panel.Children.Add(card);
        _cards[inst.Key] = card;
    }

    private static int TypeOrder(MetricType type) => type switch
    {
        MetricType.Cpu => 0,
        MetricType.Mem => 1,
        MetricType.Gpu => 2,
        MetricType.Disk => 3,
        _ => 4,
    };

    private static int SelectorOrder(MetricInstance inst) =>
        int.TryParse(inst.Selector, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private List<MetricInstance> VisibleInstances()
    {
        var visible = _runtime.Instances.Where(i => i.DisplayMode != DisplayMode.Hidden).ToList();
        // 显示全部 GPU（gpuIndices 为空）时，把采集发现但未配置的 GPU 也展示出来（历史已存在，无需重新采集）
        foreach (var group in _runtime.Instances.Where(i => i.Type == MetricType.Gpu).GroupBy(i => i.ServerId))
        {
            var template = group.First();
            if (template.GpuIndices.Count > 0) continue;
            foreach (var key in _runtime.Snapshots.Histories.Keys.Where(k => k.Type == MetricType.Gpu &&
                                                                              k.ServerId.Equals(group.Key, StringComparison.OrdinalIgnoreCase)))
            {
                if (visible.Any(v => v.Key == key)) continue;
                visible.Add(template.ForRequest(MetricType.Gpu, key.Selector).WithDisplayMode(template.DisplayMode));
            }
        }
        return visible;
    }

    private void Refresh()
    {
        if (!IsVisible) return;
        try
        {
            var now = DateTimeOffset.Now;
            _demo.Tick(now);

            var visible = VisibleInstances();
            if (visible.Count(i => i.Type == MetricType.Gpu) != _discoveredGpuCount)
            {
                Rebuild();
                return;
            }

            var ok = 0;
            var errors = 0;
            var blocked = 0;
            var unsupported = 0;
            foreach (var inst in visible)
            {
                var latest = _runtime.Snapshots.Latest(inst.Key);
                switch (latest?.Status)
                {
                    case MetricStatus.Ok: ok++; break;
                    case MetricStatus.Error: errors++; break;
                    case MetricStatus.Blocked: blocked++; break;
                    case MetricStatus.Unsupported: unsupported++; break;
                }
            }

            foreach (var pair in _cards)
            {
                var inst = visible.FirstOrDefault(i => i.Key == pair.Key);
                if (inst == null) continue;
                var current = pair.Value.Instance;
                if (current.Key != inst.Key || current.DisplayMode != inst.DisplayMode ||
                    current.Measure != inst.Measure || current.DisplayName != inst.DisplayName)
                {
                    pair.Value.Bind(inst);
                }
                var history = _runtime.Snapshots.TryGet(pair.Key, out var h) ? h : null;
                pair.Value.Update(history?.Latest, history?.Points ?? Array.Empty<MetricSnapshot>(), now);
            }
            foreach (var card in _groupCards) card.Update(_runtime.Snapshots, now);

            foreach (var section in _sections.Values)
            {
                var (text, tooltip) = BuildServerStatus(section.ServerId, now);
                section.Status.Text = text;
                section.Status.ToolTip = tooltip;
            }

            var diagErrors = _runtime.Diagnostics.Count(d => d.Level == DiagnosticLevel.Error);
            var diagWarnings = _runtime.Diagnostics.Count(d => d.Level == DiagnosticLevel.Warning);
            var paused = _runtime.Scheduler?.Paused == true ? " · 已暂停" : "";
            SummaryText.Text = $"正常 {ok} · 错误 {errors} · 阻塞 {blocked} · 不支持 {unsupported}" +
                               (diagErrors + diagWarnings > 0 ? $" · 配置告警 {diagErrors + diagWarnings}" : "") + paused;

            var demoActive = _demo.Active;
            DemoBanner.Visibility = demoActive ? Visibility.Visible : Visibility.Collapsed;
            if (demoActive)
            {
                var forced = _demo.Forced || _runtime.Config?.Config.App?.DemoMode == true;
                DemoBannerText.Text = forced
                    ? "演示模式：正在使用生成数据（app.demoMode / --demo），不会连接真实服务器"
                    : "无真实数据，已自动回退为演示数据（配置不可达或首次启动）";
            }

            UpdateButtons();
            AppendPendingLogs();
        }
        catch (Exception ex)
        {
            _log.Error("Ui", $"刷新界面失败: {ex.Message}");
        }
    }

    private (string Text, string ToolTip) BuildServerStatus(string serverId, DateTimeOffset now)
    {
        if (serverId.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            var local = _runtime.Local;
            var text = local == null ? "本机" : $"本机 · {local.ModeDescription}";
            var tooltip = local == null
                ? "本地采集器未初始化"
                : $"采集模式: {local.ModeDescription}\n管理员权限: {local.IsElevated}\nLibreHardwareMonitor: {(local.LhmAvailable ? "可用" : "不可用（降级到 PerformanceCounter + DriveInfo）")}";
            return (text, tooltip);
        }

        var config = _runtime.Config?.Config.Servers.FirstOrDefault(s => s.Id.Equals(serverId, StringComparison.OrdinalIgnoreCase));
        if (config == null) return ("", "");
        var state = _runtime.Scheduler?.GetHostState(serverId);
        var parts = new List<string>
        {
            $"{config.User}@{config.Host}:{config.Port ?? 22}",
        };
        var detail = new List<string>
        {
            $"服务器: {config.Id}",
            $"SSH: {config.User}@{config.Host}:{config.Port ?? 22}",
            $"认证: {config.Auth?.Mode ?? "key"}",
        };

        var agent = _runtime.Agents?.GetStatus(serverId);
        if (agent == null)
        {
            parts.Add(config.Agent?.Enabled == true ? "Agent: 等待启用" : "Agent: -");
            detail.Add("Agent: 未初始化");
        }
        else
        {
            var agentText = agent.State switch
            {
                AgentState.Active => $"Agent: 已连接{(agent.LastHeartbeat.HasValue ? $" ({FormatAge(now - agent.LastHeartbeat.Value)}前心跳)" : "")}",
                AgentState.DeployFailed => $"Agent: DeployFailed: {agent.Detail}",
                AgentState.Deploying => "Agent: 部署中…",
                AgentState.Pending => "Agent: 等待部署",
                AgentState.Stopped => "Agent: 未连接",
                _ => "Agent: -",
            };
            parts.Add(agentText);
            detail.Add($"Agent 状态: {agent.State}");
            detail.Add($"Agent 详情: {agent.Detail}");
            if (agent.Endpoint is { Length: > 0 }) detail.Add($"Agent 连接目标: {agent.Endpoint}");
            if (agent.BinaryPath is { Length: > 0 }) detail.Add($"Agent 二进制: {agent.BinaryPath}");
            if (agent.RemotePath is { Length: > 0 }) detail.Add($"Agent 远端路径: {agent.RemotePath}");
            if (agent.LastHeartbeat is { } hb) detail.Add($"最后心跳: {hb:HH:mm:ss}");
        }

        if (state?.LastError is { Length: > 0 } err)
        {
            parts.Add($"错误: {Truncate(err, 80)}");
            detail.Add($"最后错误: {err}");
        }
        if (state?.LastSuccessUtc is { } last)
        {
            parts.Add($"SSH 上次成功 {FormatAge(now - last)}前");
            detail.Add($"SSH 上次成功: {last:HH:mm:ss}（{FormatAge(now - last)}前）");
        }
        else if (!string.IsNullOrEmpty(state?.LastError))
        {
            parts.Add("SSH 尚未成功");
        }
        if (state != null)
        {
            detail.Add($"连续失败: {state.ConsecutiveFailures}");
            detail.Add($"下次允许重试: {state.NextAllowedUtc:HH:mm:ss}");
        }
        return (string.Join(" · ", parts), string.Join("\n", detail));
    }

    private static string FormatAge(TimeSpan age)
    {
        if (age.TotalSeconds < 2) return "刚刚";
        if (age.TotalSeconds < 60) return $"{age.TotalSeconds:0}s";
        if (age.TotalMinutes < 60) return $"{age.TotalMinutes:0}m";
        return $"{age.TotalHours:0.0}h";
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private void AppendPendingLogs()
    {
        if (_logEntries.Count <= _lastLogCount) return;
        for (var i = _lastLogCount; i < _logEntries.Count; i++) AppendLog(_logEntries[i], addToList: false);
        _lastLogCount = _logEntries.Count;
    }

    private void AppendLog(LogEntry entry, bool addToList = true)
    {
        if (addToList)
        {
            _logEntries.Add(entry);
            _lastLogCount = _logEntries.Count;
        }
        if (!_logCollapsed)
        {
            if (WarnOnlyCheck.IsChecked == true && entry.Level < LogLevel.Warn) return;
            var text = entry.Format();
            LogList.Items.Add(new TextBlock
            {
                Text = text,
                Foreground = UiTheme.Brush(LogColor(entry.Level)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = text,
            });
            while (LogList.Items.Count > 500) LogList.Items.RemoveAt(0);
            if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
        }
    }

    private static Color LogColor(LogLevel level) => level switch
    {
        LogLevel.Error => UiTheme.Red,
        LogLevel.Warn => UiTheme.Yellow,
        LogLevel.Info => UiTheme.Text,
        _ => UiTheme.Muted,
    };

    private void RenderLog()
    {
        LogList.Items.Clear();
        foreach (var entry in _logEntries)
        {
            if (WarnOnlyCheck.IsChecked == true && entry.Level < LogLevel.Warn) continue;
            var text = entry.Format();
            LogList.Items.Add(new TextBlock
            {
                Text = text,
                Foreground = UiTheme.Brush(LogColor(entry.Level)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = text,
            });
        }
        while (LogList.Items.Count > 500) LogList.Items.RemoveAt(0);
    }

    private void OnLogFilterChanged(object sender, RoutedEventArgs e) => RenderLog();

    private void OnLogClear(object sender, RoutedEventArgs e)
    {
        LogList.Items.Clear();
        _logEntries.Clear();
        _lastLogCount = 0;
    }

    private void OnLogCollapse(object sender, RoutedEventArgs e)
    {
        _logCollapsed = !_logCollapsed;
        LogPanel.Height = _logCollapsed ? 34 : 180;
        ContentScroll.Padding = new Thickness(10, 10, 10, _logCollapsed ? 44 : 190);
        LogList.Visibility = _logCollapsed ? Visibility.Collapsed : Visibility.Visible;
        LogCollapseButton.Content = _logCollapsed ? "展开日志" : "折叠日志";
    }

    private void OnPauseClick(object sender, RoutedEventArgs e)
    {
        _app.TogglePause();
        UpdateButtons();
    }

    private void OnConfigClick(object sender, RoutedEventArgs e) => _app.OpenConfigEditor(this);

    private void OnBallClick(object sender, RoutedEventArgs e) => _app.ToggleBall();

    private void OnThemeClick(object sender, RoutedEventArgs e) => _app.ToggleTheme();

    private void OnExitClick(object sender, RoutedEventArgs e) => _app.ExitApp();

    private void UpdateButtons()
    {
        var paused = _runtime.Scheduler?.Paused == true;
        PauseButton.Content = paused ? "继续监控" : "暂停监控";
        BallButton.Content = _app.IsBallVisible ? "隐藏悬浮球" : "显示悬浮球";
        ThemeButton.Content = UiTheme.Mode == UiThemeMode.Dark ? "浅色主题" : "深色主题";
    }
}

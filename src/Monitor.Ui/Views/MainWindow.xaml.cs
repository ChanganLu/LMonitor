using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LMonitor.Collectors;
using LMonitor.Core.Config;
using LMonitor.Core.Localization;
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
    private bool _syncingLanguage;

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
        LanguageManager.Changed += OnLanguageManagerChanged;
        SyncLanguageBox();

        Rebuild();
        AppendPendingLogs();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();

        Closing += OnClosing;
        Closed += (_, _) =>
        {
            UiTheme.Changed -= OnThemeChanged;
            LanguageManager.Changed -= OnLanguageManagerChanged;
        };
        UiTheme.Changed += OnThemeChanged;
        Loaded += (_, _) =>
        {
            UiLanguage.Apply(this);
            Rebuild();
            SyncLanguageBox();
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

    private void OnLanguageManagerChanged() => Dispatcher.BeginInvoke(ApplyLanguage);

    private void ApplyLanguage()
    {
        SyncLanguageBox();
        UiLanguage.Apply(this);
        Rebuild();
        RenderLog();
    }

    private void SyncLanguageBox()
    {
        if (LanguageBox == null) return;
        _syncingLanguage = true;
        LanguageBox.SelectedIndex = LanguageManager.IsEnglish ? 1 : 0;
        _syncingLanguage = false;
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLanguage) return;
        var language = LanguageBox.SelectedIndex == 1 ? LanguageManager.English : LanguageManager.Chinese;
        if (language == LanguageManager.Language) return;
        LanguageManager.SetLanguage(language);
        var config = _runtime.Config?.Config;
        if (config == null) return;
        config.App ??= new AppSettings();
        config.App.Language = language;
        try
        {
            _runtime.SaveConfig(config);
        }
        catch (Exception ex)
        {
            _log.Warn("Ui", $"保存语言设置失败: {ex.Message}");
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
                    ? LanguageManager.T("本机 (Windows)")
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
            var paused = _runtime.Scheduler?.Paused == true ? LanguageManager.T(" · 已暂停") : "";
            SummaryText.Text = LanguageManager.F("正常 {0} · 错误 {1} · 阻塞 {2} · 不支持 {3}",
                                   ok, errors, blocked, unsupported) +
                               (diagErrors + diagWarnings > 0
                                   ? LanguageManager.F(" · 配置告警 {0}", diagErrors + diagWarnings)
                                   : "") + paused;

            var demoActive = _demo.Active;
            DemoBanner.Visibility = demoActive ? Visibility.Visible : Visibility.Collapsed;
            if (demoActive)
            {
                var forced = _demo.Forced || _runtime.Config?.Config.App?.DemoMode == true;
                DemoBannerText.Text = forced
                    ? LanguageManager.T("演示模式：正在使用生成数据（app.demoMode / --demo），不会连接真实服务器")
                    : LanguageManager.T("无真实数据，已自动回退为演示数据（配置不可达或首次启动）");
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
            var text = local == null
                ? LanguageManager.T("本机")
                : LanguageManager.F("本机 · {0}", LanguageManager.T(local.ModeDescription));
            var health = local == null
                ? LanguageManager.T("本地采集器未初始化")
                : LanguageManager.F("采集模式: {0}\n管理员权限: {1}\nLibreHardwareMonitor: {2}",
                    LanguageManager.T(local.ModeDescription),
                    local.IsElevated,
                    local.LhmAvailable
                        ? LanguageManager.T("可用")
                        : LanguageManager.T("不可用（降级到 PerformanceCounter + DriveInfo）"));
            return (text, health);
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
            LanguageManager.F("服务器: {0}", config.Id),
            LanguageManager.F("SSH: {0}@{1}:{2}", config.User, config.Host, config.Port ?? 22),
            LanguageManager.F("认证: {0}", config.Auth?.Mode ?? "key"),
        };

        var agent = _runtime.Agents?.GetStatus(serverId);
        if (agent == null)
        {
            parts.Add(config.Agent?.Enabled == true
                ? LanguageManager.T("Agent: 等待启用")
                : "Agent: -");
            detail.Add(LanguageManager.T("Agent: 未初始化"));
        }
        else
        {
            var heartbeatSuffix = "";
            if (agent.LastHeartbeat.HasValue)
            {
                var age = now - agent.LastHeartbeat.Value;
                heartbeatSuffix = age.TotalSeconds < 2
                    ? LanguageManager.T(" (刚刚有心跳)")
                    : LanguageManager.F(" ({0}前心跳)", FormatAge(age));
            }
            var agentText = agent.State switch
            {
                AgentState.Active => LanguageManager.F("Agent: 已连接{0}", heartbeatSuffix),
                AgentState.DeployFailed => LanguageManager.F("Agent: DeployFailed: {0}", agent.Detail),
                AgentState.Deploying => LanguageManager.T("Agent: 部署中…"),
                AgentState.Pending => LanguageManager.T("Agent: 等待部署"),
                AgentState.Stopped => LanguageManager.T("Agent: 未连接"),
                _ => "Agent: -",
            };
            parts.Add(agentText);
            detail.Add(LanguageManager.F("Agent 状态: {0}", agent.State));
            detail.Add(LanguageManager.F("Agent 详情: {0}", agent.Detail));
            if (agent.Endpoint is { Length: > 0 }) detail.Add(LanguageManager.F("Agent 连接目标: {0}", agent.Endpoint));
            if (agent.BinaryPath is { Length: > 0 }) detail.Add(LanguageManager.F("Agent 二进制: {0}", agent.BinaryPath));
            if (agent.RemotePath is { Length: > 0 }) detail.Add(LanguageManager.F("Agent 远端路径: {0}", agent.RemotePath));
            if (agent.LastHeartbeat is { } hb) detail.Add(LanguageManager.F("最后心跳: {0}", hb.ToString("HH:mm:ss")));
        }

        if (state?.LastError is { Length: > 0 } err)
        {
            parts.Add(LanguageManager.F("错误: {0}", Truncate(LanguageManager.TranslateDynamic(err), 80)));
            detail.Add(LanguageManager.F("最后错误: {0}", LanguageManager.TranslateDynamic(err)));
        }
        if (state?.LastSuccessUtc is { } last)
        {
            var age = now - last;
            parts.Add(age.TotalSeconds < 2
                ? LanguageManager.T("SSH 刚刚成功")
                : LanguageManager.F("SSH 上次成功 {0}前", FormatAge(age)));
            detail.Add(LanguageManager.F("SSH 上次成功: {0}（{1}前）", last.ToString("HH:mm:ss"), FormatAge(age)));
        }
        else if (!string.IsNullOrEmpty(state?.LastError))
        {
            parts.Add(LanguageManager.T("SSH 尚未成功"));
        }
        if (state != null)
        {
            detail.Add(LanguageManager.F("连续失败: {0}", state.ConsecutiveFailures));
            detail.Add(LanguageManager.F("下次允许重试: {0}", state.NextAllowedUtc.ToString("HH:mm:ss")));
        }
        return (string.Join(" · ", parts), string.Join("\n", detail));
    }

    private static string FormatAge(TimeSpan age)
    {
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
            var text = LanguageManager.TranslateLog(entry.Format());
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
            var text = LanguageManager.TranslateLog(entry.Format());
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
        LogCollapseButton.Content = _logCollapsed
            ? LanguageManager.T("展开日志")
            : LanguageManager.T("折叠日志");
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
        PauseButton.Content = LanguageManager.T(paused ? "继续监控" : "暂停监控");
        BallButton.Content = LanguageManager.T(_app.IsBallVisible ? "隐藏悬浮球" : "显示悬浮球");
        ThemeButton.Content = LanguageManager.T(UiTheme.Mode == UiThemeMode.Dark ? "浅色主题" : "深色主题");
    }
}

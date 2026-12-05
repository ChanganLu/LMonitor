using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LMonitor.Collectors;
using LMonitor.Core.Config;
using LMonitor.Core.Floating;
using LMonitor.Core.Localization;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;

namespace LMonitor.Ui.Views;

public partial class ConfigEditorWindow : Window
{
    private readonly AppRuntime _runtime;
    private readonly LogHub _log;
    private MonitorConfig _draft = new();
    private FloatingBallConfig _ballDraft = new();
    private readonly List<ServerItem> _serverItems = new();
    private ServerConfig? _currentServer;
    private bool _saved;
    private bool _syncing;

    private readonly List<MetricEditor> _localEditors = new();
    private readonly List<MetricEditor> _serverEditors = new();
    private readonly List<BallItemEditor> _ballEditors = new();
    private CheckBox _localEnabled = new();

    private TextBox _idBox = new();
    private TextBox _labelBox = new();
    private TextBox _hostBox = new();
    private TextBox _userBox = new();
    private TextBox _portBox = new();
    private TextBox _keyPathBox = new();
    private TextBox _agentPathBox = new();
    private TextBox _agentHeartbeatBox = new();
    private TextBox _agentBinaryBox = new();
    private ComboBox _authModeBox = new();
    private ComboBox _agentConnectBox = new();
    private ComboBox _agentTransportBox = new();
    private CheckBox _serverEnabled = new();
    private CheckBox _agentEnabled = new();

    private CheckBox _ballEnabled = new();
    private TextBox _ballX = new();
    private TextBox _ballY = new();
    private TextBox _ballWidth = new();
    private CheckBox _ballLocked = new();
    private CheckBox _ballThrough = new();
    private TextBox _ballInterval = new();
    private ComboBox _ballMode = new();
    private CheckBox _ballPause = new();

    private TextBox _sshConnectTimeout = new();
    private TextBox _sshCommandTimeout = new();
    private CheckBox _sshBatch = new();
    private CheckBox _sshControlMaster = new();

    private TextBox _appHistoryPoints = new();
    private TextBox _appHubPort = new();
    private TextBox _appAgentBinary = new();
    private CheckBox _appDemo = new();
    private CheckBox _appAutoDemo = new();
    private CheckBox _appStartup = new();
    private CheckBox _appShowBall = new();
    private ComboBox _appTheme = new();
    private ComboBox _appLanguage = new();

    public ConfigEditorWindow(AppRuntime runtime, LogHub log)
    {
        InitializeComponent();
        _runtime = runtime;
        _log = log;
        PathText.Text = runtime.Store.ConfigPath + "    ·    " + runtime.Store.FloatingBallPath;

        var loaded = runtime.Config;
        _draft = CloneConfig(loaded?.Config ?? DefaultConfigFactory.CreateConfig());
        _ballDraft = CloneBall(runtime.FloatingBall ?? DefaultConfigFactory.CreateFloatingBall());

        BuildLocalForm();
        RebuildServerList();
        if (_serverItems.Count > 0)
        {
            ServerList.SelectedIndex = 0;
        }
        BuildBallForm();
        BuildAppForm();
        UpdatePreview();
        StatusText.Text = LanguageManager.T("修改后点击“保存并热重载”。");
        Loaded += (_, _) => UiLanguage.Apply(this);
        LanguageManager.Changed += OnLanguageManagerChanged;
        Closed += (_, _) =>
        {
            LanguageManager.Changed -= OnLanguageManagerChanged;
            RevertLanguageIfNeeded();
        };
    }

    private void RevertLanguageIfNeeded()
    {
        if (_saved) return;
        var persisted = _runtime.Config?.Config.App?.Language;
        if (!string.IsNullOrWhiteSpace(persisted)) LanguageManager.SetLanguage(persisted);
    }

    private void OnLanguageManagerChanged() => Dispatcher.BeginInvoke(ApplyLanguage);

    private void ApplyLanguage()
    {
        if (!IsLoaded) return;
        CollectAll();
        var selectedId = _currentServer?.Id;
        UiLanguage.Apply(this);
        BuildLocalForm();
        RebuildServerList();
        if (selectedId != null)
        {
            var index = _serverItems.FindIndex(i => i.Config.Id == selectedId);
            if (index >= 0) ServerList.SelectedIndex = index;
        }
        BuildBallForm();
        BuildAppForm();
        UpdatePreview();
    }

    private static MonitorConfig CloneConfig(MonitorConfig config) =>
        JsonSerializer.Deserialize<MonitorConfig>(JsonSerializer.Serialize(config, ConfigJson.Options), ConfigJson.Options) ?? new MonitorConfig();

    private static FloatingBallConfig CloneBall(FloatingBallConfig config) =>
        JsonSerializer.Deserialize<FloatingBallConfig>(JsonSerializer.Serialize(config, ConfigJson.Options), ConfigJson.Options) ?? FloatingBallConfig.CreateDefault();

    private sealed class ServerItem
    {
        public required ServerConfig Config { get; init; }
        public override string ToString() =>
            $"{Config.Id}   ·   {Config.Host}" + (Config.Enabled ? "" : "  " + LanguageManager.T("禁用"));
    }

    // ---------------- 通用控件 ----------------

    private static TextBlock Label(string text) => new()
    {
        Text = LanguageManager.T(text),
        FontSize = 11,
        Foreground = UiTheme.Brush(UiTheme.Muted),
        Margin = new Thickness(0, 8, 0, 3),
    };

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = LanguageManager.T(text),
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 14, 0, 6),
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = LanguageManager.T(text),
        FontSize = 10.5,
        Foreground = UiTheme.Brush(UiTheme.Muted),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 6),
    };

    private static TextBox Box(string text, double width = 0)
    {
        var box = new TextBox { Text = text };
        if (width > 0) box.Width = width;
        return box;
    }

    private static CheckBox Check(string label, bool value) => new()
    {
        Content = LanguageManager.T(label),
        IsChecked = value,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 6, 16, 0),
    };

    private static ComboBox Combo(string[] items, string? selected) => new()
    {
        ItemsSource = items,
        SelectedItem = selected,
        MinWidth = 130,
        Height = 26,
    };

    private static StackPanel Field(string label, FrameworkElement editor)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 16, 4) };
        panel.Children.Add(Label(label));
        panel.Children.Add(editor);
        return panel;
    }

    private static WrapPanel Row(params UIElement[] items)
    {
        var panel = new WrapPanel();
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    private static WrapPanel Wrap(params UIElement[] items)
    {
        var panel = new WrapPanel();
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    // ---------------- 本地 ----------------

    private void BuildLocalForm()
    {
        LocalPanel.Children.Clear();
        LocalPanel.Children.Add(SectionTitle("本地计算机"));
        _localEnabled = Check("启用本地采集", _draft.Local?.Enabled ?? true);
        LocalPanel.Children.Add(_localEnabled);
        LocalPanel.Children.Add(Hint("本地 GPU 的 gpuIndices 同样是显示过滤器：采集全部 GPU，主窗口只渲染指定索引。"));

        LocalPanel.Children.Add(SectionTitle("指标（enabled / displayMode / interval 三独立语义）"));
        var panel = new StackPanel();
        _localEditors.Clear();
        foreach (var metric in _draft.Local?.Metrics ?? new List<MetricConfig>())
        {
            var editor = new MetricEditor(metric, e =>
            {
                _draft.Local!.Metrics.Remove(e.Model);
                BuildLocalForm();
            });
            _localEditors.Add(editor);
            panel.Children.Add(editor);
        }
        LocalPanel.Children.Add(panel);
        LocalPanel.Children.Add(new Button
        {
            Content = LanguageManager.T("添加本地指标"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
        });
        ((Button)LocalPanel.Children[^1]).Click += (_, _) =>
        {
            CommitLocalForm();
            _draft.Local ??= new LocalConfig();
            _draft.Local.Metrics.Add(new MetricConfig
            {
                Type = "cpu",
                Enabled = true,
                Interval = 5,
                DisplayMode = "line",
            });
            BuildLocalForm();
        };
    }

    private void CommitLocalForm()
    {
        _draft.Local ??= new LocalConfig();
        _draft.Local.Enabled = _localEnabled.IsChecked == true;
        foreach (var editor in _localEditors) editor.WriteBack();
        _draft.Local.Metrics = _localEditors.Select(e => e.Model).ToList();
    }

    // ---------------- 服务器 ----------------

    private void RebuildServerList()
    {
        _syncing = true;
        _serverItems.Clear();
        foreach (var server in _draft.Servers)
        {
            _serverItems.Add(new ServerItem { Config = server });
        }
        ServerList.ItemsSource = null;
        ServerList.ItemsSource = _serverItems;
        ServerList.DisplayMemberPath = null;
        _syncing = false;
        _currentServer = null;
        if (_serverItems.Count > 0)
        {
            ServerList.SelectedIndex = 0;
        }
        else
        {
            ServerPanel.Children.Clear();
            ServerPanel.Children.Add(Hint("暂无服务器，点击“新增服务器”。"));
        }
    }

    private void OnServerSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (ServerList.SelectedItem is not ServerItem item) return;
        CommitServerForm();
        _currentServer = item.Config;
        BuildServerForm(item.Config);
    }

    private void BuildServerForm(ServerConfig server)
    {
        ServerPanel.Children.Clear();
        ServerPanel.Children.Add(SectionTitle("基本"));
        var basic = new WrapPanel();
        _idBox = Box(server.Id, 160);
        _labelBox = Box(server.Label ?? "", 200);
        _hostBox = Box(server.Host, 200);
        _userBox = Box(server.User ?? "", 130);
        _portBox = Box((server.Port ?? 22).ToString(CultureInfo.InvariantCulture), 70);
        _serverEnabled = Check("启用（false 时级联禁用其下所有指标）", server.Enabled);
        basic.Children.Add(Field("服务器 id", _idBox));
        basic.Children.Add(Field("显示名（可选）", _labelBox));
        basic.Children.Add(Field("主机 / SSH 别名", _hostBox));
        basic.Children.Add(Field("用户名", _userBox));
        basic.Children.Add(Field("端口", _portBox));
        ServerPanel.Children.Add(basic);
        ServerPanel.Children.Add(_serverEnabled);

        ServerPanel.Children.Add(SectionTitle("认证（禁止明文密码）"));
        var auth = new WrapPanel();
        _authModeBox = Combo(new[] { "key", "prompt", "dpapi" }, server.Auth?.Mode ?? "key");
        _keyPathBox = Box(server.Auth?.KeyPath ?? "", 300);
        auth.Children.Add(Field("模式", _authModeBox));
        auth.Children.Add(Field("私钥路径（key 模式）", _keyPathBox));
        ServerPanel.Children.Add(auth);
        ServerPanel.Children.Add(Hint("prompt：启动时用 PasswordBox 询问一次，仅内存持有；dpapi：从 %LOCALAPPDATA%\\LMonitor\\credentials 读取。"));

        ServerPanel.Children.Add(SectionTitle("Agent（interval < 10s 的指标强制要求）"));
        _agentEnabled = Check("启用 Agent", server.Agent?.Enabled ?? false);
        _agentPathBox = Box(server.Agent?.Path ?? "~/.monitor-agent", 240);
        _agentHeartbeatBox = Box((server.Agent?.HeartbeatTimeoutSeconds ?? 30).ToString(CultureInfo.InvariantCulture), 70);
        _agentTransportBox = Combo(new[] { "grpc" }, server.Agent?.Transport ?? "grpc");
        _agentConnectBox = Combo(new[] { "auto", "direct", "tunnel" }, server.Agent?.Connect ?? "auto");
        _agentBinaryBox = Box(server.Agent?.BinaryPath ?? "", 240);
        var agentRow = new WrapPanel();
        agentRow.Children.Add(Field("部署路径", _agentPathBox));
        agentRow.Children.Add(Field("心跳超时(秒)", _agentHeartbeatBox));
        agentRow.Children.Add(Field("传输", _agentTransportBox));
        agentRow.Children.Add(Field("连接方式", _agentConnectBox));
        agentRow.Children.Add(Field("二进制覆盖路径", _agentBinaryBox));
        ServerPanel.Children.Add(agentRow);
        ServerPanel.Children.Add(_agentEnabled);
        ServerPanel.Children.Add(Hint("部署失败（不可写 / noexec / 网络不可达）时：interval >= 10s 的指标回落 SSH，interval < 10s 的指标 Blocked。"));

        ServerPanel.Children.Add(SectionTitle("指标"));
        var metricsPanel = new StackPanel();
        _serverEditors.Clear();
        foreach (var metric in server.Metrics)
        {
            var editor = new MetricEditor(metric, e =>
            {
                _currentServer!.Metrics.Remove(e.Model);
                BuildServerForm(_currentServer);
            });
            _serverEditors.Add(editor);
            metricsPanel.Children.Add(editor);
        }
        ServerPanel.Children.Add(metricsPanel);
        var addMetric = new Button { Content = LanguageManager.T("添加指标"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        addMetric.Click += (_, _) =>
        {
            CommitServerForm();
            _currentServer!.Metrics.Add(new MetricConfig { Type = "cpu", Enabled = true, Interval = 10, DisplayMode = "line" });
            BuildServerForm(_currentServer);
        };
        ServerPanel.Children.Add(addMetric);

        var testButton = new Button
        {
            Content = LanguageManager.T("测试连接（echo ok + nvidia-smi -L）"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 6, 14),
        };
        testButton.Click += OnTestConnection;
        var deployButton = new Button { Content = LanguageManager.T("部署 / 升级 Agent"), Margin = new Thickness(0, 8, 6, 14) };
        deployButton.Click += OnDeployAgent;
        var uninstallButton = new Button { Content = LanguageManager.T("卸载 Agent"), Margin = new Thickness(0, 8, 6, 14) };
        uninstallButton.Click += OnUninstallAgent;
        var agentButtons = new WrapPanel();
        agentButtons.Children.Add(testButton);
        agentButtons.Children.Add(deployButton);
        agentButtons.Children.Add(uninstallButton);
        ServerPanel.Children.Add(agentButtons);
    }

    private void CommitServerForm()
    {
        if (_currentServer == null) return;
        _currentServer.Id = _idBox.Text.Trim();
        _currentServer.Label = string.IsNullOrWhiteSpace(_labelBox.Text) ? null : _labelBox.Text.Trim();
        _currentServer.Host = _hostBox.Text.Trim();
        _currentServer.User = string.IsNullOrWhiteSpace(_userBox.Text) ? null : _userBox.Text.Trim();
        _currentServer.Port = int.TryParse(_portBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ? port : 22;
        _currentServer.Enabled = _serverEnabled.IsChecked == true;

        _currentServer.Auth ??= new AuthConfig();
        _currentServer.Auth.Mode = _authModeBox.SelectedItem as string ?? "key";
        _currentServer.Auth.KeyPath = string.IsNullOrWhiteSpace(_keyPathBox.Text) ? null : _keyPathBox.Text.Trim();

        _currentServer.Agent ??= new AgentConfig();
        _currentServer.Agent.Enabled = _agentEnabled.IsChecked == true;
        _currentServer.Agent.Path = string.IsNullOrWhiteSpace(_agentPathBox.Text) ? null : _agentPathBox.Text.Trim();
        _currentServer.Agent.HeartbeatTimeoutSeconds = int.TryParse(_agentHeartbeatBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hb) ? hb : 30;
        _currentServer.Agent.Transport = _agentTransportBox.SelectedItem as string ?? "grpc";
        _currentServer.Agent.Connect = _agentConnectBox.SelectedItem as string ?? "auto";
        _currentServer.Agent.BinaryPath = string.IsNullOrWhiteSpace(_agentBinaryBox.Text) ? null : _agentBinaryBox.Text.Trim();

        foreach (var editor in _serverEditors) editor.WriteBack();
        _currentServer.Metrics = _serverEditors.Select(e => e.Model).ToList();
        ServerList.Items.Refresh();
    }

    private void OnAddServer(object sender, RoutedEventArgs e)
    {
        CommitServerForm();
        var server = new ServerConfig
        {
            Id = $"server-{_draft.Servers.Count + 1}",
            Host = "",
            User = "monitor",
            Port = 22,
            Enabled = true,
            Auth = new AuthConfig { Mode = "key" },
            Agent = new AgentConfig { Enabled = false, Path = "~/.monitor-agent", Transport = "grpc", Connect = "auto" },
            Metrics = new List<MetricConfig>
            {
                new() { Type = "cpu", Enabled = true, Interval = 10, DisplayMode = "line" },
                new() { Type = "mem", Enabled = true, Interval = 10, DisplayMode = "line" },
                new() { Type = "disk", Enabled = true, Interval = 60, DisplayMode = "ring", Paths = new List<string> { "/" } },
            },
        };
        _draft.Servers.Add(server);
        RebuildServerList();
        ServerList.SelectedIndex = _serverItems.Count - 1;
    }

    private void OnDeleteServer(object sender, RoutedEventArgs e)
    {
        if (ServerList.SelectedItem is not ServerItem item) return;
        if (MessageBox.Show(LanguageManager.F("删除服务器 '{0}'？", item.Config.Id), LanguageManager.T("确认"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        CommitServerForm();
        _draft.Servers.Remove(item.Config);
        RebuildServerList();
    }

    private async void OnTestConnection(object sender, RoutedEventArgs e)
    {
        if (_currentServer == null)
        {
            MessageBox.Show(LanguageManager.T("请先选择服务器"), LanguageManager.T("测试连接"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        CommitServerForm();
        var server = JsonSerializer.Deserialize<ServerConfig>(JsonSerializer.Serialize(_currentServer, ConfigJson.Options), ConfigJson.Options)!;
        var entry = SshConfigResolver.Resolve(server.Host);
        if (entry != null)
        {
            server.Host = entry.HostName;
            server.User ??= entry.User;
            server.Port ??= entry.Port;
            server.Auth ??= new AuthConfig();
            server.Auth.KeyPath ??= entry.IdentityFile;
        }
        if ((server.Auth?.Mode ?? "key") == "key" && string.IsNullOrWhiteSpace(server.Auth!.KeyPath))
        {
            server.Auth.KeyPath = SshConfigResolver.FirstExistingKey();
        }
        StatusText.Text = LanguageManager.F("正在测试 {0} …", server.Id);
        try
        {
            var result = await _runtime.ProbeAsync(server, CancellationToken.None);
            StatusText.Text = LanguageManager.T(result.Ok ? "测试连接成功" : "测试连接失败");
            ShowTextDialog(
                LanguageManager.F(result.Ok ? "测试连接成功 · {0}" : "测试连接失败 · {0}", server.Id),
                result.Ok ? result.Output : (result.Error + "\n\n" + result.Output));
        }
        catch (Exception ex)
        {
            StatusText.Text = LanguageManager.T("测试连接失败");
            ShowTextDialog(LanguageManager.T("测试连接失败"), ex.Message);
        }
    }

    private async void OnDeployAgent(object sender, RoutedEventArgs e)
    {
        if (_currentServer == null) return;
        var id = _currentServer.Id;
        CommitServerForm();
        var saved = _runtime.Config?.Config.Servers.Any(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) == true;
        if (!saved)
        {
            MessageBox.Show(LanguageManager.T("请先保存配置，再部署 Agent（Agent 部署读取已保存的服务器与指标配置）。"),
                LanguageManager.T("部署 Agent"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show(LanguageManager.F("部署/升级 Agent 到 '{0}'？\n将上传 linux-x64 Agent 并用 SSH 反向隧道连接 Hub。", id),
                LanguageManager.T("部署 Agent"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        StatusText.Text = LanguageManager.F("正在部署 Agent 到 {0} …", id);
        try
        {
            var status = await _runtime.DeployAgentAsync(id, CancellationToken.None);
            StatusText.Text = $"Agent: {status.State} {status.Detail}";
            ShowTextDialog(LanguageManager.F("Agent 部署结果 · {0}", id),
                $"state: {status.State}\ndetail: {status.Detail}\nendpoint: {status.Endpoint}\nbinary: {status.BinaryPath}\nremotePath: {status.RemotePath}\nlastHeartbeat: {status.LastHeartbeat}");
        }
        catch (Exception ex)
        {
            StatusText.Text = LanguageManager.T("Agent 部署失败");
            ShowTextDialog(LanguageManager.T("Agent 部署失败"), ex.Message);
        }
    }

    private async void OnUninstallAgent(object sender, RoutedEventArgs e)
    {
        if (_currentServer == null) return;
        var id = _currentServer.Id;
        if (MessageBox.Show(LanguageManager.F("卸载 '{0}' 上的 Agent？\n将停止进程并删除远端 bin/ state/ 目录。", id),
                LanguageManager.T("卸载 Agent"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }
        StatusText.Text = LanguageManager.F("正在卸载 {0} 上的 Agent …", id);
        try
        {
            var status = await _runtime.UninstallAgentAsync(id, CancellationToken.None);
            StatusText.Text = $"Agent: {status.State} {status.Detail}";
        }
        catch (Exception ex)
        {
            StatusText.Text = LanguageManager.T("Agent 卸载失败");
            ShowTextDialog(LanguageManager.T("Agent 卸载失败"), ex.Message);
        }
    }

    // ---------------- 悬浮球 ----------------

    private void BuildBallForm()
    {
        BallPanel.Children.Clear();
        BallPanel.Children.Add(SectionTitle("悬浮球"));
        _ballEnabled = Check("启用悬浮球（启动时显示）", _ballDraft.Enabled);
        BallPanel.Children.Add(_ballEnabled);
        BallPanel.Children.Add(Hint("矩形悬浮球宽高比约 4:1。items 只决定悬浮球展示什么：displayMode=hidden 的指标也可以被引用；引用失效时显示灰色占位“配置已失效”。"));

        var pos = new WrapPanel();
        _ballX = Box(_ballDraft.Position.X.ToString("0", CultureInfo.InvariantCulture), 80);
        _ballY = Box(_ballDraft.Position.Y.ToString("0", CultureInfo.InvariantCulture), 80);
        _ballWidth = Box((_ballDraft.Position.Width > 0 ? _ballDraft.Position.Width : 360).ToString("0", CultureInfo.InvariantCulture), 80);
        _ballLocked = Check("锁定位置", _ballDraft.Position.Locked);
        _ballThrough = Check("鼠标穿透（从托盘菜单关闭）", _ballDraft.Position.ClickThrough);
        pos.Children.Add(Field("X", _ballX));
        pos.Children.Add(Field("Y", _ballY));
        pos.Children.Add(Field("宽度(px)", _ballWidth));
        pos.Children.Add(Field(" ", _ballLocked));
        pos.Children.Add(Field(" ", _ballThrough));
        BallPanel.Children.Add(pos);

        var rot = new WrapPanel();
        _ballInterval = Box(_ballDraft.Rotation.IntervalSeconds.ToString("0", CultureInfo.InvariantCulture), 80);
        _ballMode = Combo(new[] { "sequential", "random" }, _ballDraft.Rotation.Mode);
        _ballPause = Check("悬停暂停", _ballDraft.Rotation.PauseOnHover);
        rot.Children.Add(Field("轮播间隔(秒)", _ballInterval));
        rot.Children.Add(Field("模式", _ballMode));
        rot.Children.Add(Field(" ", _ballPause));
        BallPanel.Children.Add(rot);

        BallPanel.Children.Add(SectionTitle("轮播条目"));
        BallPanel.Children.Add(Hint("kind=metric：类型单选 + 服务器多选；kind=server：服务器单选 + 类型多选。GPU/磁盘可另行勾选 id/路径；子项超过 4 个时自动强制 GPU 折线、磁盘柱状。"));
        var itemsPanel = new StackPanel();
        _ballEditors.Clear();
        var serverIds = new List<string> { "local" };
        serverIds.AddRange(_draft.Servers.Select(s => s.Id));
        foreach (var item in _ballDraft.Items)
        {
            var editor = new BallItemEditor(item, serverIds, e =>
            {
                _ballDraft.Items.Remove(e.Model);
                BuildBallForm();
            });
            _ballEditors.Add(editor);
            itemsPanel.Children.Add(editor);
        }
        BallPanel.Children.Add(itemsPanel);
        if (_ballDraft.Items.Count == 0)
        {
            BallPanel.Children.Add(Hint("空列表 = 默认每个服务器一个条目（全部启用指标）。"));
        }

        var buttons = new WrapPanel();
        var addMetric = new Button { Content = LanguageManager.T("添加指标条目"), Margin = new Thickness(0, 8, 6, 0) };
        addMetric.Click += (_, _) =>
        {
            CommitBallForm();
            var first = serverIds.Count > 1 ? serverIds[1] : "local";
            _ballDraft.Items.Add(new BallItem
            {
                Kind = "metric",
                Type = "cpu",
                ServerIds = new List<string> { first },
                GpuMeasure = "utilization",
                DiskMeasure = "usage",
            });
            BuildBallForm();
        };
        var addServer = new Button { Content = LanguageManager.T("添加服务器条目"), Margin = new Thickness(0, 8, 6, 0) };
        addServer.Click += (_, _) =>
        {
            CommitBallForm();
            var first = serverIds.Count > 1 ? serverIds[1] : "local";
            _ballDraft.Items.Add(new BallItem
            {
                Kind = "server",
                ServerId = first,
                Types = new List<string> { "cpu", "mem", "gpu", "disk" },
                GpuMeasure = "utilization",
                DiskMeasure = "usage",
            });
            BuildBallForm();
        };
        var cleanup = new Button { Content = LanguageManager.T("清理失效项"), Margin = new Thickness(0, 8, 6, 0) };
        cleanup.Click += (_, _) => CleanupBallItems();
        buttons.Children.Add(addMetric);
        buttons.Children.Add(addServer);
        buttons.Children.Add(cleanup);
        BallPanel.Children.Add(buttons);
    }

    private void CommitBallForm()
    {
        _ballDraft.Enabled = _ballEnabled.IsChecked == true;
        _ballDraft.Position.X = ParseDouble(_ballX.Text, _ballDraft.Position.X);
        _ballDraft.Position.Y = ParseDouble(_ballY.Text, _ballDraft.Position.Y);
        _ballDraft.Position.Width = Math.Clamp(ParseDouble(_ballWidth.Text, _ballDraft.Position.Width <= 0 ? 360 : _ballDraft.Position.Width), 240, 900);
        _ballDraft.Position.Size = 0;
        _ballDraft.Position.Locked = _ballLocked.IsChecked == true;
        _ballDraft.Position.ClickThrough = _ballThrough.IsChecked == true;
        _ballDraft.Rotation.IntervalSeconds = ParseDouble(_ballInterval.Text, _ballDraft.Rotation.IntervalSeconds);
        _ballDraft.Rotation.Mode = _ballMode.SelectedItem as string ?? "sequential";
        _ballDraft.Rotation.PauseOnHover = _ballPause.IsChecked == true;
        foreach (var editor in _ballEditors) editor.WriteBack();
        _ballDraft.Items = _ballEditors.Select(e => e.Model).ToList();
    }

    private void CleanupBallItems()
    {
        CommitBallForm();
        var clone = CloneConfig(_draft);
        var result = ConfigValidator.ValidateAndExpand(clone, _draft.App?.HistoryPoints ?? 300);
        var resolved = BallItemResolver.Resolve(_ballDraft, result.Instances, clone.Servers);
        var invalid = resolved.Where(r => r.State != BallItemState.Valid).Select(r => r.Item).ToHashSet();
        if (invalid.Count == 0)
        {
            MessageBox.Show(LanguageManager.T("没有失效条目。"), LanguageManager.T("清理失效项"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _ballDraft.Items.RemoveAll(i => invalid.Contains(i));
        BuildBallForm();
        StatusText.Text = LanguageManager.F("已清理 {0} 个失效条目（保存后生效）", invalid.Count);
    }

    // ---------------- 应用/SSH ----------------

    private void BuildAppForm()
    {
        AppPanel.Children.Clear();
        var ssh = _draft.Ssh ??= new SshSettings();
        AppPanel.Children.Add(SectionTitle("SSH"));
        _sshBatch = Check("batchPerHost（每主机合并为一次批量执行）", ssh.BatchPerHost);
        _sshControlMaster = Check("useControlMaster（SSH.NET 不支持，仅保留配置项）", ssh.UseControlMaster);
        _sshConnectTimeout = Box(ssh.ConnectTimeoutSeconds.ToString(CultureInfo.InvariantCulture), 70);
        _sshCommandTimeout = Box(ssh.CommandTimeoutSeconds.ToString(CultureInfo.InvariantCulture), 70);
        var row = new WrapPanel();
        row.Children.Add(Field("连接超时(秒)", _sshConnectTimeout));
        row.Children.Add(Field("命令超时(秒)", _sshCommandTimeout));
        AppPanel.Children.Add(row);
        AppPanel.Children.Add(_sshBatch);
        AppPanel.Children.Add(_sshControlMaster);

        var app = _draft.App ??= new AppSettings();
        AppPanel.Children.Add(SectionTitle("应用"));
        var hist = new WrapPanel();
        _appHistoryPoints = Box(app.HistoryPoints.ToString(CultureInfo.InvariantCulture), 80);
        _appHubPort = Box(app.HubListenPort.ToString(CultureInfo.InvariantCulture), 80);
        _appAgentBinary = Box(app.AgentBinaryPath ?? "", 300);
        hist.Children.Add(Field("历史点数（line）", _appHistoryPoints));
        hist.Children.Add(Field("Agent Hub 端口", _appHubPort));
        hist.Children.Add(Field("Agent 二进制路径（可选）", _appAgentBinary));
        AppPanel.Children.Add(hist);

        _appDemo = Check("演示模式（生成数据，不连接服务器）", app.DemoMode);
        _appAutoDemo = Check("15 秒无真实数据时自动回退演示数据", app.AutoDemoFallback);
        _appStartup = Check("开机自启（注册表 HKCU Run）", app.StartWithWindows || StartupManager.IsEnabled);
        _appShowBall = Check("启动时显示悬浮球", app.ShowBallOnStart);
        _appTheme = Combo(new[] { "dark", "light" }, string.Equals(app.Theme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark");
        _appLanguage = Combo(new[] { "中文", "English" }, LanguageManager.IsEnglish ? "English" : "中文");
        _appLanguage.SelectionChanged += OnAppLanguageChanged;
        var themeRow = new WrapPanel();
        themeRow.Children.Add(Field("主题（dark / light）", _appTheme));
        themeRow.Children.Add(Field("语言（中文 / English）", _appLanguage));
        AppPanel.Children.Add(themeRow);
        AppPanel.Children.Add(_appDemo);
        AppPanel.Children.Add(_appAutoDemo);
        AppPanel.Children.Add(_appStartup);
        AppPanel.Children.Add(_appShowBall);
        AppPanel.Children.Add(Hint("保存后 FileSystemWatcher 触发热重载，无需重启进程。"));
    }

    private void OnAppLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        var language = _appLanguage.SelectedItem as string == "English"
            ? LanguageManager.English
            : LanguageManager.Chinese;
        _draft.App ??= new AppSettings();
        _draft.App.Language = language;
        if (language != LanguageManager.Language)
        {
            LanguageManager.SetLanguage(language);
        }
    }

    private void CommitAppForm()
    {
        _draft.Ssh ??= new SshSettings();
        _draft.Ssh.BatchPerHost = _sshBatch.IsChecked == true;
        _draft.Ssh.UseControlMaster = _sshControlMaster.IsChecked == true;
        _draft.Ssh.ConnectTimeoutSeconds = (int)ParseDouble(_sshConnectTimeout.Text, _draft.Ssh.ConnectTimeoutSeconds);
        _draft.Ssh.CommandTimeoutSeconds = (int)ParseDouble(_sshCommandTimeout.Text, _draft.Ssh.CommandTimeoutSeconds);

        _draft.App ??= new AppSettings();
        _draft.App.HistoryPoints = (int)ParseDouble(_appHistoryPoints.Text, _draft.App.HistoryPoints);
        _draft.App.HubListenPort = (int)ParseDouble(_appHubPort.Text, _draft.App.HubListenPort);
        _draft.App.AgentBinaryPath = string.IsNullOrWhiteSpace(_appAgentBinary.Text) ? null : _appAgentBinary.Text.Trim();
        _draft.App.DemoMode = _appDemo.IsChecked == true;
        _draft.App.AutoDemoFallback = _appAutoDemo.IsChecked == true;
        _draft.App.StartWithWindows = _appStartup.IsChecked == true;
        _draft.App.ShowBallOnStart = _appShowBall.IsChecked == true;
        _draft.App.Theme = _appTheme.SelectedItem as string ?? "dark";
        _draft.App.Language = _appLanguage.SelectedItem as string == "English"
            ? LanguageManager.English
            : LanguageManager.Chinese;
    }

    // ---------------- 保存 / 预览 ----------------

    private void CollectAll()
    {
        CommitLocalForm();
        CommitServerForm();
        CommitBallForm();
        CommitAppForm();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        try
        {
            CollectAll();
            var clone = CloneConfig(_draft);
            var result = ConfigValidator.ValidateAndExpand(clone, _draft.App?.HistoryPoints ?? 300);
            var errors = result.Diagnostics.Where(d => d.Level == DiagnosticLevel.Error).ToList();
            if (errors.Count > 0)
            {
                ShowDiagnosticsDialog(LanguageManager.T("配置校验失败，无法保存"), errors);
                return;
            }

            // 把校验器的自动修复（interval < 10s 强制启用 Agent）写回草稿，保证契约持久化
            foreach (var clonedServer in clone.Servers)
            {
                if (clonedServer.Agent?.Enabled != true) continue;
                var draftServer = _draft.Servers.FirstOrDefault(s => s.Id == clonedServer.Id);
                if (draftServer != null && draftServer.Agent?.Enabled != true)
                {
                    draftServer.Agent ??= new AgentConfig();
                    draftServer.Agent.Enabled = true;
                    draftServer.Agent.Path ??= clonedServer.Agent.Path ?? "~/.monitor-agent";
                    draftServer.Agent.Transport ??= "grpc";
                    draftServer.Agent.Connect ??= "auto";
                }
            }

            var warnings = result.Diagnostics.Where(d => d.Level == DiagnosticLevel.Warning).ToList();
            var resolved = BallItemResolver.Resolve(_ballDraft, result.Instances, clone.Servers);
            var invalidItems = resolved.Where(r => r.State != BallItemState.Valid).ToList();
            foreach (var invalid in invalidItems)
            {
                warnings.Add(new ConfigDiagnostic(DiagnosticLevel.Warning, DiagnosticCode.InvalidFloatingReference,
                    $"悬浮球条目 {invalid.Item} 无效：{invalid.Reason}"));
            }

            if (warnings.Count > 0)
            {
                var text = string.Join("\n\n", warnings.Select(w => w.ToString()));
                if (MessageBox.Show(LanguageManager.F("保存前有以下警告（含自动修复）：\n\n{0}\n\n是否继续保存？", text),
                        LanguageManager.T("配置警告"),
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            _runtime.SaveConfig(_draft);
            _runtime.SaveFloatingBall(_ballDraft);
            _saved = true;
            UiTheme.Apply(_draft.App?.Theme);
            if (_draft.App?.StartWithWindows == true != StartupManager.IsEnabled)
            {
                StartupManager.SetEnabled(_draft.App?.StartWithWindows == true);
            }
            if (_runtime.LogSink is { } logSink)
            {
                logSink.Info("Config", "配置已保存，触发热重载");
            }
            StatusText.Text = LanguageManager.T("已保存，热重载生效中…");
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(LanguageManager.F("保存失败: {0}", ex.Message), LanguageManager.T("配置编辑"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        RevertLanguageIfNeeded();
        DialogResult = false;
        Close();
    }

    private void OnReload(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(LanguageManager.T("放弃未保存的修改并重新加载？"), LanguageManager.T("重新加载"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var loaded = _runtime.Store.Load();
        if (loaded.LoadError != null)
        {
            MessageBox.Show(loaded.LoadError, LanguageManager.T("加载失败"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _draft = CloneConfig(loaded.Config);
        _ballDraft = CloneBall(_runtime.Store.LoadFloatingBall(out _) ?? FloatingBallConfig.CreateDefault());
        LanguageManager.SetLanguage(_draft.App?.Language);
        UiLanguage.Apply(this);
        BuildLocalForm();
        RebuildServerList();
        BuildBallForm();
        BuildAppForm();
        UpdatePreview();
        StatusText.Text = LanguageManager.T("已重新加载");
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            if (ReferenceEquals(e.OriginalSource, Tabs))
            {
                UpdatePreview();
                // WPF only realizes the selected tab's visual tree; translate newly created controls.
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    UpdateLayout();
                    UiLanguage.Apply(this);
                }));
            }
        }
        catch
        {
            // 预览失败不影响编辑
        }
    }

    private void OnRefreshPreview(object sender, RoutedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        try
        {
            CollectAll();
            ConfigPreview.Text = JsonSerializer.Serialize(_draft, ConfigJson.Options);
            BallPreview.Text = JsonSerializer.Serialize(_ballDraft, ConfigJson.Options);
        }
        catch (Exception ex)
        {
            ConfigPreview.Text = LanguageManager.F("预览失败: {0}", ex.Message);
        }
    }

    private static double ParseDouble(string text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private void ShowDiagnosticsDialog(string title, IReadOnlyList<ConfigDiagnostic> diagnostics)
    {
        ShowTextDialog(title, string.Join("\n", diagnostics.Select(d => "• " + d)));
    }

    private void ShowTextDialog(string title, string text)
    {
        var window = new Window
        {
            Title = title,
            Width = 720,
            Height = 420,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)FindResource("BgBrush"),
            Content = new Grid
            {
                Margin = new Thickness(10),
            },
        };
        var grid = (Grid)window.Content;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = UiTheme.Brush(UiTheme.Input),
        };
        Grid.SetRow(box, 1);
        grid.Children.Add(box);
        var ok = new Button { Content = LanguageManager.T("关闭"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        ok.Click += (_, _) => window.Close();
        Grid.SetRow(ok, 2);
        grid.Children.Add(ok);
        window.ShowDialog();
    }

    // ---------------- 子编辑器 ----------------

    private sealed record MeasureChoice(string Label, string Value)
    {
        public override string ToString() => Label;
    }

    private sealed class MetricEditor : Border
    {
        public MetricConfig Model { get; }
        private readonly ComboBox _type;
        private readonly ComboBox _display;
        private readonly ComboBox _vendor;
        private readonly ComboBox _measure;
        private readonly TextBox _interval;
        private readonly TextBox _paths;
        private readonly TextBox _gpuIndices;
        private readonly TextBox _trackGroups;
        private readonly TextBox _command;
        private readonly TextBox _warn;
        private readonly TextBox _critical;
        private readonly TextBox _name;
        private readonly CheckBox _enabled;
        private readonly StackPanel _diskRow;
        private readonly StackPanel _gpuRow;

        public MetricEditor(MetricConfig model, Action<MetricEditor> remove)
        {
            Model = model;
            Background = (Brush)Application.Current.FindResource("CardBrush");
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(10);
            Margin = new Thickness(0, 0, 0, 8);

            _type = Combo(new[] { "cpu", "mem", "disk", "gpu" }, string.IsNullOrWhiteSpace(model.Type) ? "cpu" : model.Type);
            var defaultOption = LanguageManager.T("(默认)");
            _display = Combo(new[] { defaultOption, "line", "ring", "bar", "hidden" }, string.IsNullOrWhiteSpace(model.DisplayMode) ? defaultOption : model.DisplayMode);
            _vendor = Combo(new[] { defaultOption, "nvidia", "amd", "auto", "none" }, string.IsNullOrWhiteSpace(model.Vendor) ? defaultOption : model.Vendor);
            _measure = Combo(Array.Empty<string>(), "");
            _measure.Width = 130;
            _measure.DisplayMemberPath = nameof(MeasureChoice.Label);
            _measure.SelectedValuePath = nameof(MeasureChoice.Value);
            _measure.Margin = new Thickness(0, 0, 10, 0);
            _interval = Box((model.Interval ?? 10).ToString("0.##", CultureInfo.InvariantCulture), 60);
            _paths = Box(model.Paths != null ? string.Join(", ", model.Paths) : (model.Path ?? ""), 380);
            _gpuIndices = Box(model.GpuIndices != null ? string.Join(", ", model.GpuIndices) : (model.GpuIndex?.ToString(CultureInfo.InvariantCulture) ?? ""), 120);
            _trackGroups = Box(model.TrackGroups ?? "", 260);
            _command = Box(model.Command ?? "", 500);
            _warn = Box(model.Warn?.ToString("0.#", CultureInfo.InvariantCulture) ?? "", 60);
            _critical = Box(model.Critical?.ToString("0.#", CultureInfo.InvariantCulture) ?? "", 60);
            _name = Box(model.Name ?? "", 120);
            _enabled = Check("启用采集", model.Enabled != false);

            _diskRow = new StackPanel { Orientation = Orientation.Horizontal };
            _diskRow.Children.Add(Field("磁盘路径（逗号分隔）", _paths));
            _gpuRow = new StackPanel { Orientation = Orientation.Horizontal };
            _gpuRow.Children.Add(Field("GPU 索引（显示过滤器）", _gpuIndices));
            _gpuRow.Children.Add(Field("GPU 跟踪组（如 [0,1,2,3], [4,5,6,7]）", _trackGroups));
            _gpuRow.Children.Add(Field("厂商", _vendor));

            var row1 = new WrapPanel();
            row1.Children.Add(Field("类型", _type));
            row1.Children.Add(Field("间隔(秒)", _interval));
            row1.Children.Add(Field("渲染", _display));
            row1.Children.Add(Field("显示度量", _measure));
            row1.Children.Add(Field("自定义名称", _name));
            row1.Children.Add(Field(" ", _enabled));

            var row2 = new WrapPanel();
            row2.Children.Add(Field("warn(%)", _warn));
            row2.Children.Add(Field("critical(%)", _critical));

            var header = new DockPanel { LastChildFill = false };
            var title = new TextBlock
            {
                Text = LanguageManager.T("指标"),
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var removeButton = new Button { Content = LanguageManager.T("删除"), Padding = new Thickness(8, 2, 8, 2) };
            DockPanel.SetDock(removeButton, Dock.Right);
            removeButton.Click += (_, _) => remove(this);
            DockPanel.SetDock(title, Dock.Left);
            header.Children.Add(title);
            header.Children.Add(removeButton);

            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(row1);
            stack.Children.Add(_diskRow);
            stack.Children.Add(_gpuRow);
            stack.Children.Add(row2);
            stack.Children.Add(Field("自定义命令（可选，未知格式 → Unsupported）", _command));
            Child = stack;

            _type.SelectionChanged += (_, _) => UpdateVisibility();
            UpdateVisibility();
        }

        private void UpdateVisibility()
        {
            var type = _type.SelectedItem as string ?? "cpu";
            _diskRow.Visibility = type == "disk" ? Visibility.Visible : Visibility.Collapsed;
            _gpuRow.Visibility = type == "gpu" ? Visibility.Visible : Visibility.Collapsed;
            _measure.IsEnabled = type is "gpu" or "disk";
            var options = type switch
            {
                "gpu" => new List<MeasureChoice>
                {
                    new(LanguageManager.T("(默认 利用率)"), "utilization"),
                    new(LanguageManager.T("显存利用率"), "memory"),
                    new(LanguageManager.T("温度"), "temperature"),
                },
                "disk" => new List<MeasureChoice>
                {
                    new(LanguageManager.T("(默认 占用率)"), "usage"),
                    new(LanguageManager.T("占用率"), "usage"),
                    new(LanguageManager.T("剩余空间"), "free"),
                },
                _ => new List<MeasureChoice>(),
            };
            var current = type switch
            {
                "gpu" => Model.Measure is "memory" or "temperature" ? Model.Measure : "utilization",
                "disk" => Model.Measure == "free" ? "free" : "usage",
                _ => "",
            };
            _measure.ItemsSource = options;
            _measure.SelectedValue = current;
        }

        public void WriteBack()
        {
            Model.Type = _type.SelectedItem as string ?? "cpu";
            Model.Enabled = _enabled.IsChecked == true;
            var display = _display.SelectedItem as string;
            var defaultOption = LanguageManager.T("(默认)");
            Model.DisplayMode = string.IsNullOrEmpty(display) || display == defaultOption ? null : display;
            Model.Measure = Model.Type is "gpu" or "disk" ? _measure.SelectedValue as string : null;
            Model.TrackGroups = Model.Type == "gpu" && !string.IsNullOrWhiteSpace(_trackGroups.Text)
                ? _trackGroups.Text.Trim()
                : null;
            Model.Interval = ParseDouble(_interval.Text, 10);
            var vendor = _vendor.SelectedItem as string;
            Model.Vendor = Model.Type == "gpu" && !string.IsNullOrEmpty(vendor) && vendor != defaultOption ? vendor : null;
            if (Model.Type == "disk")
            {
                var paths = _paths.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                Model.Paths = paths.Count > 0 ? paths : null;
                Model.Path = null;
            }
            else if (Model.Type == "gpu")
            {
                var indices = new List<int>();
                foreach (var part in _gpuIndices.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx)) indices.Add(idx);
                }
                Model.GpuIndices = indices.Count > 0 ? indices : null;
                Model.GpuIndex = null;
            }
            else
            {
                Model.Paths = null;
                Model.Path = null;
                Model.GpuIndices = null;
                Model.GpuIndex = null;
            }
            Model.Command = string.IsNullOrWhiteSpace(_command.Text) ? null : _command.Text.Trim();
            Model.Name = string.IsNullOrWhiteSpace(_name.Text) ? null : _name.Text.Trim();
            Model.Warn = double.TryParse(_warn.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) ? w : null;
            Model.Critical = double.TryParse(_critical.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : null;
        }
    }

    private sealed class BallItemEditor : Border
    {
        public BallItem Model { get; }
        private readonly ComboBox _kind;
        private readonly ComboBox _serverSingle;
        private readonly ComboBox _type;
        private readonly List<CheckBox> _serverChecks = new();
        private readonly List<CheckBox> _typeChecks = new();
        private readonly ComboBox _gpuMeasure;
        private readonly ComboBox _diskMeasure;
        private readonly TextBox _gpuSelectors;
        private readonly TextBox _diskSelectors;
        private readonly WrapPanel _metricRow;
        private readonly WrapPanel _serverRow;
        private readonly WrapPanel _serverMultiPanel;
        private readonly WrapPanel _typesRow;
        private readonly WrapPanel _gpuRow;
        private readonly WrapPanel _diskRow;

        public BallItemEditor(BallItem model, IReadOnlyList<string> serverIds, Action<BallItemEditor> remove)
        {
            Model = model;
            Background = (Brush)Application.Current.FindResource("CardBrush");
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(8);
            Margin = new Thickness(0, 0, 0, 6);

            _kind = Combo(new[] { "metric", "server" }, model.IsServerKind ? "server" : "metric");
            _serverSingle = Combo(serverIds.ToArray(), string.IsNullOrWhiteSpace(model.ServerId) ? "local" : model.ServerId);
            _type = Combo(new[] { "cpu", "mem", "disk", "gpu" }, string.IsNullOrWhiteSpace(model.Type) ? "cpu" : model.Type);
            _gpuMeasure = Combo(new[] { "utilization", "memory", "temperature" }, BallItemResolver.NormalizeGpuMeasure(model.GpuMeasure));
            _diskMeasure = Combo(new[] { "usage", "free" }, BallItemResolver.NormalizeDiskMeasure(model.DiskMeasure));
            _gpuSelectors = Box(string.Join(", ", model.GpuSelectors), 180);
            _diskSelectors = Box(string.Join(", ", model.DiskSelectors), 240);

            _metricRow = new WrapPanel();
            _metricRow.Children.Add(Field("类型", _type));
            var removeButton = new Button
            {
                Content = LanguageManager.T("删除"),
                Padding = new Thickness(8, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 4),
            };
            removeButton.Click += (_, _) => remove(this);

            var kindRow = new WrapPanel();
            kindRow.Children.Add(Field("kind", _kind));
            kindRow.Children.Add(Field(" ", removeButton));

            _serverRow = new WrapPanel();
            _serverRow.Children.Add(Field("服务器", _serverSingle));

            _typesRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            _typesRow.Children.Add(new TextBlock
            {
                Text = "类型：",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 11,
            });
            foreach (var type in new[] { "cpu", "mem", "gpu", "disk" })
            {
                var check = Check(type, model.Types.Contains(type, StringComparer.OrdinalIgnoreCase));
                check.Margin = new Thickness(0, 0, 8, 0);
                check.Checked += (_, _) => UpdateVisibility();
                check.Unchecked += (_, _) => UpdateVisibility();
                _typeChecks.Add(check);
                _typesRow.Children.Add(check);
            }
            _serverRow.Children.Add(_typesRow);

            _gpuRow = new WrapPanel();
            _gpuRow.Children.Add(Field("GPU 度量", _gpuMeasure));
            _gpuRow.Children.Add(Field("GPU 索引（逗号分隔，空=全部）", _gpuSelectors));
            _diskRow = new WrapPanel();
            _diskRow.Children.Add(Field("磁盘度量", _diskMeasure));
            _diskRow.Children.Add(Field("磁盘路径（逗号分隔，空=全部）", _diskSelectors));

            var serversPanel = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            _serverMultiPanel = serversPanel;
            serversPanel.Children.Add(new TextBlock
            {
                Text = "服务器：",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 11,
            });
            foreach (var serverId in serverIds)
            {
                var check = Check(serverId, model.ServerIds.Contains(serverId, StringComparer.OrdinalIgnoreCase));
                check.Margin = new Thickness(0, 0, 8, 0);
                _serverChecks.Add(check);
                serversPanel.Children.Add(check);
            }

            var stack = new StackPanel();
            stack.Children.Add(kindRow);
            stack.Children.Add(_serverRow);
            stack.Children.Add(serversPanel);
            stack.Children.Add(_metricRow);
            stack.Children.Add(_gpuRow);
            stack.Children.Add(_diskRow);
            Child = stack;

            _kind.SelectionChanged += (_, _) => UpdateVisibility();
            _type.SelectionChanged += (_, _) => UpdateVisibility();
            UpdateVisibility();
        }

        private void UpdateVisibility()
        {
            var isServer = (_kind.SelectedItem as string) == "server";
            _serverRow.Visibility = isServer ? Visibility.Visible : Visibility.Collapsed;
            _metricRow.Visibility = isServer ? Visibility.Collapsed : Visibility.Visible;
            _serverMultiPanel.Visibility = isServer ? Visibility.Collapsed : Visibility.Visible;
            _typesRow.Visibility = isServer ? Visibility.Visible : Visibility.Collapsed;
            var metricType = _type.SelectedItem as string ?? "cpu";
            var selectedTypes = _typeChecks.Where(c => c.IsChecked == true)
                .Select(c => c.Content?.ToString() ?? "")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var showGpu = isServer ? selectedTypes.Contains("gpu") : metricType == "gpu";
            var showDisk = isServer ? selectedTypes.Contains("disk") : metricType == "disk";
            _gpuRow.Visibility = showGpu ? Visibility.Visible : Visibility.Collapsed;
            _diskRow.Visibility = showDisk ? Visibility.Visible : Visibility.Collapsed;
        }

        public void WriteBack()
        {
            var isServer = (_kind.SelectedItem as string) == "server";
            Model.Kind = isServer ? "server" : "metric";
            Model.GpuMeasure = BallItemResolver.NormalizeGpuMeasure(_gpuMeasure.SelectedItem as string);
            Model.DiskMeasure = BallItemResolver.NormalizeDiskMeasure(_diskMeasure.SelectedItem as string);
            Model.GpuSelectors = SplitList(_gpuSelectors.Text);
            Model.DiskSelectors = SplitList(_diskSelectors.Text);
            Model.Selector = null;
            if (isServer)
            {
                Model.ServerId = _serverSingle.SelectedItem as string ?? "local";
                Model.ServerIds.Clear();
                Model.Type = null;
                Model.Types = _typeChecks.Where(c => c.IsChecked == true)
                    .Select(c => c.Content?.ToString() ?? "")
                    .Where(s => s.Length > 0)
                    .ToList();
            }
            else
            {
                Model.Type = _type.SelectedItem as string ?? "cpu";
                Model.ServerIds = _serverChecks.Where(c => c.IsChecked == true)
                    .Select(c => c.Content?.ToString() ?? "")
                    .Where(s => s.Length > 0)
                    .ToList();
                Model.ServerId = null;
                Model.Types.Clear();
            }
        }

        private static List<string> SplitList(string text) =>
            text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
    }
}

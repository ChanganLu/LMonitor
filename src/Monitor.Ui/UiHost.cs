using System.IO;
using System.Windows;
using System.Windows.Threading;
using LMonitor.Collectors;
using LMonitor.Core.Alerts;
using LMonitor.Core.Config;
using LMonitor.Core.Localization;
using LMonitor.Core.Logging;
using LMonitor.Ui.Views;

namespace LMonitor.Ui;

public sealed class UiHostOptions
{
    public string? ConfigPath { get; init; }
    public bool BallOnly { get; init; }
    public bool DemoMode { get; init; }
    public bool Verbose { get; init; }
}

public static class UiHost
{
    public static int Run(UiHostOptions options)
    {
        using var mutex = new Mutex(initiallyOwned: true, @"Local\LMonitor.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            ActivationListener.SignalExisting();
            return 0;
        }

        var logHub = new LogHub();
        var logPath = Path.Combine(ConfigStore.DefaultDirectory, "logs", $"monitor-{DateTime.Now:yyyyMMdd}.log");
        var sink = new CompositeLogSink(logHub, new FileLogSink(logPath));
        var runtime = new AppRuntime(new AppRuntimeOptions
        {
            ConfigPath = options.ConfigPath,
            Log = sink,
            Credentials = new WpfCredentialProvider(),
            SeedDefaultConfig = true,
            StartScheduler = true,
            HistoryPoints = ConfigDefaults.LineHistoryPoints,
            EnableAgent = !options.DemoMode,
            AutoDeployAgents = !options.DemoMode,
        });

        var app = new MonitorApp(runtime, logHub, options);
        try
        {
            return app.Run();
        }
        catch (Exception ex)
        {
            try
            {
                MessageBox.Show(LanguageManager.F("LMonitor 启动失败:\n{0}", ex), "LMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
                // 无 UI 时忽略
            }
            return 1;
        }
    }
}

/// <summary>WPF 应用宿主：主窗口 + 悬浮球 + 托盘 + 单实例激活。</summary>
public sealed class MonitorApp : Application
{
    private MainWindow? _main;
    private FloatingBallWindow? _ball;
    private TrayIconHost? _tray;
    private ActivationListener? _listener;
    private bool _exiting;

    public MonitorApp(AppRuntime runtime, LogHub log, UiHostOptions options)
    {
        Runtime = runtime;
        Log = log;
        Options = options;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += OnUnhandledException;
    }

    public AppRuntime Runtime { get; }
    public LogHub Log { get; }
    public UiHostOptions Options { get; }
    public bool IsBallVisible => _ball is { IsVisible: true };
    public FloatingBallWindow? Ball => _ball;
    public bool BallLocked => _ball?.Locked ?? Runtime.FloatingBall?.Position.Locked == true;
    public bool BallClickThrough => _ball?.ClickThrough ?? Runtime.FloatingBall?.Position.ClickThrough == true;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Monitor.Ui;component/Themes/Theme.xaml", UriKind.Absolute),
        });
        UiTheme.PrepareResources();

        _listener = new ActivationListener(Dispatcher, ShowMain);

        // 先订阅告警，再加载配置：首次采集可能在 Load 内完成，错过订阅会丢失首个 Toast
        Runtime.AlertRaised += OnAlert;
        Runtime.ConfigReloaded += _ => Dispatcher.BeginInvoke(() =>
        {
            LanguageManager.SetLanguage(Runtime.Config?.Config.App?.Language);
            UpdateUi();
        });

        var loaded = Runtime.Load(startScheduler: true);
        if (loaded.LoadError != null)
        {
            MessageBox.Show(LanguageManager.F("配置文件加载失败:\n{0}\n\n路径: {1}", loaded.LoadError, Runtime.Store.ConfigPath),
                "LMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        // 界面语言必须在创建任何窗口/托盘菜单之前确定。
        LanguageManager.SetLanguage(Runtime.Config?.Config.App?.Language);

        // 配置加载后再应用主题：Theme.xaml 已合并，UiTheme 会就地更新共享画刷实例。
        UiTheme.Apply(Runtime.Config?.Config.App?.Theme);

        if ((Options.DemoMode || Runtime.Config?.Config.App?.DemoMode == true) && Runtime.Scheduler != null)
        {
            // 演示模式不连接真实服务器：暂停真实采集，仅由 DemoFallbackService 生成数据
            Runtime.Scheduler.Paused = true;
            Log.Warn("Demo", "演示模式已启用：不进行真实 SSH/Agent 采集，界面由生成数据驱动");
        }

        _tray = new TrayIconHost(this);

        var config = Runtime.Config?.Config;
        if (config == null || loaded.LoadError != null)
        {
            // 配置不可用时仍然打开主窗口，显示 Demo/错误信息
        }

        if (!Options.BallOnly)
        {
            _main = new MainWindow(Runtime, Log, this);
            _main.Show();
            UpdateUi();
        }

        var startBall = Options.BallOnly ||
                        (Runtime.FloatingBall?.Enabled == true && config?.App?.ShowBallOnStart != false);
        if (startBall)
        {
            ShowBall(true);
        }
        else if (Options.BallOnly)
        {
            ShowBall(true);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Runtime.AlertRaised -= OnAlert; } catch { }
        try { _tray?.Dispose(); } catch { }
        try { _listener?.Dispose(); } catch { }
        try
        {
            Runtime.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // 退出时清理失败忽略
        }
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Log.Error("Ui", $"未处理异常: {e.Exception}");
            MessageBox.Show(LanguageManager.F("发生未处理异常（已记录日志）:\n{0}", e.Exception.Message), "LMonitor",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch
        {
            // 忽略
        }
        e.Handled = true;
    }

    public void ShowMain()
    {
        if (_exiting) return;
        _main ??= new MainWindow(Runtime, Log, this);
        if (!_main.IsVisible) _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        _main.Topmost = true;
        _main.Topmost = false;
        _main.Focus();
        RaiseBallTopmost();
        UpdateUi();
    }

    public void HideMain()
    {
        _main?.Hide();
        UpdateUi();
    }

    public void ShowBall(bool show)
    {
        if (_exiting) return;
        if (show)
        {
            if (_ball == null)
            {
                _ball = new FloatingBallWindow(Runtime, Log, this);
                _ball.Closed += (_, _) =>
                {
                    _ball = null;
                    UpdateUi();
                };
            }
            if (!_ball.IsVisible) _ball.Show();
            RaiseBallTopmost();
        }
        else
        {
            _ball?.Hide();
        }
        UpdateUi();
    }

    /// <summary>主窗口激活后重新抬升悬浮球，避免无边框置顶窗口被主窗口盖住。</summary>
    private void RaiseBallTopmost()
    {
        if (_ball is not { IsVisible: true }) return;
        _ball.Topmost = false;
        _ball.Topmost = true;
    }

    public void ToggleBall() => ShowBall(!IsBallVisible);

    public void TogglePause()
    {
        var scheduler = Runtime.Scheduler;
        if (scheduler == null) return;
        scheduler.Paused = !scheduler.Paused;
        Log.Info("Ui", scheduler.Paused ? "用户暂停监控" : "用户恢复监控");
        _tray?.UpdateMenu();
        _main?.RefreshNow();
        UpdateUi();
    }

    /// <summary>切换深色/浅色主题，并写回 app.theme 持久化。</summary>
    public void ToggleTheme()
    {
        var next = UiTheme.Mode == UiThemeMode.Dark ? "light" : "dark";
        UiTheme.Apply(next);
        var config = Runtime.Config?.Config;
        if (config != null)
        {
            config.App ??= new AppSettings();
            config.App.Theme = next;
            try
            {
                Runtime.SaveConfig(config);
            }
            catch (Exception ex)
            {
                Log.Warn("Ui", $"保存主题设置失败: {ex.Message}");
            }
        }
        Log.Info("Ui", next == "light" ? "已切换到浅色主题" : "已切换到深色主题");
        _tray?.UpdateMenu();
        UpdateUi();
    }

    public void OpenConfigEditor(Window? owner)
    {
        try
        {
            var editor = new ConfigEditorWindow(Runtime, Log)
            {
                Owner = owner ?? _main,
            };
            editor.ShowDialog();
            _main?.RefreshNow();
            UpdateUi();
        }
        catch (Exception ex)
        {
            MessageBox.Show(LanguageManager.F("打开配置编辑失败: {0}", ex.Message), "LMonitor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void ExitApp()
    {
        _exiting = true;
        try { _tray?.Dispose(); } catch { }
        try { _ball?.Close(); } catch { }
        try { _main?.RequestExit(); } catch { }
        Shutdown();
    }

    private void OnAlert(AlertEvent alert)
    {
        Runtime.LogSink.Debug("Ui", $"收到告警事件: {alert.Title} - {alert.Message}");
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                // 只保留一个应用内 Toast；不要再调用系统/托盘通知，否则会同时出现两个弹窗。
                ToastWindow.Show(alert.Title, alert.Message, alert.Level);
                Runtime.LogSink.Debug("Ui", "Toast 已显示");
            }
            catch (Exception ex)
            {
                Runtime.LogSink.Warn("Ui", $"Toast 显示失败: {ex}");
            }
        });
    }

    public void UpdateUi()
    {
        _tray?.UpdateMenu();
        _main?.RefreshNow();
    }
}

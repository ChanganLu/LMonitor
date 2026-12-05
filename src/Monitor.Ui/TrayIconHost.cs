using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using LMonitor.Core.Localization;

namespace LMonitor.Ui;

/// <summary>托盘图标：单击显示主窗口，右键菜单含设置/暂停/开机自启/退出。</summary>
public sealed class TrayIconHost : IDisposable
{
    private readonly MonitorApp _app;
    private readonly TaskbarIcon _icon;
    private readonly MenuItem _showItem;
    private readonly MenuItem _ballItem;
    private readonly MenuItem _ballLockItem;
    private readonly MenuItem _ballThroughItem;
    private readonly MenuItem _pauseItem;
    private readonly MenuItem _themeItem;
    private readonly MenuItem _startupItem;
    private readonly MenuItem _configItem;
    private readonly MenuItem _exitItem;
    private bool _disposed;

    public TrayIconHost(MonitorApp app)
    {
        _app = app;

        _showItem = new MenuItem { Header = LanguageManager.T("显示主窗口") };
        _showItem.Click += (_, _) => app.ShowMain();

        _ballItem = new MenuItem { Header = LanguageManager.T("显示悬浮球"), IsCheckable = true };
        _ballItem.Click += (_, _) => app.ToggleBall();

        _ballLockItem = new MenuItem { Header = LanguageManager.T("锁定悬浮球位置"), IsCheckable = true };
        _ballLockItem.Click += (_, _) =>
        {
            if (!app.IsBallVisible) app.ShowBall(true);
            app.Ball?.ToggleLock();
            UpdateMenu();
        };

        _ballThroughItem = new MenuItem { Header = LanguageManager.T("悬浮球鼠标穿透"), IsCheckable = true };
        _ballThroughItem.Click += (_, _) =>
        {
            if (!app.IsBallVisible) app.ShowBall(true);
            app.Ball?.ToggleClickThrough();
            UpdateMenu();
        };

        _pauseItem = new MenuItem { Header = LanguageManager.T("暂停监控"), IsCheckable = true };
        _pauseItem.Click += (_, _) => { app.TogglePause(); UpdateMenu(); };

        _themeItem = new MenuItem { Header = LanguageManager.T("切换到浅色主题") };
        _themeItem.Click += (_, _) => { app.ToggleTheme(); UpdateMenu(); };

        _startupItem = new MenuItem { Header = LanguageManager.T("开机自启"), IsCheckable = true };
        _startupItem.Click += (_, _) =>
        {
            StartupManager.SetEnabled(!StartupManager.IsEnabled);
            UpdateMenu();
        };

        _configItem = new MenuItem { Header = LanguageManager.T("配置编辑…") };
        _configItem.Click += (_, _) => app.OpenConfigEditor(null);

        _exitItem = new MenuItem { Header = LanguageManager.T("退出") };
        _exitItem.Click += (_, _) => app.ExitApp();

        var menu = new ContextMenu();
        menu.Items.Add(_showItem);
        menu.Items.Add(_ballItem);
        menu.Items.Add(_ballLockItem);
        menu.Items.Add(_ballThroughItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(_themeItem);
        menu.Items.Add(_configItem);
        menu.Items.Add(_startupItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(_exitItem);
        menu.Opened += (_, _) => UpdateMenu();
        UiTheme.StyleMenu(menu);

        _icon = new TaskbarIcon
        {
            IconSource = LoadIcon(),
            ToolTipText = LanguageManager.T("LMonitor — 多服务器资源监控"),
            NoLeftClickDelay = true,
            ContextMenu = menu,
        };
        _icon.TrayLeftMouseUp += (_, _) => app.ShowMain();
        _icon.TrayBalloonTipClicked += (_, _) => app.ShowMain();
        _icon.TrayMouseDoubleClick += (_, _) => app.ShowMain();
        _icon.ForceCreate(false);
        LanguageManager.Changed += OnLanguageChanged;
        UpdateMenu();
    }

    private void OnLanguageChanged() => UpdateMenu();

    private static BitmapImage LoadIcon()
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Monitor.Ui;component/Assets/monitor.ico", UriKind.Absolute);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public void UpdateMenu()
    {
        try
        {
            _showItem.Header = LanguageManager.T("显示主窗口");
            _ballItem.Header = LanguageManager.T("显示悬浮球");
            _ballLockItem.Header = LanguageManager.T("锁定悬浮球位置");
            _ballThroughItem.Header = LanguageManager.T("悬浮球鼠标穿透");
            _pauseItem.Header = LanguageManager.T(_app.Runtime.Scheduler?.Paused == true ? "继续监控" : "暂停监控");
            _themeItem.Header = LanguageManager.T(UiTheme.Mode == UiThemeMode.Dark ? "切换到浅色主题" : "切换到深色主题");
            _configItem.Header = LanguageManager.T("配置编辑…");
            _startupItem.Header = LanguageManager.T("开机自启");
            _exitItem.Header = LanguageManager.T("退出");
            _icon.ToolTipText = LanguageManager.T("LMonitor — 多服务器资源监控");
            _ballItem.IsChecked = _app.IsBallVisible;
            _ballLockItem.IsChecked = _app.BallLocked;
            _ballThroughItem.IsChecked = _app.BallClickThrough;
            _pauseItem.IsChecked = _app.Runtime.Scheduler?.Paused == true;
            _startupItem.IsChecked = StartupManager.IsEnabled;
        }
        catch
        {
            // 菜单更新失败不影响主流程
        }
    }

    public void Notify(string title, string message, bool critical)
    {
        try
        {
            _icon.ShowNotification(title, message, critical ? NotificationIcon.Error : NotificationIcon.Warning);
        }
        catch
        {
            // 系统通知不可用时忽略（Toast 仍会显示）
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { LanguageManager.Changed -= OnLanguageChanged; } catch { }
        try { _icon.Dispose(); } catch { }
    }
}

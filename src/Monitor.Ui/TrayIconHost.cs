using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using H.NotifyIcon;
using H.NotifyIcon.Core;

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
    private bool _disposed;

    public TrayIconHost(MonitorApp app)
    {
        _app = app;

        _showItem = new MenuItem { Header = "显示主窗口" };
        _showItem.Click += (_, _) => app.ShowMain();

        _ballItem = new MenuItem { Header = "显示悬浮球", IsCheckable = true };
        _ballItem.Click += (_, _) => app.ToggleBall();

        _ballLockItem = new MenuItem { Header = "锁定悬浮球位置", IsCheckable = true };
        _ballLockItem.Click += (_, _) =>
        {
            if (!app.IsBallVisible) app.ShowBall(true);
            app.Ball?.ToggleLock();
            UpdateMenu();
        };

        _ballThroughItem = new MenuItem { Header = "悬浮球鼠标穿透", IsCheckable = true };
        _ballThroughItem.Click += (_, _) =>
        {
            if (!app.IsBallVisible) app.ShowBall(true);
            app.Ball?.ToggleClickThrough();
            UpdateMenu();
        };

        _pauseItem = new MenuItem { Header = "暂停监控", IsCheckable = true };
        _pauseItem.Click += (_, _) => { app.TogglePause(); UpdateMenu(); };

        _themeItem = new MenuItem { Header = "切换到浅色主题" };
        _themeItem.Click += (_, _) => { app.ToggleTheme(); UpdateMenu(); };

        _startupItem = new MenuItem { Header = "开机自启", IsCheckable = true };
        _startupItem.Click += (_, _) =>
        {
            StartupManager.SetEnabled(!StartupManager.IsEnabled);
            UpdateMenu();
        };

        var configItem = new MenuItem { Header = "配置编辑…" };
        configItem.Click += (_, _) => app.OpenConfigEditor(null);

        var exitItem = new MenuItem { Header = "退出" };
        exitItem.Click += (_, _) => app.ExitApp();

        var menu = new ContextMenu();
        menu.Items.Add(_showItem);
        menu.Items.Add(_ballItem);
        menu.Items.Add(_ballLockItem);
        menu.Items.Add(_ballThroughItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(_themeItem);
        menu.Items.Add(configItem);
        menu.Items.Add(_startupItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);
        menu.Opened += (_, _) => UpdateMenu();
        UiTheme.StyleMenu(menu);

        _icon = new TaskbarIcon
        {
            IconSource = LoadIcon(),
            ToolTipText = "LMonitor — 多服务器资源监控",
            NoLeftClickDelay = true,
            ContextMenu = menu,
        };
        _icon.TrayLeftMouseUp += (_, _) => app.ShowMain();
        _icon.TrayBalloonTipClicked += (_, _) => app.ShowMain();
        _icon.TrayMouseDoubleClick += (_, _) => app.ShowMain();
        _icon.ForceCreate(false);
        UpdateMenu();
    }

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
            _ballItem.IsChecked = _app.IsBallVisible;
            _ballLockItem.IsChecked = _app.BallLocked;
            _ballThroughItem.IsChecked = _app.BallClickThrough;
            _pauseItem.IsChecked = _app.Runtime.Scheduler?.Paused == true;
            _themeItem.Header = UiTheme.Mode == UiThemeMode.Dark ? "切换到浅色主题" : "切换到深色主题";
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
        try { _icon.Dispose(); } catch { }
    }
}

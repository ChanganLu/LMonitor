using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LMonitor.Core.Alerts;
using LMonitor.Core.Localization;

namespace LMonitor.Ui.Views;

/// <summary>
/// 应用内 Toast：只使用这一个通知弹窗（不再同时调用系统托盘通知，避免出现两个弹窗）。
/// 右下角固定定位，带关闭按钮，按 Success/Warning/Critical 使用绿/黄/红。
/// </summary>
public sealed class ToastWindow : Window
{
    private readonly DispatcherTimer _timer;

    private ToastWindow(string title, string message, Color accent)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Height;
        Width = 380;
        ResizeMode = ResizeMode.NoResize;
        Opacity = 1;

        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 16;
        Top = area.Bottom - 140;

        var stack = new StackPanel();
        stack.Children.Add(new Border
        {
            Height = 3,
            Background = new SolidColorBrush(accent),
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 0, 0, 7),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 40,
        });

        var header = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleText = new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            Foreground = UiTheme.Brush(UiTheme.Text),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var close = new Button
        {
            Content = "✕",
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            Margin = new Thickness(8, 0, 0, 0),
            FontSize = 11,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = UiTheme.Brush(UiTheme.Muted),
            ToolTip = LanguageManager.T("关闭"),
            VerticalAlignment = VerticalAlignment.Top,
        };
        close.Click += (_, _) => CloseToast();
        Grid.SetColumn(close, 1);
        header.Children.Add(titleText);
        header.Children.Add(close);
        stack.Children.Add(header);
        stack.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 11,
            Foreground = UiTheme.Brush(UiTheme.Muted),
            TextWrapping = TextWrapping.Wrap,
        });

        Content = new Border
        {
            Background = UiTheme.Brush(UiTheme.Card),
            BorderBrush = new SolidColorBrush(accent),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 14, 10),
            Width = 360,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 2,
                Opacity = 0.5,
                Color = Colors.Black,
            },
        };
        ((Border)Content).Child = stack;

        Loaded += (_, _) => Dispatcher.BeginInvoke(Position, DispatcherPriority.Background);
        ContentRendered += (_, _) => Position();
        SizeChanged += (_, _) => Position();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _timer.Tick += (_, _) => CloseToast();
    }

    private static ToastWindow? _current;

    public static void Show(string title, string message, AlertLevel level)
    {
        _current?.Close();
        var accent = level switch
        {
            AlertLevel.Success => UiTheme.Green,
            AlertLevel.Critical => UiTheme.Red,
            _ => UiTheme.Yellow,
        };
        var toast = new ToastWindow(title, message, accent);
        _current = toast;
        toast.Show();
        toast._timer.Start();
    }

    private void Position()
    {
        var area = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : 140;
        Left = area.Right - width - 16;
        Top = area.Bottom - height - 16;
    }

    private void CloseToast()
    {
        _timer.Stop();
        if (!IsVisible) return;
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }
}

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace LMonitor.Ui.Views;

/// <summary>右下角自定义 Toast（Windows Toast + 托盘气泡之外的补充，带淡入淡出）。</summary>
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
        SizeToContent = SizeToContent.Height;
        Width = 380;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 100;
        Top = 100;
        Opacity = 1;

        var border = new System.Windows.Controls.Border
        {
            Background = UiTheme.Brush(UiTheme.Card),
            BorderBrush = new SolidColorBrush(accent),
            BorderThickness = new Thickness(0, 0, 0, 0),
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
        var stack = new System.Windows.Controls.StackPanel();
        stack.Children.Add(new System.Windows.Controls.Border
        {
            Height = 3,
            Background = new SolidColorBrush(accent),
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 40,
        });
        stack.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            Foreground = UiTheme.Brush(UiTheme.Text),
            TextWrapping = TextWrapping.Wrap,
        });
        stack.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = message,
            FontSize = 11,
            Foreground = UiTheme.Brush(UiTheme.Muted),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });
        border.Child = stack;
        Content = border;
        MouseLeftButtonUp += (_, _) => Close();
        Loaded += (_, _) => Dispatcher.BeginInvoke(Position, System.Windows.Threading.DispatcherPriority.Background);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _timer.Tick += (_, _) => CloseToast();
    }

    private static ToastWindow? _current;

    public static void Show(string title, string message, bool critical)
    {
        _current?.Close();
        var toast = new ToastWindow(title, message, critical
            ? Color.FromRgb(0xF8, 0x51, 0x49)
            : Color.FromRgb(0xD2, 0x99, 0x22));
        _current = toast;
        toast.Show();
        toast._timer.Start();
    }

    private void Position()
    {
        var area = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : 360;
        var height = ActualHeight > 0 ? ActualHeight : 100;
        Left = area.Right - width - 16;
        Top = area.Bottom - height - 16;
    }

    private void CloseToast()
    {
        _timer.Stop();
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }
}

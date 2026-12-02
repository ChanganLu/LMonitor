using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using OxyPlot;

namespace LMonitor.Ui;

public enum UiThemeMode
{
    Dark,
    Light,
}

/// <summary>
/// 深色/浅色主题。通过修改 Application 资源中同一个 SolidColorBrush 实例的 Color 实现即时切换，
/// 代码里构建的图表/圆环/Source 徽章等使用这里提供的当前调色板。
/// </summary>
public static class UiTheme
{
    public sealed record Palette(
        Color Bg, Color Panel, Color Card, Color CardHover, Color Border, Color Text, Color Muted,
        Color Accent, Color Green, Color Yellow, Color Red, Color Purple, Color Gray,
        Color Input, Color Control, Color ControlHover, Color ControlPressed, Color Popup,
        Color AccentButton, Color AccentButtonBorder,
        Color DemoBg, Color DemoBorder, Color DemoFg,
        Color AgentBadge, Color SshBadge, Color LocalBadge, Color DemoBadge, Color NeutralBadge,
        Color[] Series);

    private static readonly Color[] DarkSeries =
    {
        Color.FromRgb(0x58, 0xA6, 0xFF), Color.FromRgb(0x3F, 0xB9, 0x50), Color.FromRgb(0xD2, 0x99, 0x22),
        Color.FromRgb(0xF8, 0x51, 0x49), Color.FromRgb(0xBC, 0x8C, 0xFF), Color.FromRgb(0x39, 0xC5, 0xCF),
        Color.FromRgb(0xFF, 0x7B, 0x72), Color.FromRgb(0xA5, 0xD6, 0xFF), Color.FromRgb(0x7E, 0xE7, 0x87),
        Color.FromRgb(0xFF, 0xA6, 0x57),
    };

    private static readonly Color[] LightSeries =
    {
        Color.FromRgb(0x09, 0x69, 0xDA), Color.FromRgb(0x1A, 0x7F, 0x37), Color.FromRgb(0x9A, 0x67, 0x00),
        Color.FromRgb(0xCF, 0x22, 0x2E), Color.FromRgb(0x82, 0x50, 0xDF), Color.FromRgb(0x1B, 0x7C, 0x83),
        Color.FromRgb(0xD1, 0x24, 0x2F), Color.FromRgb(0x05, 0x50, 0xAE), Color.FromRgb(0x11, 0x63, 0x29),
        Color.FromRgb(0xBC, 0x4C, 0x00),
    };

    public static readonly Palette Dark = new(
        Bg: Color.FromRgb(0x0D, 0x11, 0x17),
        Panel: Color.FromRgb(0x16, 0x1B, 0x22),
        Card: Color.FromRgb(0x1C, 0x21, 0x28),
        CardHover: Color.FromRgb(0x22, 0x28, 0x31),
        Border: Color.FromRgb(0x30, 0x36, 0x3D),
        Text: Color.FromRgb(0xE6, 0xED, 0xF3),
        Muted: Color.FromRgb(0x8B, 0x94, 0x9E),
        Accent: Color.FromRgb(0x58, 0xA6, 0xFF),
        Green: Color.FromRgb(0x3F, 0xB9, 0x50),
        Yellow: Color.FromRgb(0xD2, 0x99, 0x22),
        Red: Color.FromRgb(0xF8, 0x51, 0x49),
        Purple: Color.FromRgb(0xBC, 0x8C, 0xFF),
        Gray: Color.FromRgb(0x6E, 0x76, 0x81),
        Input: Color.FromRgb(0x0D, 0x11, 0x17),
        Control: Color.FromRgb(0x21, 0x26, 0x2D),
        ControlHover: Color.FromRgb(0x30, 0x36, 0x3D),
        ControlPressed: Color.FromRgb(0x3B, 0x43, 0x4D),
        Popup: Color.FromRgb(0x16, 0x1B, 0x22),
        AccentButton: Color.FromRgb(0x1F, 0x6F, 0xEB),
        AccentButtonBorder: Color.FromRgb(0x38, 0x8B, 0xFD),
        DemoBg: Color.FromRgb(0x3D, 0x2B, 0x00),
        DemoBorder: Color.FromRgb(0xD2, 0x99, 0x22),
        DemoFg: Color.FromRgb(0xE3, 0xB3, 0x41),
        AgentBadge: Color.FromRgb(0x1F, 0x3A, 0x5F),
        SshBadge: Color.FromRgb(0x1F, 0x2E, 0x24),
        LocalBadge: Color.FromRgb(0x2D, 0x2A, 0x1F),
        DemoBadge: Color.FromRgb(0x3A, 0x2D, 0x1F),
        NeutralBadge: Color.FromRgb(0x21, 0x26, 0x2D),
        Series: DarkSeries);

    public static readonly Palette Light = new(
        Bg: Color.FromRgb(0xF6, 0xF8, 0xFA),
        Panel: Color.FromRgb(0xEA, 0xEE, 0xF2),
        Card: Color.FromRgb(0xFF, 0xFF, 0xFF),
        CardHover: Color.FromRgb(0xF3, 0xF4, 0xF6),
        Border: Color.FromRgb(0xD0, 0xD7, 0xDE),
        Text: Color.FromRgb(0x1F, 0x23, 0x28),
        Muted: Color.FromRgb(0x57, 0x60, 0x6A),
        Accent: Color.FromRgb(0x09, 0x69, 0xDA),
        Green: Color.FromRgb(0x1A, 0x7F, 0x37),
        Yellow: Color.FromRgb(0x9A, 0x67, 0x00),
        Red: Color.FromRgb(0xCF, 0x22, 0x2E),
        Purple: Color.FromRgb(0x82, 0x50, 0xDF),
        Gray: Color.FromRgb(0x6E, 0x77, 0x81),
        Input: Color.FromRgb(0xFF, 0xFF, 0xFF),
        Control: Color.FromRgb(0xF6, 0xF8, 0xFA),
        ControlHover: Color.FromRgb(0xEA, 0xEE, 0xF2),
        ControlPressed: Color.FromRgb(0xD0, 0xD7, 0xDE),
        Popup: Color.FromRgb(0xFF, 0xFF, 0xFF),
        AccentButton: Color.FromRgb(0x09, 0x69, 0xDA),
        AccentButtonBorder: Color.FromRgb(0x09, 0x69, 0xDA),
        DemoBg: Color.FromRgb(0xFF, 0xF8, 0xC5),
        DemoBorder: Color.FromRgb(0xD4, 0xA7, 0x2C),
        DemoFg: Color.FromRgb(0x7D, 0x4E, 0x00),
        AgentBadge: Color.FromRgb(0xDD, 0xF4, 0xFF),
        SshBadge: Color.FromRgb(0xDA, 0xFB, 0xE1),
        LocalBadge: Color.FromRgb(0xFF, 0xF8, 0xC5),
        DemoBadge: Color.FromRgb(0xFF, 0xF1, 0xE5),
        NeutralBadge: Color.FromRgb(0xF6, 0xF8, 0xFA),
        Series: LightSeries);

    public static UiThemeMode Mode { get; private set; } = UiThemeMode.Dark;
    public static Palette Current => Mode == UiThemeMode.Light ? Light : Dark;
    public static event Action? Changed;

    public static Color Bg => Current.Bg;
    public static Color Panel => Current.Panel;
    public static Color Card => Current.Card;
    public static Color CardHover => Current.CardHover;
    public static Color Border => Current.Border;
    public static Color Text => Current.Text;
    public static Color Muted => Current.Muted;
    public static Color Accent => Current.Accent;
    public static Color Green => Current.Green;
    public static Color Yellow => Current.Yellow;
    public static Color Red => Current.Red;
    public static Color Purple => Current.Purple;
    public static Color Gray => Current.Gray;
    public static Color Input => Current.Input;
    public static Color Control => Current.Control;
    public static Color ControlHover => Current.ControlHover;
    public static Color ControlPressed => Current.ControlPressed;
    public static Color Popup => Current.Popup;
    public static Color DemoBg => Current.DemoBg;
    public static Color DemoBorder => Current.DemoBorder;
    public static Color DemoFg => Current.DemoFg;
    public static Color AgentBadge => Current.AgentBadge;
    public static Color SshBadge => Current.SshBadge;
    public static Color LocalBadge => Current.LocalBadge;
    public static Color DemoBadge => Current.DemoBadge;
    public static Color NeutralBadge => Current.NeutralBadge;

    public static Color SeriesColor(int index)
    {
        var series = Current.Series;
        return series[((index % series.Length) + series.Length) % series.Length];
    }

    public static SolidColorBrush Brush(Color color) => new(color);

    public static OxyColor Oxy(Color color) => OxyColor.FromArgb(color.A, color.R, color.G, color.B);

    /// <summary>右键菜单/托盘菜单在 popup 中不继承窗口样式，需要显式套用主题菜单样式。</summary>
    public static void StyleMenu(ContextMenu menu)
    {
        var app = Application.Current;
        if (app == null) return;
        if (app.TryFindResource("MenuContextStyle") is Style menuStyle) menu.Style = menuStyle;
        foreach (var item in menu.Items)
        {
            if (item is MenuItem menuItem && app.TryFindResource("MenuItemStyle") is Style itemStyle)
            {
                menuItem.Style = itemStyle;
            }
            else if (item is Separator separator && app.TryFindResource("MenuSeparatorStyle") is Style separatorStyle)
            {
                separator.Style = separatorStyle;
            }
        }
    }

    public static bool Apply(string? theme)
    {
        var mode = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase) ? UiThemeMode.Light : UiThemeMode.Dark;
        Apply(mode);
        return mode == UiThemeMode.Light;
    }

    private static readonly string[] ResourceKeys =
    {
        "BgBrush", "PanelBrush", "CardBrush", "CardHoverBrush", "BorderBrush", "TextBrush", "MutedBrush",
        "AccentBrush", "GreenBrush", "YellowBrush", "RedBrush", "PurpleBrush", "GrayBrush", "InputBrush",
        "ControlBrush", "ControlHoverBrush", "ControlPressedBrush", "PopupBrush", "AccentButtonBrush",
        "AccentButtonBorderBrush", "DemoBannerBackgroundBrush", "DemoBannerBorderBrush", "DemoBannerForegroundBrush",
    };

    private static bool _windowsHooked;

    /// <summary>
    /// 主题画刷必须是非冻结的共享实例才能就地切换颜色。WPF 在加载 ResourceDictionary 时会冻结
    /// StaticResource 画刷；这里在任何窗口创建前替换为可写实例。必须在合并 Theme.xaml 之后、创建窗口之前调用。
    /// </summary>
    public static void PrepareResources()
    {
        var app = Application.Current;
        if (app == null) return;
        foreach (var key in ResourceKeys)
        {
            if (app.TryFindResource(key) is SolidColorBrush brush)
            {
                // 无条件替换：BAML 加载的画刷可能在首次使用时被冻结，不能就地改色。
                app.Resources[key] = new SolidColorBrush(brush.Color);
            }
        }
        if (_windowsHooked) return;
        _windowsHooked = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window) ApplyTitleBar(window);
            }));
    }

    public static void Apply(UiThemeMode mode)
    {
        Mode = mode;
        UpdateResources();
        ApplyTitleBarAll();
        try { Changed?.Invoke(); } catch { }
    }

    private static void ApplyTitleBarAll()
    {
        var app = Application.Current;
        if (app == null) return;
        foreach (Window window in app.Windows) ApplyTitleBar(window);
    }

    private static void ApplyTitleBar(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            var dark = Mode == UiThemeMode.Dark ? 1 : 0;
            // DWMWA_USE_IMMERSIVE_DARK_MODE = 20（Win10 1809+；旧版本为 19）
            if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
            }
        }
        catch
        {
            // DWM 不可用时保留系统标题栏
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void UpdateResources()
    {
        var app = Application.Current;
        if (app == null) return;
        var p = Current;
        Set(app, "BgBrush", p.Bg);
        Set(app, "PanelBrush", p.Panel);
        Set(app, "CardBrush", p.Card);
        Set(app, "CardHoverBrush", p.CardHover);
        Set(app, "BorderBrush", p.Border);
        Set(app, "TextBrush", p.Text);
        Set(app, "MutedBrush", p.Muted);
        Set(app, "AccentBrush", p.Accent);
        Set(app, "GreenBrush", p.Green);
        Set(app, "YellowBrush", p.Yellow);
        Set(app, "RedBrush", p.Red);
        Set(app, "PurpleBrush", p.Purple);
        Set(app, "GrayBrush", p.Gray);
        Set(app, "InputBrush", p.Input);
        Set(app, "ControlBrush", p.Control);
        Set(app, "ControlHoverBrush", p.ControlHover);
        Set(app, "ControlPressedBrush", p.ControlPressed);
        Set(app, "PopupBrush", p.Popup);
        Set(app, "AccentButtonBrush", p.AccentButton);
        Set(app, "AccentButtonBorderBrush", p.AccentButtonBorder);
        Set(app, "DemoBannerBackgroundBrush", p.DemoBg);
        Set(app, "DemoBannerBorderBrush", p.DemoBorder);
        Set(app, "DemoBannerForegroundBrush", p.DemoFg);
    }

    private static void Set(Application app, string key, Color color)
    {
        if (app.TryFindResource(key) is SolidColorBrush brush && !brush.IsFrozen)
        {
            brush.Color = color;
        }
        else
        {
            app.Resources[key] = new SolidColorBrush(color);
        }
    }
}

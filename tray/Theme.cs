using System.Drawing;
using Microsoft.Win32;

namespace BloodBarTray;

/// <summary>托盘配色（Argus 风格深 / 浅两套，跟随系统应用主题）</summary>
public sealed class Palette
{
    public Color Bg, Panel, Panel2, HeadBg, ChartBg, PanelActive, Line, LineStrong;
    public Color Text, Muted;
    internal Color QuotaUsed, QuotaToday;
    public Color Green, Orange, Red, Blue;
    public Color Grid, Tick, Unit, TipBg, TipBorder, BarDim;

    public Color ErrBg, ErrBorder, ErrText, WarnBg, WarnBorder, WarnText;

    // 任务栏监控组件底色（比面板略浅，贴合任务栏视觉）
    public Color WidgetBg, WidgetHoverBg;

    // 窗口 1px 外框（避免与其它深色窗口糊在一起）与内圈极淡高光
    public Color WinBorder;
    public Color WinGlow;

    public static Color Hex(string hex) => ColorTranslator.FromHtml(hex);

    public static Color Rgba(double r, double g, double b, double a) =>
        Color.FromArgb((int)Math.Round(a * 255), (int)r, (int)g, (int)b);

    private static Palette? _dark;
    private static Palette? _light;

    public static Palette Dark => _dark ??= new Palette
    {
        // 提亮一档的深色主题（对齐 prototype/tray-v3.html）：面板 #26282e / 卡片 #202227 / 控件 #30333a
        Bg = Hex("#202227"), // 卡片底色
        Panel = Hex("#26282e"), // 窗口底色
        Panel2 = Hex("#30333a"), // 控件 / 输入框 / 列表项
        HeadBg = Hex("#26282e"),
        ChartBg = Hex("#202227"), // 图表卡片底（与卡片同色）
        PanelActive = Hex("#3b3f48"),
        Line = Hex("#383c45"),
        LineStrong = Hex("#505662"),
        QuotaUsed = Hex("#51565f"),
        QuotaToday = Hex("#899099"),
        Text = Hex("#f1f2f4"),
        Muted = Hex("#969ca7"),
        Green = Hex("#3ddc97"),
        Orange = Hex("#f5a524"),
        Red = Hex("#f2565a"),
        Blue = Hex("#59b8ff"),
        Grid = Hex("#383c45"),
        Tick = Hex("#8a919d"),
        Unit = Hex("#6f7682"),
        TipBg = Hex("#141519"),
        TipBorder = Hex("#505662"),
        BarDim = Color.FromArgb(120, 61, 220, 151),
        ErrBg = Rgba(242, 86, 90, .12),
        ErrBorder = Rgba(242, 86, 90, .36),
        ErrText = Hex("#ffb9bb"),
        WarnBg = Rgba(245, 165, 36, .12),
        WarnBorder = Rgba(245, 165, 36, .36),
        WarnText = Hex("#ffd591"),
        WidgetBg = Hex("#30333a"),
        WidgetHoverBg = Hex("#3b3f48"),
        WinBorder = Hex("#565d6a"),
        WinGlow = Rgba(255, 255, 255, .04),
    };

    public static Palette Light => _light ??= new Palette
    {
        Bg = Hex("#f0f2f5"), // 卡片底色
        Panel = Hex("#f7f8fa"), // 窗口底色
        Panel2 = Hex("#ebedf1"),
        HeadBg = Hex("#f7f8fa"),
        ChartBg = Hex("#f0f2f5"),
        PanelActive = Hex("#dfe3e9"),
        Line = Hex("#e2e5ea"),
        LineStrong = Hex("#c2c8d2"),
        QuotaUsed = Hex("#d4d9df"),
        QuotaToday = Hex("#929aa5"),
        Text = Hex("#1a1c20"),
        Muted = Hex("#6a717c"),
        Green = Hex("#10a36d"),
        Orange = Hex("#cc7a05"),
        Red = Hex("#d92d20"),
        Blue = Hex("#2b7de0"),
        Grid = Hex("#e2e5ea"),
        Tick = Hex("#6a717c"),
        Unit = Hex("#8c939e"),
        TipBg = Hex("#ffffff"),
        TipBorder = Hex("#c2c8d2"),
        BarDim = Color.FromArgb(100, 16, 163, 109),
        ErrBg = Rgba(217, 45, 32, .07),
        ErrBorder = Rgba(217, 45, 32, .30),
        ErrText = Hex("#b42318"),
        WarnBg = Rgba(204, 122, 5, .09),
        WarnBorder = Rgba(204, 122, 5, .34),
        WarnText = Hex("#8f3d0a"),
        WidgetBg = Hex("#f7f8fa"),
        WidgetHoverBg = Hex("#ffffff"),
        WinBorder = Hex("#b8c0cc"),
        WinGlow = Rgba(0, 0, 0, .03),
    };

    /// <summary>跟随 Windows 应用主题（AppsUseLightTheme：1 浅色 / 0 深色）</summary>
    public static bool IsSystemLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var v = key?.GetValue("AppsUseLightTheme");
            if (v is int i) return i != 0;
        }
        catch
        {
            // 读取失败按浅色处理
        }

        return true;
    }

    /// <summary>Windows 任务栏主题（SystemUsesLightTheme：1 浅色 / 0 深色），与应用主题（AppsUseLightTheme）互相独立</summary>
    public static bool IsSystemTaskbarLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var v = key?.GetValue("SystemUsesLightTheme");
            if (v is int i) return i != 0;
        }
        catch
        {
            // 读取失败时退回应用主题
        }

        return IsSystemLight();
    }

    /// <summary>任务栏组件配色：跟随任务栏自身深浅（深色任务栏不会出现白块）</summary>
    public static Palette ForTaskbar()
    {
        if (ForceLight.HasValue) return ForceLight.Value ? Light : Dark;
        return IsSystemTaskbarLight() ? Light : Dark;
    }

    public const string ThemeSystem = "system";
    public const string ThemeLight = "light";
    public const string ThemeDark = "dark";

    /// <summary>非法值统一回退为深色（默认主题）</summary>
    public static string NormalizeTheme(string? theme) =>
        theme == ThemeLight || theme == ThemeSystem ? theme : ThemeDark;

    /// <summary>当前主题设置（system / light / dark，默认 dark），由 TrayContext 在状态变化时写入</summary>
    public static string ThemeSetting = ThemeDark;

    /// <summary>预览/测试用：强制指定深浅主题（优先于 ThemeSetting）</summary>
    public static bool? ForceLight;

    public static Palette Current(bool? light = null)
    {
        if (light.HasValue) return light.Value ? Light : Dark;
        if (ForceLight.HasValue) return ForceLight.Value ? Light : Dark;
        if (ThemeSetting == ThemeLight) return Light;
        if (ThemeSetting == ThemeDark) return Dark;
        return IsSystemLight() ? Light : Dark;
    }

    public Color Tier(int? pct)
    {
        if (pct == null) return Line;
        return pct >= 50 ? Green : pct >= 20 ? Orange : Red;
    }
}
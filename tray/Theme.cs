using System.Drawing;
using Microsoft.Win32;

namespace BloodBarTray;

/// <summary>托盘配色（Argus 风格深 / 浅两套，跟随系统应用主题）</summary>
public sealed class Palette
{
    public Color Bg, Panel, Panel2, HeadBg, ChartBg, PanelActive, Line, LineStrong;
    public Color Text, Muted;
    public Color Green, Orange, Red, Blue;
    public Color Grid, Tick, Unit, TipBg, TipBorder, BarDim;
    public Color ErrBg, ErrBorder, ErrText, WarnBg, WarnBorder, WarnText;
    // 任务栏监控组件底色（比面板略浅，贴合任务栏视觉）
    public Color WidgetBg, WidgetHoverBg;

    public static Color Hex(string hex) => ColorTranslator.FromHtml(hex);
    public static Color Rgba(double r, double g, double b, double a) =>
        Color.FromArgb((int)Math.Round(a * 255), (int)r, (int)g, (int)b);

    private static Palette? _dark;
    private static Palette? _light;

    public static Palette Dark => _dark ??= new Palette
    {
        // 参考 Argus：中性深灰底、极淡分隔线、白色主文字 + 灰色次要文字，强调色只用于数据
        Bg = Hex("#1b1c20"),
        Panel = Hex("#1e1f23"),
        Panel2 = Hex("#282a2f"),
        HeadBg = Hex("#1e1f23"),
        ChartBg = Hex("#1e1f23"),
        PanelActive = Hex("#32353c"),
        Line = Hex("#2c2e34"),
        LineStrong = Hex("#43464f"),
        Text = Hex("#f1f2f4"),
        Muted = Hex("#8c9199"),
        Green = Hex("#3ddc97"),
        Orange = Hex("#f5a524"),
        Red = Hex("#f2565a"),
        Blue = Hex("#59b8ff"),
        Grid = Hex("#2a2c32"),
        Tick = Hex("#7d838c"),
        Unit = Hex("#666b74"),
        TipBg = Hex("#141519"),
        TipBorder = Hex("#3f434c"),
        BarDim = Color.FromArgb(120, 61, 220, 151),
        ErrBg = Rgba(242, 86, 90, .12),
        ErrBorder = Rgba(242, 86, 90, .36),
        ErrText = Hex("#ffb9bb"),
        WarnBg = Rgba(245, 165, 36, .12),
        WarnBorder = Rgba(245, 165, 36, .36),
        WarnText = Hex("#ffd591"),
        WidgetBg = Hex("#2e3138"),
        WidgetHoverBg = Hex("#3a3e47"),
    };

    public static Palette Light => _light ??= new Palette
    {
        Bg = Hex("#eef0f3"),
        Panel = Hex("#f7f8fa"),
        Panel2 = Hex("#ebedf1"),
        HeadBg = Hex("#f7f8fa"),
        ChartBg = Hex("#f7f8fa"),
        PanelActive = Hex("#e0e3e9"),
        Line = Hex("#e2e5ea"),
        LineStrong = Hex("#c7ccd5"),
        Text = Hex("#1a1c20"),
        Muted = Hex("#6a717c"),
        Green = Hex("#10a36d"),
        Orange = Hex("#cc7a05"),
        Red = Hex("#d92d20"),
        Blue = Hex("#2b7de0"),
        Grid = Hex("#e4e7ec"),
        Tick = Hex("#6a717c"),
        Unit = Hex("#8c939e"),
        TipBg = Hex("#ffffff"),
        TipBorder = Hex("#c7ccd5"),
        BarDim = Color.FromArgb(100, 16, 163, 109),
        ErrBg = Rgba(217, 45, 32, .07),
        ErrBorder = Rgba(217, 45, 32, .30),
        ErrText = Hex("#b42318"),
        WarnBg = Rgba(204, 122, 5, .09),
        WarnBorder = Rgba(204, 122, 5, .34),
        WarnText = Hex("#8f3d0a"),
        WidgetBg = Hex("#f7f8fa"),
        WidgetHoverBg = Hex("#ffffff"),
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

    /// <summary>非法值统一回退为跟随系统</summary>
    public static string NormalizeTheme(string? theme) =>
        theme == ThemeLight || theme == ThemeDark ? theme : ThemeSystem;

    /// <summary>当前主题设置（system / light / dark），由 TrayContext 在状态变化时写入</summary>
    public static string ThemeSetting = ThemeSystem;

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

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

    public static Color Hex(string hex) => ColorTranslator.FromHtml(hex);
    public static Color Rgba(double r, double g, double b, double a) =>
        Color.FromArgb((int)Math.Round(a * 255), (int)r, (int)g, (int)b);

    private static Palette? _dark;
    private static Palette? _light;

    public static Palette Dark => _dark ??= new Palette
    {
        Bg = Hex("#17181c"),
        Panel = Hex("#222428"),
        Panel2 = Hex("#2b2e34"),
        HeadBg = Hex("#222428"),
        ChartBg = Hex("#1a1c20"),
        PanelActive = Hex("#343740"),
        Line = Hex("#34373e"),
        LineStrong = Hex("#4b4f59"),
        Text = Hex("#eef0f3"),
        Muted = Hex("#8f949f"),
        Green = Hex("#34d399"),
        Orange = Hex("#f5a524"),
        Red = Hex("#f04d4d"),
        Blue = Hex("#5aa9ff"),
        Grid = Hex("#2c2f35"),
        Tick = Hex("#7c828d"),
        Unit = Hex("#646a75"),
        TipBg = Hex("#101114"),
        TipBorder = Hex("#4a4e58"),
        BarDim = Color.FromArgb(128, 52, 211, 153),
        ErrBg = Rgba(240, 77, 77, .12),
        ErrBorder = Rgba(240, 77, 77, .4),
        ErrText = Hex("#ffb4b4"),
        WarnBg = Rgba(245, 165, 36, .12),
        WarnBorder = Rgba(245, 165, 36, .42),
        WarnText = Hex("#ffd591"),
    };

    public static Palette Light => _light ??= new Palette
    {
        Bg = Hex("#eceef2"),
        Panel = Hex("#ffffff"),
        Panel2 = Hex("#eef1f5"),
        HeadBg = Hex("#f6f7f9"),
        ChartBg = Hex("#f6f7f9"),
        PanelActive = Hex("#e2e6ed"),
        Line = Hex("#d5dae3"),
        LineStrong = Hex("#b6bfcc"),
        Text = Hex("#1a1d23"),
        Muted = Hex("#667085"),
        Green = Hex("#12a36c"),
        Orange = Hex("#cf7a05"),
        Red = Hex("#d92d20"),
        Blue = Hex("#2b7de0"),
        Grid = Hex("#d5dae3"),
        Tick = Hex("#667085"),
        Unit = Hex("#8a93a3"),
        TipBg = Hex("#ffffff"),
        TipBorder = Hex("#c3cad6"),
        BarDim = Color.FromArgb(107, 18, 163, 108),
        ErrBg = Rgba(217, 45, 32, .08),
        ErrBorder = Rgba(217, 45, 32, .32),
        ErrText = Hex("#b42318"),
        WarnBg = Rgba(207, 122, 5, .10),
        WarnBorder = Rgba(207, 122, 5, .38),
        WarnText = Hex("#93370d"),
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

    /// <summary>预览/测试用：强制指定深浅主题</summary>
    public static bool? ForceLight;

    public static Palette Current(bool? light = null) => (light ?? ForceLight ?? IsSystemLight()) ? Light : Dark;

    public Color Tier(int? pct)
    {
        if (pct == null) return Line;
        return pct >= 50 ? Green : pct >= 20 ? Orange : Red;
    }
}

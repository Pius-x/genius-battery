using System.Drawing;
using Microsoft.Win32;

namespace BloodBarTray;

/// <summary>配色（与扩展 popup.css 的深 / 浅两套变量一致）</summary>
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
        Bg = Hex("#15161a"),
        Panel = Hex("#24262c"),
        Panel2 = Hex("#2c2f36"),
        HeadBg = Hex("#262931"),
        ChartBg = Hex("#1c1e24"),
        PanelActive = Hex("#33363f"),
        Line = Hex("#3a3d46"),
        LineStrong = Hex("#555a66"),
        Text = Hex("#e8eaee"),
        Muted = Hex("#9aa0ab"),
        Green = Hex("#34d399"),
        Orange = Hex("#f5a524"),
        Red = Hex("#f04d4d"),
        Blue = Hex("#5aa9ff"),
        Grid = Hex("#3a3d46"),
        Tick = Hex("#7d8490"),
        Unit = Hex("#6c737f"),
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

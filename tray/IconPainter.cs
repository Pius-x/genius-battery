using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace BloodBarTray;

/// <summary>
/// 托盘图标：两种样式可选（设置 → 通用 → 托盘图标）
/// · app（默认）：直接使用浏览器扩展的静态图标（嵌入资源 icon32.png）
/// · ring：环形剩余百分比，与浏览器扩展工具栏动态图标（action-icon.js）同一套画法
/// </summary>
public static class IconPainter
{
    private const string IconResourceName = "BloodBarTray.icon32.png";

    private static readonly Color RingTrack = Palette.Hex("#4a4e58");
    private static readonly Color RingEmpty = Palette.Hex("#8b909a");
    private static readonly Color RingExhaustedTrack = Palette.Hex("#9a2f2f");
    private static readonly Color RingCenter = Palette.Hex("#26282e");
    private static readonly Color RingFail = Palette.Hex("#f2565a");
    private static readonly Color RingGreen = Palette.Hex("#3ddc97");
    private static readonly Color RingOrange = Palette.Hex("#f5a524");
    private static readonly Color RingRed = Palette.Hex("#f2565a");

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>额度档位色（与扩展 / 仪表盘同一口径，供其它模块复用）</summary>
    public static Color TierColor(int pct) =>
        pct >= 50 ? Palette.Hex("#34d399") : pct >= 20 ? Palette.Hex("#f5a524") : Palette.Hex("#f04d4d");

    /// <summary>
    /// 创建托盘 / 窗体内存图标（调用方负责 Dispose）。
    /// style 缺省或 app：扩展同款静态图标；ring：环形剩余百分比（按当前 DPI 的小图标尺寸原生绘制）。
    /// </summary>
    public static Icon Create(ActionState st, string? style = null)
    {
        if (TrayIconStyles.Normalize(style) == TrayIconStyles.Ring)
            return CreateRing(st);
        return CreateAppIcon();
    }

    private static Icon CreateAppIcon()
    {
        using var stream = typeof(IconPainter).Assembly.GetManifestResourceStream(IconResourceName)
            ?? throw new InvalidOperationException("缺少嵌入图标资源：" + IconResourceName);
        using var bmp = new Bitmap(stream);
        return FromBitmap(bmp);
    }

    private static Icon CreateRing(ActionState st)
    {
        var size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        using var bmp = DrawRingBitmap(st, size);
        return FromBitmap(bmp);
    }

    private static Icon FromBitmap(Bitmap bmp)
    {
        var h = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(h);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(h);
        }
    }

    /// <summary>按 action-icon.js 口径绘制环形图标位图：外径贴满、环宽 11.5%、内盘 + 数字 + 档位色</summary>
    public static Bitmap DrawRingBitmap(ActionState st, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        var cx = size / 2f;
        var cy = size / 2f;
        var lw = size * 0.115f;
        var r = size / 2f - lw / 2f;

        // 深色内盘：保证白色数字在浅色 / 深色任务栏上都清晰可读
        if (st.Kind != IconKind.Unconfigured)
        {
            using var center = new SolidBrush(RingCenter);
            g.FillEllipse(center, 0, 0, size, size);
        }

        // 轨道环
        var trackColor = st.Kind == IconKind.Unconfigured ? RingEmpty
            : st.Kind == IconKind.Exhausted ? RingExhaustedTrack
            : RingTrack;
        using (var track = new Pen(trackColor, lw))
            g.DrawEllipse(track, cx - r, cy - r, r * 2f, r * 2f);

        if (st.Kind == IconKind.Unconfigured) return bmp;

        // 进度圆弧（顶部 12 点方向顺时针）
        if (st.ArcPct > 0)
        {
            var arcColor = st.Kind == IconKind.Ok ? RingTier(st.Pct ?? 0) : RingFail;
            using var arc = new Pen(arcColor, lw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, cx - r, cy - r, r * 2f, r * 2f, -90f, st.ArcPct / 100f * 360f);
        }

        // 中心数字 / !（1–2 位 = 0.66×尺寸，3 位 = 0.43×尺寸，! = 0.72×尺寸）
        var text = st.IconText;
        if (string.IsNullOrEmpty(text)) return bmp;
        var fontSize = text.Length >= 3 ? size * 0.43f : text == "!" ? size * 0.72f : size * 0.66f;
        using var family = new FontFamily("Segoe UI");
        using var path = new GraphicsPath();
        path.AddString(text, family, (int)FontStyle.Bold, fontSize, PointF.Empty, StringFormat.GenericTypographic);
        var b = path.GetBounds();
        using (var m = new Matrix())
        {
            // 字形视觉中心对齐圆心，并像 canvas textBaseline=middle 那样略微下移
            m.Translate(cx - b.X - b.Width / 2f, cy - b.Y - b.Height / 2f + size * 0.03f);
            path.Transform(m);
        }
        using var white = new SolidBrush(Color.White);
        g.FillPath(white, path);
        return bmp;
    }

    private static Color RingTier(int pct) => pct >= 50 ? RingGreen : pct >= 20 ? RingOrange : RingRed;
}

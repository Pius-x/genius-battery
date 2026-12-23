using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace BloodBarTray;

/// <summary>
/// 托盘图标：两种样式可选（设置 → 通用 → 托盘图标）
/// · app（默认）：统一应用图标（青绿渐变 + 电池波形；嵌入多尺寸 ico，按目标像素尺寸取帧）
/// · ring：环形剩余百分比，与浏览器扩展工具栏动态图标（action-icon.js）同一套画法
/// </summary>
public static class IconPainter
{
    private const string IconResourceName = "BloodBarTray.icon.ico";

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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    /// <summary>托盘通知区图标像素尺寸：16 逻辑 px × 任务栏 DPI（120 DPI → 20px），缩放到系统实际显示尺寸才不会发糊</summary>
    private static int DefaultTrayIconSize()
    {
        var size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        var hTaskbar = FindWindow("Shell_TrayWnd", null);
        if (hTaskbar != IntPtr.Zero)
        {
            var dpi = (int)GetDpiForWindow(hTaskbar);
            if (dpi > 0)
            {
                var scaled = (int)Math.Round(16 * dpi / 96.0);
                if (scaled > size) size = scaled;
            }
        }
        return size;
    }

    /// <summary>额度档位色（与扩展 / 仪表盘同一口径，供其它模块复用）</summary>
    public static Color TierColor(int pct) =>
        pct >= 50 ? Palette.Hex("#34d399") : pct >= 20 ? Palette.Hex("#f5a524") : Palette.Hex("#f04d4d");

    /// <summary>
    /// 创建托盘 / 窗体内存图标（调用方负责 Dispose）。
    /// style 缺省或 app：统一应用图标（从多尺寸 ico 按目标像素尺寸取帧）；ring：环形剩余百分比。
    /// size ≤ 0 时按当前系统小图标尺寸（托盘通知区）；窗口图标传 32、预览传更大尺寸。
    /// </summary>
    public static Icon Create(ActionState st, string? style = null, int size = 0)
    {
        if (TrayIconStyles.Normalize(style) == TrayIconStyles.Ring)
            return CreateRing(st, size);
        return CreateAppIcon(size);
    }

    /// <summary>按指定像素尺寸取应用图标位图（设置页 16px 预览等，按目标尺寸取帧保持清晰）</summary>
    public static Bitmap GetAppIconBitmap(int size)
    {
        using var icon = CreateAppIcon(size);
        return icon.ToBitmap();
    }

    private static Icon CreateAppIcon(int size)
    {
        if (size <= 0) size = DefaultTrayIconSize();
        using var stream = typeof(IconPainter).Assembly.GetManifestResourceStream(IconResourceName)
            ?? throw new InvalidOperationException("缺少嵌入图标资源：" + IconResourceName);
        return new Icon(stream, size, size);
    }

    private static Icon CreateRing(ActionState st, int size)
    {
        if (size <= 0) size = DefaultTrayIconSize();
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

        // 中心数字 / !（按位数缩放，给内盘留出边距：1 位 / `!` = 0.64×尺寸，2 位 = 0.60×尺寸，3 位 = 0.40×尺寸）
        var text = st.IconText;
        if (string.IsNullOrEmpty(text)) return bmp;
        var fontSize = size * 0.64f;
        if (text.Length >= 3) fontSize = size * 0.40f;
        else if (text.Length == 2) fontSize = size * 0.60f;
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

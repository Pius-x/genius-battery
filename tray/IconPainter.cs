using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace BloodBarTray;

/// <summary>托盘图标：方案 C 圆环 + 中心数字（与扩展 src/action-icon.js 同绘制口径）</summary>
public static class IconPainter
{
    private static readonly Color TrackColor = Palette.Hex("#4a4e58");
    private static readonly Color EmptyRingColor = Palette.Hex("#8b909a");
    private static readonly Color FailColor = Palette.Hex("#f04d4d");
    private static readonly Color ExhaustedTrackColor = Palette.Hex("#9a2f2f");
    private static readonly Color CenterBg = Palette.Hex("#24262c");

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Color TierColor(int pct) =>
        pct >= 50 ? Palette.Hex("#34d399") : pct >= 20 ? Palette.Hex("#f5a524") : Palette.Hex("#f04d4d");

    public static Icon Create(ActionState st)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Draw(g, size, st);
        }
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

    private static void Draw(Graphics g, int size, ActionState st)
    {
        float cx = size / 2f, cy = size / 2f;
        var lw = size * 0.115f;
        var r = size / 2f - lw / 2f;

        if (st.Kind != IconKind.Unconfigured)
        {
            using var bg = new SolidBrush(CenterBg);
            g.FillEllipse(bg, cx - size / 2f, cy - size / 2f, size, size);
        }

        var trackColor = st.Kind switch
        {
            IconKind.Unconfigured => EmptyRingColor,
            IconKind.Exhausted => ExhaustedTrackColor,
            _ => TrackColor,
        };
        using (var tp = new Pen(trackColor, lw))
        {
            g.DrawEllipse(tp, cx - r, cy - r, r * 2, r * 2);
        }

        if (st.Kind == IconKind.Unconfigured) return;

        if (st.ArcPct > 0)
        {
            var color = st.Kind == IconKind.Ok
                ? TierColor(st.Pct ?? 0)
                : FailColor;
            using var ap = new Pen(color, lw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(ap, cx - r, cy - r, r * 2, r * 2, -90f, (float)(st.ArcPct / 100.0 * 360.0));
        }

        if (st.IconText.Length > 0)
        {
            var fontSize = st.IconText.Length >= 3 ? size * 0.43f : st.IconText == "!" ? size * 0.72f : size * 0.66f;
            using var font = new Font("Microsoft YaHei UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            };
            using var white = new SolidBrush(Color.White);
            g.DrawString(st.IconText, font, white, new RectangleF(0, size * 0.06f, size, size), sf);
        }
    }
}

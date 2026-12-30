using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace BloodBarTray;

public static class DrawUtil
{
    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.01f)
        {
            path.AddRectangle(r);
            return path;
        }

        var arc = new RectangleF(r.X, r.Y, d, d);
        path.AddArc(arc, 180, 90);
        arc.X = r.Right - d;
        path.AddArc(arc, 270, 90);
        arc.Y = r.Bottom - d;
        path.AddArc(arc, 0, 90);
        arc.X = r.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>仅左侧两角为圆角的矩形路径（右侧为直边，用于贴右缘的「半边」控件）</summary>
    public static GraphicsPath LeftRoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.01f)
        {
            path.AddRectangle(r);
            return path;
        }

        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddLine(r.X + d / 2f, r.Y, r.Right, r.Y);
        path.AddLine(r.Right, r.Y, r.Right, r.Bottom);
        path.AddLine(r.Right, r.Bottom, r.X + d / 2f, r.Bottom);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRound(Graphics g, RectangleF r, float radius, Color color)
    {
        using var path = RoundRect(r, radius);
        using var b = new SolidBrush(color);
        g.FillPath(b, path);
    }

    public static void DrawRound(Graphics g, RectangleF r, float radius, Color color, float width = 1f)
    {
        using var path = RoundRect(r, radius);
        using var p = new Pen(color, width);
        g.DrawPath(p, path);
    }

    public static void InitGraphics(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    /// <summary>中文界面字体（微软雅黑）</summary>
    public static Font Font(float sizePx, FontStyle style = FontStyle.Regular) =>
        new("Microsoft YaHei UI", sizePx, style, GraphicsUnit.Pixel);

    /// <summary>数字 / 金额字体（Segoe UI，数字更清晰简洁）</summary>
    public static Font NumFont(float sizePx, FontStyle style = FontStyle.Regular) =>
        new("Segoe UI", sizePx, style, GraphicsUnit.Pixel);

    public static StringFormat Typo(StringAlignment align = StringAlignment.Near) =>
        new(StringFormat.GenericTypographic)
        {
            Alignment = align,
            LineAlignment = StringAlignment.Near,
            FormatFlags = StringFormatFlags.NoWrap,
        };

    /// <summary>
    /// 窗口外框（方案 A：完整 1px 包边）：整窗先铺边框色，再内缩 1px 以 radius-1 的圆角填充面板底色，
    /// 圆角处描边连续均匀，不再出现「Region 硬裁剪把描边切半」的割裂。调用方需已完成 DPI 缩放，
    /// 坐标为逻辑像素；窗口 Region 应使用同一 radius 的圆角矩形。
    /// </summary>
    public static void DrawWindowFrame(Graphics g, float w, float h, float radius, Color border, Color panel,
        Color? glow = null)
    {
        g.Clear(border);
        FillRound(g, new RectangleF(1f, 1f, w - 2f, h - 2f), Math.Max(0f, radius - 1f), panel);
        if (glow is { A: > 0 } inner)
            DrawRound(g, new RectangleF(2f, 2f, w - 4f, h - 4f), Math.Max(0f, radius - 2f), inner, 1f);
    }

    /// <summary>
    /// 按最大像素宽度把文本折成多行（逐字符折行，保留原文中的换行；maxLines > 0 时超出部分截断并在末行加省略号）。
    /// 用于错误提示气泡：错误信息可能很长（HTTP 报错 / URL），需要多行完整展示。
    /// </summary>
    public static List<string> WrapLines(string text, Font font, float maxWidth, int maxLines = 0)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;
        foreach (var para in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var cur = "";
            foreach (var ch in para)
            {
                var next = cur + ch;
                if (cur.Length > 0 && TextCompat.MeasureWidthNoPadding(next, font) > maxWidth)
                {
                    lines.Add(cur);
                    cur = ch.ToString();
                }
                else
                {
                    cur = next;
                }
            }

            lines.Add(cur);
        }

        if (maxLines > 0 && lines.Count > maxLines)
        {
            lines = lines.Take(maxLines).ToList();
            lines[^1] = lines[^1].TrimEnd() + "…";
        }

        return lines;
    }
}

/// <summary>
/// 当日曲线 / 每日统计柱状图（自绘，支持 hover 浮层、点击柱子）。
/// 直接按控件逻辑尺寸（物理尺寸 / DPI 缩放）绘制，不再缩放到固定 300 宽画布；
/// Y 轴刻度带 ¥ 单位（不再单独画「元」），四边距 30/6/8/20。
/// </summary>
public sealed class ChartPanel : Control
{
    public readonly record struct CurvePoint(double H, double Today, bool Reset);

    public readonly record struct BarItem(int Off, string Short, double Total, bool Reset);

    private const float PadL = 30f;
    private const float PadR = 6f;
    private const float PadT = 8f;
    private const float PadB = 20f;

    private Palette _pal = Palette.Dark;
    private bool _isBars;
    private List<CurvePoint> _curve = new();
    private List<BarItem> _bars = new();
    private string? _empty;
    private Color _seriesColor = Color.Gray;
    private (double Daily, int WorkdaysLeft)? _expected;
    private int _hover = -1;
    private float _plotLeft = PadL;

    public event Action<int>? BarClicked;

    public ChartPanel()
    {
        DoubleBuffered = true;
        TabStop = false;
        BackColor = Palette.Dark.ChartBg;
        Cursor = Cursors.Default;
    }

    public void ShowEmpty(string text, Palette pal, Color? bg = null)
    {
        _pal = pal;
        _isBars = false;
        _curve = new List<CurvePoint>();
        _bars = new List<BarItem>();
        _expected = null;
        _empty = text;
        _hover = -1;
        BackColor = bg ?? pal.ChartBg;
        Invalidate();
    }

    public void SetCurve(List<CurvePoint> pts, Color color, (double Daily, int WorkdaysLeft)? expected, Palette pal,
        Color chartBg)
    {
        _pal = pal;
        _isBars = false;
        _curve = pts;
        _bars = new List<BarItem>();
        _seriesColor = color;
        _expected = expected;
        _empty = null;
        _hover = -1;
        BackColor = chartBg;
        Invalidate();
    }

    public void SetBars(List<BarItem> items, Palette pal, Color chartBg)
    {
        _pal = pal;
        _isBars = true;
        _bars = items;
        _curve = new List<CurvePoint>();
        _empty = null;
        _expected = null;
        _hover = -1;
        BackColor = chartBg;
        Invalidate();
    }

    private float DpiScale => DeviceDpi > 0 ? DeviceDpi / 96f : 1f;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var s = DpiScale;
        if (s <= 0) return;
        var sx = e.X / s;
        var w = Width / s;
        var idx = -1;
        if (_empty == null && _isBars)
        {
            var n = _bars.Count;
            if (n > 0)
            {
                var slot = (w - _plotLeft - PadR) / n;
                var i = (int)Math.Floor((sx - _plotLeft) / slot);
                if (i >= 0 && i < n && _bars[i].Total > 0) idx = i;
            }
        }
        else if (_empty == null && _curve.Count > 0)
        {
            var plotW = w - _plotLeft - PadR;
            var bestD = double.MaxValue;
            for (var i = 0; i < _curve.Count; i++)
            {
                var px = _plotLeft + _curve[i].H / 24.0 * plotW;
                var d = Math.Abs(px - sx);
                if (d < bestD)
                {
                    bestD = d;
                    idx = i;
                }
            }
        }

        if (idx == _hover) return;
        _hover = idx;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover == -1) return;
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && _isBars && _hover >= 0 && _hover < _bars.Count)
            BarClicked?.Invoke(_bars[_hover].Off);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        try
        {
            PaintChart(e.Graphics);
        }
        catch (Exception ex)
        {
            // 绘制异常记日志并保持控件可用（避免 WinForms 红叉占位）
            CrashLog.Write("ChartPanel", ex);
        }
    }

    private void PaintChart(Graphics g)
    {
        var s = DpiScale;
        if (s <= 0) return;
        DrawUtil.InitGraphics(g);
        g.Clear(BackColor);

        var w = Width / s;
        var h = Height / s;
        if (w <= 0 || h <= 0) return;

        g.ScaleTransform(s, s);
        if (_empty != null)
        {
            using var sf = new StringFormat
                { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var f = DrawUtil.Font(12f);
            using var b = new SolidBrush(_pal.Muted);
            g.DrawString(_empty, f, b, new RectangleF(0, 0, w, h), sf);
            return;
        }

        if (_isBars) DrawBars(g, w, h);
        else DrawCurve(g, w, h);
    }

    /// <summary>按最大刻度文本（如 ¥1500）实测宽度动态扩左边距，避免大金额时左侧刻度被裁切</summary>
    private static float ComputePlotLeft(Graphics g, float w, double ymax, double step)
    {
        var tickSize = w >= 600f ? 11.5f : 10.5f;
        using var font = DrawUtil.NumFont(tickSize);
        using var sf = DrawUtil.Typo();
        var maxW = 0f;
        for (var v = 0.0; v <= ymax + 1e-9; v += step)
        {
            var tw = g.MeasureString("¥" + Algorithms.FmtTick(v), font, 1000, sf).Width;
            if (tw > maxW) maxW = tw;
        }

        return Math.Max(PadL, (float)Math.Ceiling(maxW) + 8f);
    }

    /// <summary>Y 轴：刻度带 ¥ 单位（如 ¥40），不再单独画「元」；右侧对齐到动态绘图区左边距</summary>
    private static void DrawYAxis(Graphics g, Palette pal, float w, float left, double ymax, double step,
        Func<double, float> y)
    {
        using var gridPen = new Pen(Color.FromArgb(150, pal.Grid), 0.6f) { DashPattern = new[] { 2f, 2f } };
        using var axisPen = new Pen(pal.Grid, 1f);
        using var tickBrush = new SolidBrush(pal.Tick);
        var tickSize = w >= 600f ? 11.5f : 10.5f;
        using var tickFont = DrawUtil.NumFont(tickSize);
        using var sfRight = DrawUtil.Typo(StringAlignment.Far);
        sfRight.LineAlignment = StringAlignment.Center;
        sfRight.FormatFlags = StringFormatFlags.NoWrap;

        for (var v = 0.0; v <= ymax + 1e-9; v += step)
        {
            var yy = y(v);
            g.DrawLine(v == 0 ? axisPen : gridPen, left, yy, w - PadR, yy);
            g.DrawString("¥" + Algorithms.FmtTick(v), tickFont, tickBrush,
                new RectangleF(0, yy - 8f, left - 4f, 16f), sfRight);
        }
    }

    private void DrawCurve(Graphics g, float w, float h)
    {
        var plotH = h - PadT - PadB;
        var series = _curve;
        if (series.Count == 0 || w - PadL - PadR <= 0 || plotH <= 0) return;

        var maxV = series.Max(d => d.Today);
        var step = Algorithms.NiceStep(maxV);
        var ymax = Math.Ceiling(maxV / step) * step;
        if (ymax <= 0) ymax = step;
        var left = ComputePlotLeft(g, w, ymax, step);
        _plotLeft = left;
        var plotW = w - left - PadR;
        float X(double hv) => (float)(left + hv / 24.0 * plotW);
        float Y(double v) => (float)(PadT + (1 - v / ymax) * plotH);

        DrawYAxis(g, _pal, w, left, ymax, step, Y);

        using (var tickBrush = new SolidBrush(_pal.Tick))
        using (var xFont = DrawUtil.NumFont(w >= 600f ? 11.5f : 10.5f))
        using (var sf = DrawUtil.Typo(StringAlignment.Center))
        using (var sfNear = DrawUtil.Typo(StringAlignment.Near))
        using (var sfFar = DrawUtil.Typo(StringAlignment.Far))
        using (var measureSf = DrawUtil.Typo())
        {
            sf.LineAlignment = StringAlignment.Near;
            sfNear.LineAlignment = StringAlignment.Near;
            sfFar.LineAlignment = StringAlignment.Near;
            var labelTop = h - 17f;
            foreach (var hv in new[] { 0, 6, 12, 18, 24 })
            {
                var text = hv + "点";
                var tw = (float)Math.Ceiling(g.MeasureString(text, xFont, 1000, measureSf).Width);
                if (hv == 0)
                    // 原点：文字从绘图区左缘开始（避免与 Y 轴「¥0」刻度重叠）
                    g.DrawString(text, xFont, tickBrush, new RectangleF(left, labelTop, tw + 2f, 14f), sfNear);
                else if (hv == 24)
                    // 24 点：右对齐到绘图区右缘（避免被控件右边界截断）
                    g.DrawString(text, xFont, tickBrush, new RectangleF(w - PadR - tw, labelTop, tw + 2f, 14f), sfFar);
                else
                    g.DrawString(text, xFont, tickBrush, new RectangleF(X(hv) - tw / 2f, labelTop, tw + 2f, 14f), sf);
            }
        }

        var pts = series.Select(p => new PointF(X(p.H), Y(p.Today))).ToArray();
        // 单点数据（刚采样一次 / 刚过零点）不能走 AddLines / DrawLines（至少需要 2 个点，否则抛异常导致红叉空白）
        if (pts.Length >= 2)
        {
            using (var area = new GraphicsPath())
            {
                area.AddLines(pts);
                area.AddLine(pts[^1].X, pts[^1].Y, pts[^1].X, Y(0));
                area.AddLine(pts[^1].X, Y(0), pts[0].X, Y(0));
                area.CloseFigure();
                using var grad = new LinearGradientBrush(new PointF(0, PadT), new PointF(0, h),
                    Color.FromArgb(48, _seriesColor), Color.FromArgb(0, _seriesColor));
                g.FillPath(grad, area);
            }

            using var linePen = new Pen(_seriesColor, 2f)
                { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLines(linePen, pts);
        }

        // 额度重置点
        using (var orange = new SolidBrush(_pal.Orange))
        using (var orangePen = new Pen(_pal.Orange, 0.8f) { DashPattern = new[] { 2f, 2f } })
        using (var orangeRing = new Pen(_pal.Orange, 1.4f))
        using (var bgBrush = new SolidBrush(BackColor))
        using (var resetFont = DrawUtil.Font(w >= 600f ? 10.5f : 9.5f))
        {
            foreach (var p in series.Where(p => p.Reset))
            {
                var px = X(p.H);
                var py = Y(p.Today);
                g.DrawLine(orangePen, px, PadT, px, PadT + plotH);
                g.FillEllipse(bgBrush, px - 2.4f, py - 2.4f, 4.8f, 4.8f);
                g.DrawEllipse(orangeRing, px - 2.4f, py - 2.4f, 4.8f, 4.8f);
                var anchorRight = px > left + plotW * 0.75;
                using var sf = new StringFormat
                    { Alignment = anchorRight ? StringAlignment.Far : StringAlignment.Near };
                var tx = anchorRight ? px - 3 : px + 3;
                g.DrawString("额度重置", resetFont, orange, new RectangleF(anchorRight ? tx - 60 : tx, PadT - 3, 60, 14),
                    sf);
            }
        }

        // 末点实心圆（单点数据也画，确保有可见数据点）
        if (!series[^1].Reset)
        {
            using var endBrush = new SolidBrush(_seriesColor);
            var r = pts.Length == 1 ? 3.6f : 3.2f;
            g.FillEllipse(endBrush, X(series[^1].H) - r, Y(series[^1].Today) - r, r * 2, r * 2);
        }

        // 今日上限参考线（最上层，底色描边标签）
        if (_expected is { } exp)
        {
            var ey = Y(exp.Daily);
            using (var bluePen = new Pen(_pal.Blue, 1.2f) { DashPattern = new[] { 3f, 2f } })
                g.DrawLine(bluePen, left, ey, w - PadR, ey);
            var lbl = "今日上限 ¥" + Algorithms.FmtMoney(exp.Daily) + " · 剩 " + exp.WorkdaysLeft + " 工作日";
            DrawLabelWithHalo(g, lbl, left + 3, ey, _pal.Blue, _pal.Bg, w >= 600f ? 10.5f : 9.5f);
        }

        // hover 十字线 + 点 + 浮层
        if (_hover >= 0 && _hover < series.Count)
        {
            var d = series[_hover];
            var px = X(d.H);
            var py = Y(d.Today);
            using (var axisPen = new Pen(_pal.Muted, 1f) { DashPattern = new[] { 2f, 2f } })
                g.DrawLine(axisPen, px, PadT, px, PadT + plotH);
            using (var dotFill = new SolidBrush(Color.White))
            using (var dotPen = new Pen(_seriesColor, 2f))
            {
                g.FillEllipse(dotFill, px - 3.2f, py - 3.2f, 6.4f, 6.4f);
                g.DrawEllipse(dotPen, px - 3.2f, py - 3.2f, 6.4f, 6.4f);
            }

            var text = Algorithms.Hm(d.H) + (d.Reset ? " · 额度重置" : "") + " · 累计消耗 ¥" +
                       d.Today.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            DrawTip(g, text, px, py, w, PadT, plotH);
        }
    }

    private void DrawBars(Graphics g, float w, float h)
    {
        var plotH = h - PadT - PadB;
        var items = _bars;
        if (items.Count == 0 || w - PadL - PadR <= 0 || plotH <= 0) return;

        var maxV = items.Max(d => d.Total);
        var step = Algorithms.NiceStep(maxV > 0 ? maxV : 1);
        var ymax = Math.Ceiling((maxV > 0 ? maxV : 0.0001) / step) * step;
        if (ymax <= 0) ymax = step;
        var left = ComputePlotLeft(g, w, ymax, step);
        _plotLeft = left;
        var plotW = w - left - PadR;
        var n = items.Count;
        var slot = plotW / n;
        var bw = (float)Math.Max(2, Math.Min(30, slot * 0.62));
        float Y(double v) => (float)(PadT + (1 - v / ymax) * plotH);

        DrawYAxis(g, _pal, w, left, ymax, step, Y);

        var labelStep = n <= 8 ? 1 : (int)Math.Ceiling(n / 6.0);
        var labelIdx = new List<int>();
        for (var li = 0; li < n; li += labelStep) labelIdx.Add(li);
        if (labelIdx.Count > 0 && labelIdx[^1] != n - 1)
        {
            if (n - 1 - labelIdx[^1] >= (int)Math.Ceiling(labelStep / 2.0)) labelIdx.Add(n - 1);
            else labelIdx[^1] = n - 1;
        }

        using var labelFont = DrawUtil.NumFont(w >= 600f ? 10.5f : 9.5f);
        using var tickBrush = new SolidBrush(_pal.Tick);
        using var sf = new StringFormat { Alignment = StringAlignment.Center };
        using var orange = new SolidBrush(_pal.Orange);

        for (var i = 0; i < n; i++)
        {
            var d = items[i];
            var cx = (float)(left + slot * (i + 0.5));
            var bh = d.Total > 0 ? (float)Math.Max(d.Total / ymax * plotH, 1.5) : 0;
            var top = PadT + plotH - bh;
            if (bh > 0)
            {
                var r = Math.Min(2.5f, bw / 2);
                DrawUtil.FillRound(g, new RectangleF(cx - bw / 2, top, bw, bh), r,
                    i == n - 1 ? _pal.Green : _pal.BarDim);
                if (d.Reset)
                    g.FillEllipse(orange, cx - 1.8f, Math.Max(PadT - 1, top - 3) - 1.8f, 3.6f, 3.6f);
            }

            if (labelIdx.Contains(i))
            {
                // 居中但左右钳制在绘图区内，避免首尾日期被截断 / 压到 Y 轴刻度
                var labelCx = MathCompat.Clamp(cx, left + 16f, w - 16f);
                g.DrawString(d.Short, labelFont, tickBrush, new RectangleF(labelCx - 20f, h - 17f, 40f, 14f), sf);
            }
        }

        // hover 浮层
        if (_hover >= 0 && _hover < n)
        {
            var d = items[_hover];
            var cx = (float)(left + slot * (_hover + 0.5));
            var bh = d.Total > 0 ? (float)Math.Max(d.Total / ymax * plotH, 1.5) : 0;
            var top = PadT + plotH - bh;
            var text = (d.Off == 0 ? "今天" : d.Short) + " · 消耗 ¥" + Algorithms.FmtMoney(d.Total) +
                       (d.Reset ? " · 含额度重置" : "");
            DrawTip(g, text, cx, top, w, PadT, plotH);
        }
    }

    private void DrawLabelWithHalo(Graphics g, string text, float x, float lineY, Color color, Color halo, float sizePx)
    {
        using var family = new FontFamily("Microsoft YaHei UI");
        using var path = new GraphicsPath();
        path.AddString(text, family, (int)FontStyle.Regular, sizePx, PointF.Empty, StringFormat.GenericTypographic);
        var bounds = path.GetBounds();
        const float gap = 5f;
        var top = lineY - gap - bounds.Height;
        if (top < PadT) top = lineY + gap;
        using var translation = new Matrix();
        translation.Translate(x - bounds.Left, top - bounds.Top);
        path.Transform(translation);
        using var haloPen = new Pen(halo, 2.5f) { LineJoin = LineJoin.Round };
        g.DrawPath(haloPen, path);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    /// <summary>浮层：px/py 为绘图区逻辑坐标系中的锚点</summary>
    private void DrawTip(Graphics g, string text, float px, float py, float w, float topT, float plotH)
    {
        using var font = DrawUtil.Font(11f);
        var sz = g.MeasureString(text, font);
        var tw = sz.Width + 8f;
        var th = sz.Height + 4f;
        var left = px - tw / 2f;
        left = Math.Max(2f, Math.Min(w - 2f - tw, left));
        var top = py - th - 10f;
        if (top < 2f) top = Math.Min(Math.Max(2f, topT + plotH - th), py + 12f);
        if (top < 2f) top = 2f;
        var rect = new RectangleF(left, top, tw, th);
        DrawUtil.FillRound(g, rect, 5f, _pal.TipBg);
        DrawUtil.DrawRound(g, rect, 5f, _pal.TipBorder, 1f);
        using var brush = new SolidBrush(_pal.Text);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, rect, sf);
    }
}

/// <summary>带圆角背景的标签按钮（tab、range、link），支持选中下划线</summary>
public sealed class ChipLabel : Control
{
    public Palette Pal = Palette.Dark;
    public Color Back = Color.Transparent;
    public Color HoverBack = Color.Transparent;
    public Color Border = Color.Transparent;
    public Color Fore = Color.White;
    public Color UnderlineColor = Color.Empty;
    public float Radius = 6f;
    public float FontSize = 11.5f;
    public bool Bold;
    public bool Ellipsis;
    public bool Underline;
    public bool NumFont;
    public StringAlignment Align = StringAlignment.Center;
    private bool _hover;

    public ChipLabel()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        DoubleBuffered = true;
        TabStop = false;
        Cursor = Cursors.Hand;
    }

    public Font MakeFont() =>
        NumFont
            ? DrawUtil.NumFont(FontSize, Bold ? FontStyle.Bold : FontStyle.Regular)
            : DrawUtil.Font(FontSize, Bold ? FontStyle.Bold : FontStyle.Regular);

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(Parent?.BackColor ?? Pal.Panel);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        var back = Back;
        if (back.A == 0 && _hover && Enabled) back = HoverBack;
        if (back.A > 0) DrawUtil.FillRound(g, rect, Radius, back);
        if (Border.A > 0) DrawUtil.DrawRound(g, rect, Radius, Border, 1f);
        using var font = MakeFont();
        var fore = Enabled ? Fore : Color.FromArgb(100, Fore);
        using var brush = new SolidBrush(fore);
        using var sf = new StringFormat { Alignment = Align, LineAlignment = StringAlignment.Center };
        if (Ellipsis)
        {
            sf.FormatFlags = StringFormatFlags.NoWrap;
            sf.Trimming = StringTrimming.EllipsisCharacter;
        }

        var pad = Align == StringAlignment.Center ? 0 : 2;
        g.DrawString(Text, font, brush, new RectangleF(pad, 0, Width - pad * 2, Height), sf);
        if (Underline)
        {
            var tw = Math.Min(Width, TextRenderer.MeasureText(Text, font).Width);
            var x1 = Align == StringAlignment.Near ? pad : (Width - tw) / 2f;
            using var pen = new Pen(UnderlineColor.A > 0 ? UnderlineColor : Fore, 2f);
            g.DrawLine(pen, x1, Height - 2.5f, x1 + tw, Height - 2.5f);
        }
    }
}

/// <summary>下拉 / 右键菜单的深色或浅色渲染器（跟随 Palette）</summary>
public sealed class MenuPaletteRenderer : ToolStripProfessionalRenderer
{
    private readonly Palette _pal;

    private sealed class Table : ProfessionalColorTable
    {
        private readonly Palette _pal;
        public Table(Palette pal) => _pal = pal;
        public override Color ToolStripDropDownBackground => _pal.Panel;
        public override Color MenuBorder => _pal.Line;
        public override Color MenuItemBorder => _pal.PanelActive;
        public override Color MenuItemSelected => _pal.PanelActive;
        public override Color MenuItemSelectedGradientBegin => _pal.PanelActive;
        public override Color MenuItemSelectedGradientEnd => _pal.PanelActive;
        public override Color ImageMarginGradientBegin => _pal.Panel;
        public override Color ImageMarginGradientMiddle => _pal.Panel;
        public override Color ImageMarginGradientEnd => _pal.Panel;
        public override Color SeparatorDark => _pal.Line;
        public override Color SeparatorLight => _pal.Panel;
        public override Color CheckBackground => _pal.PanelActive;
        public override Color CheckSelectedBackground => _pal.PanelActive;
        public override Color CheckPressedBackground => _pal.PanelActive;
    }

    public MenuPaletteRenderer(Palette pal) : base(new Table(pal))
    {
        _pal = pal;
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? _pal.Text : _pal.Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = _pal.Muted;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        using var b = new SolidBrush(_pal.PanelActive);
        e.Graphics.FillRectangle(b, r);
        using var pen = new Pen(_pal.Text, 1.6f);
        var cx = r.X + r.Width / 2f;
        var cy = r.Y + r.Height / 2f;
        e.Graphics.DrawLines(pen, new[]
        {
            new PointF(cx - 4, cy),
            new PointF(cx - 1, cy + 3),
            new PointF(cx + 4, cy - 3),
        });
    }
}
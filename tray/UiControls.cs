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
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    public static Font Font(float sizePx, FontStyle style = FontStyle.Regular) =>
        new("Microsoft YaHei UI", sizePx, style, GraphicsUnit.Pixel);
}

/// <summary>68px 环形电量</summary>
public sealed class RingPanel : Control
{
    public Palette Pal = Palette.Dark;
    public int ArcPct;
    public Color ArcColor = Color.Gray;
    public string CenterText = "—";
    public Color CenterColor = Color.White;

    public RingPanel()
    {
        DoubleBuffered = true;
        Size = new Size(68, 68);
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(Pal.Panel);

        float cx = 34, cy = 34, r = 28;
        using (var tp = new Pen(Pal.Line, 7f))
            g.DrawEllipse(tp, cx - r, cy - r, r * 2, r * 2);

        if (ArcPct > 0)
        {
            using var ap = new Pen(ArcColor, 7f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(ap, cx - r, cy - r, r * 2, r * 2, -90f, ArcPct / 100f * 360f);
        }

        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var fPct = DrawUtil.Font(13f, FontStyle.Bold);
        using var fLab = DrawUtil.Font(9f);
        using var cPct = new SolidBrush(CenterColor);
        using var cLab = new SolidBrush(Pal.Muted);
        g.DrawString(CenterText, fPct, cPct, new RectangleF(0, 17, 68, 20), sf);
        g.DrawString("剩余", fLab, cLab, new RectangleF(0, 36, 68, 15), sf);
    }
}

/// <summary>当日曲线 / 每日统计柱状图（自绘，支持 hover 浮层、点击柱子）</summary>
public sealed class ChartPanel : Control
{
    public readonly record struct CurvePoint(double H, double Today, bool Reset);
    public readonly record struct BarItem(int Off, string Short, double Total, bool Reset);

    private Palette _pal = Palette.Dark;
    private bool _isBars;
    private List<CurvePoint> _curve = new();
    private List<BarItem> _bars = new();
    private string? _empty;
    private Color _seriesColor = Color.Gray;
    private (double Daily, int WorkdaysLeft)? _expected;
    private int _hover = -1;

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

    public void SetCurve(List<CurvePoint> pts, Color color, (double Daily, int WorkdaysLeft)? expected, Palette pal, Color chartBg)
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

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var scale = Width / 300f;
        if (scale <= 0) return;
        var sx = e.X / scale;
        var idx = -1;
        if (_empty != null)
        {
            idx = -1;
        }
        else if (_isBars)
        {
            const float L = 32, R = 8;
            var n = _bars.Count;
            if (n > 0)
            {
                var slot = (300f - L - R) / n;
                var i = (int)Math.Floor((sx - L) / slot);
                if (i >= 0 && i < n && _bars[i].Total > 0) idx = i;
            }
        }
        else if (_curve.Count > 0)
        {
            const float L = 32, R = 8;
            var plotW = 300f - L - R;
            var bestD = double.MaxValue;
            for (var i = 0; i < _curve.Count; i++)
            {
                var px = L + _curve[i].H / 24.0 * plotW;
                var d = Math.Abs(px - sx);
                if (d < bestD) { bestD = d; idx = i; }
            }
        }
        if (idx != _hover)
        {
            _hover = idx;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != -1)
        {
            _hover = -1;
            Invalidate();
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && _isBars && _hover >= 0 && _hover < _bars.Count)
        {
            BarClicked?.Invoke(_bars[_hover].Off);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(_pal.ChartBg);

        var scale = Width / 300f;
        if (scale <= 0) return;

        if (_empty != null)
        {
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var f = DrawUtil.Font(11f);
            using var b = new SolidBrush(_pal.Muted);
            g.DrawString(_empty, f, b, new RectangleF(0, 0, Width, Height), sf);
            return;
        }

        g.ScaleTransform(scale, scale);
        if (_isBars) DrawBars(g);
        else DrawCurve(g);
    }

    private static void DrawYAxis(Graphics g, Palette pal, float L, float R, float T, float B, double ymax, double step, Func<double, float> y)
    {
        using var gridPen = new Pen(pal.Grid, 0.6f) { DashPattern = new[] { 2f, 2f } };
        using var axisPen = new Pen(pal.Grid, 1f);
        using var tickBrush = new SolidBrush(pal.Tick);
        using var unitBrush = new SolidBrush(pal.Unit);
        using var tickFont = DrawUtil.Font(8.5f);
        using var unitFont = DrawUtil.Font(7.5f);
        using var sfRight = new StringFormat { Alignment = StringAlignment.Far };
        using var sfLeft = new StringFormat { Alignment = StringAlignment.Near };

        for (var v = 0.0; v <= ymax + 1e-9; v += step)
        {
            var yy = y(v);
            g.DrawLine(v == 0 ? axisPen : gridPen, L, yy, 300 - R, yy);
            g.DrawString(Algorithms.FmtTick(v), tickFont, tickBrush,
                new RectangleF(L - 45, yy - 5, 40, 12), sfRight);
        }
        g.DrawString("元", unitFont, unitBrush, new RectangleF(2, T - 3, 20, 10), sfLeft);
    }

    private void DrawCurve(Graphics g)
    {
        const float W = 300, H = 140, L = 32, R = 8, T = 10, B = 22;
        var plotW = W - L - R;
        var plotH = H - T - B;
        var series = _curve;
        if (series.Count == 0) return;

        var maxV = series.Max(d => d.Today);
        var step = Algorithms.NiceStep(maxV);
        var ymax = Math.Ceiling(maxV / step) * step;
        if (ymax <= 0) ymax = step;
        float X(double h) => (float)(L + h / 24.0 * plotW);
        float Y(double v) => (float)(T + (1 - v / ymax) * plotH);

        DrawYAxis(g, _pal, L, R, T, B, ymax, step, Y);

        using (var tickBrush = new SolidBrush(_pal.Tick))
        using (var xFont = DrawUtil.Font(8.5f))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center })
        {
            foreach (var h in new[] { 0, 6, 12, 18, 24 })
                g.DrawString(h + "点", xFont, tickBrush, new RectangleF(X(h) - 20, H - 15, 40, 12), sf);
        }

        // 面积 + 折线
        using (var area = new GraphicsPath())
        {
            area.AddLines(series.Select(p => new PointF(X(p.H), Y(p.Today))).ToArray());
            area.AddLine(X(series[^1].H), Y(series[^1].Today), X(series[^1].H), Y(0));
            area.AddLine(X(series[^1].H), Y(0), X(series[0].H), Y(0));
            area.CloseFigure();
            using var grad = new LinearGradientBrush(new PointF(0, T), new PointF(0, H),
                Color.FromArgb(90, _seriesColor), Color.FromArgb(0, _seriesColor));
            g.FillPath(grad, area);
        }
        using (var linePen = new Pen(_seriesColor, 2f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLines(linePen, series.Select(p => new PointF(X(p.H), Y(p.Today))).ToArray());
        }

        // 额度重置点
        using (var orange = new SolidBrush(_pal.Orange))
        using (var orangePen = new Pen(_pal.Orange, 0.8f) { DashPattern = new[] { 2f, 2f } })
        using (var orangeRing = new Pen(_pal.Orange, 1.4f))
        using (var bgBrush = new SolidBrush(_pal.ChartBg))
        using (var resetFont = DrawUtil.Font(7.5f))
            foreach (var p in series.Where(p => p.Reset))
            {
                var px = X(p.H);
                var py = Y(p.Today);
                g.DrawLine(orangePen, px, T, px, T + plotH);
                g.FillEllipse(bgBrush, px - 2.4f, py - 2.4f, 4.8f, 4.8f);
                g.DrawEllipse(orangeRing, px - 2.4f, py - 2.4f, 4.8f, 4.8f);
                var anchorRight = px > L + plotW * 0.75;
                using var sf = new StringFormat { Alignment = anchorRight ? StringAlignment.Far : StringAlignment.Near };
                var tx = anchorRight ? px - 3 : px + 3;
                g.DrawString("额度重置", resetFont, orange, new RectangleF(anchorRight ? tx - 60 : tx, T - 3, 60, 12), sf);
            }

        // 末点实心圆
        if (!series[^1].Reset)
        {
            using var endBrush = new SolidBrush(_seriesColor);
            g.FillEllipse(endBrush, X(series[^1].H) - 3, Y(series[^1].Today) - 3, 6, 6);
        }

        // 今日上限参考线（最上层，底色描边标签）
        if (_expected is { } exp)
        {
            var ey = Y(exp.Daily);
            using (var bluePen = new Pen(_pal.Blue, 1.2f) { DashPattern = new[] { 3f, 2f } })
                g.DrawLine(bluePen, L, ey, W - R, ey);
            var lbl = "今日上限 ¥" + Algorithms.FmtMoney(exp.Daily) + " · 剩 " + exp.WorkdaysLeft + " 工作日";
            var ly = ey < T + 12 ? ey + 10 : ey - 3;
            DrawLabelWithHalo(g, lbl, L + 3, ly, _pal.Blue, _pal.ChartBg, 8.5f);
        }

        // hover 十字线 + 点 + 浮层
        if (_hover >= 0 && _hover < series.Count)
        {
            var d = series[_hover];
            var px = X(d.H);
            var py = Y(d.Today);
            using (var axisPen = new Pen(_pal.Muted, 1f) { DashPattern = new[] { 2f, 2f } })
                g.DrawLine(axisPen, px, T, px, T + plotH);
            using (var dotFill = new SolidBrush(Color.White))
            using (var dotPen = new Pen(_seriesColor, 2f))
            {
                g.FillEllipse(dotFill, px - 3.2f, py - 3.2f, 6.4f, 6.4f);
                g.DrawEllipse(dotPen, px - 3.2f, py - 3.2f, 6.4f, 6.4f);
            }
            var text = Algorithms.Hm(d.H) + (d.Reset ? " · 额度重置" : "") + " · 累计消耗 ¥" + d.Today.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            DrawTip(g, text, px, py, W, T, plotH);
        }
    }

    private void DrawBars(Graphics g)
    {
        const float W = 300, H = 140, L = 32, R = 8, T = 10, B = 20;
        var plotW = W - L - R;
        var plotH = H - T - B;
        var items = _bars;
        if (items.Count == 0) return;

        var maxV = items.Max(d => d.Total);
        var step = Algorithms.NiceStep(maxV > 0 ? maxV : 1);
        var ymax = Math.Ceiling((maxV > 0 ? maxV : 0.0001) / step) * step;
        if (ymax <= 0) ymax = step;
        var n = items.Count;
        var slot = plotW / n;
        var bw = (float)Math.Max(2, Math.Min(22, slot * 0.62));
        float Y(double v) => (float)(T + (1 - v / ymax) * plotH);

        DrawYAxis(g, _pal, L, R, T, B, ymax, step, Y);

        var labelStep = n <= 8 ? 1 : (int)Math.Ceiling(n / 6.0);
        var labelIdx = new List<int>();
        for (var li = 0; li < n; li += labelStep) labelIdx.Add(li);
        if (labelIdx.Count > 0 && labelIdx[^1] != n - 1)
        {
            if (n - 1 - labelIdx[^1] >= (int)Math.Ceiling(labelStep / 2.0)) labelIdx.Add(n - 1);
            else labelIdx[^1] = n - 1;
        }

        using var labelFont = DrawUtil.Font(8f);
        using var tickBrush = new SolidBrush(_pal.Tick);
        using var sf = new StringFormat { Alignment = StringAlignment.Center };
        using var green = new SolidBrush(_pal.Green);
        using var dim = new SolidBrush(_pal.BarDim);
        using var orange = new SolidBrush(_pal.Orange);

        for (var i = 0; i < n; i++)
        {
            var d = items[i];
            var cx = (float)(L + slot * (i + 0.5));
            var h = d.Total > 0 ? (float)Math.Max(d.Total / ymax * plotH, 1.5) : 0;
            var top = T + plotH - h;
            if (h > 0)
            {
                var r = Math.Min(2.5f, bw / 2);
                DrawUtil.FillRound(g, new RectangleF(cx - bw / 2, top, bw, h), r, i == n - 1 ? _pal.Green : _pal.BarDim);
                if (d.Reset)
                    g.FillEllipse(orange, cx - 1.6f, Math.Max(T - 1, top - 3) - 1.6f, 3.2f, 3.2f);
            }
            if (labelIdx.Contains(i))
                g.DrawString(d.Short, labelFont, tickBrush, new RectangleF(cx - 20, H - 13, 40, 12), sf);
        }

        // hover 浮层
        if (_hover >= 0 && _hover < n)
        {
            var d = items[_hover];
            var cx = (float)(L + slot * (_hover + 0.5));
            var h = d.Total > 0 ? (float)Math.Max(d.Total / ymax * plotH, 1.5) : 0;
            var top = T + plotH - h;
            var text = (d.Off == 0 ? "今天" : d.Short) + " · 消耗 ¥" + Algorithms.FmtMoney(d.Total) + (d.Reset ? " · 含额度重置" : "");
            DrawTip(g, text, cx, top, W, T, plotH);
        }
    }

    private void DrawLabelWithHalo(Graphics g, string text, float x, float baselineY, Color color, Color halo, float sizePx)
    {
        using var family = new FontFamily("Microsoft YaHei UI");
        using var path = new GraphicsPath();
        path.AddString(text, family, (int)FontStyle.Regular, sizePx, new PointF(x, baselineY), StringFormat.GenericTypographic);
        using var haloPen = new Pen(halo, 2.5f) { LineJoin = LineJoin.Round };
        g.DrawPath(haloPen, path);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    /// <summary>浮层：px/py 为 300x140 坐标系中的锚点</summary>
    private void DrawTip(Graphics g, string text, float px, float py, float W, float T, float plotH)
    {
        using var font = DrawUtil.Font(10f);
        var sz = g.MeasureString(text, font);
        var w = sz.Width + 6;
        var h = sz.Height + 4;
        var left = px - w / 2;
        left = Math.Max(2, Math.Min(W - 2 - w, left));
        var top = py - h - 10;
        if (top < 2) top = Math.Min(Math.Max(2, T + plotH - h), py + 12);
        if (top < 2) top = 2;
        var rect = new RectangleF(left, top, w, h);
        DrawUtil.FillRound(g, rect, 5, _pal.TipBg);
        DrawUtil.DrawRound(g, rect, 5, _pal.TipBorder, 1f);
        using var brush = new SolidBrush(_pal.Text);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, rect, sf);
    }
}

/// <summary>扁平圆角按钮</summary>
public sealed class FlatButton : Control
{
    public Palette Pal = Palette.Dark;
    public Color Back = Color.Transparent;
    public Color Border = Color.Transparent;
    public Color Fore = Color.White;
    public float Radius = 7f;
    public bool Bold;
    public bool Busy;

    public FlatButton()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        DoubleBuffered = true;
        TabStop = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(Parent?.BackColor ?? Pal.Panel);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        if (Back.A > 0) DrawUtil.FillRound(g, rect, Radius, Back);
        if (Border.A > 0) DrawUtil.DrawRound(g, rect, Radius, Border, 1f);
        using var font = DrawUtil.Font(11f, Bold ? FontStyle.Bold : FontStyle.Regular);
        var fore = Enabled ? Fore : Color.FromArgb(110, Fore);
        using var brush = new SolidBrush(fore);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(Text, font, brush, rect, sf);
    }
}

/// <summary>带圆角背景的标签按钮（tab、range、link）</summary>
public sealed class ChipLabel : Control
{
    public Palette Pal = Palette.Dark;
    public Color Back = Color.Transparent;
    public Color Border = Color.Transparent;
    public Color Fore = Color.White;
    public float Radius = 6f;
    public bool Bold;
    public bool Ellipsis;
    public StringAlignment Align = StringAlignment.Center;

    public ChipLabel()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        DoubleBuffered = true;
        TabStop = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(Parent?.BackColor ?? Pal.Panel);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        if (Back.A > 0) DrawUtil.FillRound(g, rect, Radius, Back);
        if (Border.A > 0) DrawUtil.DrawRound(g, rect, Radius, Border, 1f);
        using var font = DrawUtil.Font(11f, Bold ? FontStyle.Bold : FontStyle.Regular);
        var fore = Enabled ? Fore : Color.FromArgb(110, Fore);
        using var brush = new SolidBrush(fore);
        using var sf = new StringFormat { Alignment = Align, LineAlignment = StringAlignment.Center };
        if (Ellipsis)
        {
            sf.FormatFlags = StringFormatFlags.NoWrap;
            sf.Trimming = StringTrimming.EllipsisCharacter;
        }
        var pad = Align == StringAlignment.Center ? 0 : 2;
        g.DrawString(Text, font, brush, new RectangleF(pad, 0, Width - pad * 2, Height), sf);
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

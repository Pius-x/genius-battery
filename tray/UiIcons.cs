using System.Drawing.Drawing2D;

namespace BloodBarTray;

/// <summary>
/// 线性图标绘制（24 视口 SVG path 的 GDI+ 近似），大面板 / 小面板 / 设置页共用：
/// 刷新（270° 圆弧 + 折角箭头）、关闭、齿轮、对勾。调用方完成 DPI 缩放，参数为逻辑像素。
/// </summary>
public static class UiIcons
{
    internal static void DrawBrand(Graphics graphics, float left, float top, float size)
    {
        using var image = IconPainter.GetAppIconBitmap(32);
        graphics.DrawImage(image, new RectangleF(left, top, size, size));
    }

    internal static void DrawQuota(Graphics graphics, RectangleF bounds, UsageTotal usage, decimal? limit,
        Palette palette)
    {
        var radius = bounds.Height / 2;
        DrawUtil.FillRound(graphics, bounds, radius, palette.QuotaUsed);
        if (!usage.HasData) return;
        var width = (float)MathCompat.Clamp(usage.Remain / usage.Total, 0, 1) * bounds.Width;
        var todayWidth = (float)(usage.TodayInQuota / usage.Total) * bounds.Width;
        using var path = DrawUtil.RoundRect(bounds, radius);
        var state = graphics.Save();
        graphics.SetClip(path, CombineMode.Intersect);
        if (todayWidth > 0)
        {
            using var today = new SolidBrush(palette.QuotaToday);
            graphics.FillRectangle(today, bounds.Right - width - todayWidth, bounds.Y, todayWidth, bounds.Height);
        }

        if (width > 0)
        {
            var fill = Algorithms.IsLow(usage, limit) ? palette.Orange : palette.Tier(usage.Pct);
            using var balance = new SolidBrush(fill);
            graphics.FillRectangle(balance, bounds.Right - width, bounds.Y, width, bounds.Height);
        }

        graphics.Restore(state);
        if (limit == null) return;
        var mark = bounds.Right - bounds.Width * (float)MathCompat.Clamp((double)limit.Value / usage.Total, 0, 1);
        using var pen = new Pen(palette.Orange, 1.2f);
        graphics.DrawLine(pen, mark, bounds.Y - 4, mark, bounds.Bottom + 4);
    }

    internal static void DrawQuotaLegend(Graphics graphics, float left, float center, Palette palette)
    {
        using var font = DrawUtil.Font(12);
        using var ink = new SolidBrush(palette.Muted);
        using var format = DrawUtil.Typo();
        format.LineAlignment = StringAlignment.Center;

        void Segment(float offset, string label, Color color)
        {
            DrawUtil.FillRound(graphics, new RectangleF(left + offset, center - 2.5f, 13, 5), 2, color);
            graphics.DrawString(label, font, ink, left + offset + 18, center, format);
        }

        Segment(0, "此前已用", palette.QuotaUsed);
        Segment(88, "今日消耗", palette.QuotaToday);
        Segment(176, "余额", palette.Green);
        using var mark = new Pen(palette.Orange, 1.5f);
        graphics.DrawLine(mark, left + 241, center - 6, left + 241, center + 6);
        graphics.DrawString("提醒线", font, ink, left + 249, center, format);
    }

    internal static void DrawCopy(Graphics graphics, float centerX, float centerY, Color color)
    {
        DrawUtil.DrawRound(graphics, new RectangleF(centerX - 3, centerY - 3, 9, 9), 2, color, 1.3f);
        using var pen = new Pen(color, 1.3f);
        graphics.DrawLines(pen,
            new[]
            {
                new PointF(centerX - 6, centerY + 2), new PointF(centerX - 6, centerY - 6),
                new PointF(centerX + 2, centerY - 6)
            });
    }

    internal static void DrawEmptyAlerts(Graphics graphics, float centerX, float centerY, Palette palette)
    {
        using var fill = new SolidBrush(palette.Panel2);
        graphics.FillEllipse(fill, centerX - 32, centerY - 32, 64, 64);
        var transform = graphics.Save();
        graphics.TranslateTransform(centerX, centerY);
        graphics.ScaleTransform(2, 2);
        DrawBell(graphics, 0, 0, palette.Muted);
        graphics.Restore(transform);
        using var accent = new SolidBrush(palette.Green);
        graphics.FillEllipse(accent, centerX + 5, centerY + 3, 22, 22);
        DrawCheck(graphics, centerX + 16, centerY + 14, 16, palette.Panel);
    }

    internal static void DrawPlus(Graphics graphics, float centerX, float centerY, Color color)
    {
        using var pen = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        graphics.DrawLine(pen, centerX - 5, centerY, centerX + 5, centerY);
        graphics.DrawLine(pen, centerX, centerY - 5, centerX, centerY + 5);
    }

    internal static void DrawBell(Graphics graphics, float centerX, float centerY, Color color)
    {
        using var pen = new Pen(color, 1.6f)
            { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var bell = new GraphicsPath();
        bell.AddArc(centerX - 5, centerY - 7, 10, 10, 180, 180);
        bell.AddLine(centerX + 5, centerY + 1, centerX + 7, centerY + 4);
        bell.AddLine(centerX - 7, centerY + 4, centerX - 5, centerY + 1);
        bell.CloseFigure();
        graphics.DrawPath(pen, bell);
        graphics.DrawLine(pen, centerX - 1, centerY + 7, centerX + 1, centerY + 7);
    }

    internal static void DrawCloudUp(Graphics graphics, float centerX, float centerY, Color color)
    {
        using var pen = new Pen(color, 1.6f)
            { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var path = new GraphicsPath();
        path.AddBezier(centerX - 4, centerY + 5, centerX - 11, centerY + 5, centerX - 11, centerY - 2, centerX - 6,
            centerY - 3);
        path.AddBezier(centerX - 6, centerY - 3, centerX - 5, centerY - 10, centerX + 5, centerY - 10, centerX + 6,
            centerY - 2);
        path.AddBezier(centerX + 6, centerY - 2, centerX + 11, centerY - 1, centerX + 10, centerY + 5, centerX + 4,
            centerY + 5);
        graphics.DrawPath(pen, path);
        graphics.DrawLine(pen, centerX, centerY + 8, centerX, centerY - 1);
        graphics.DrawLines(pen,
            new[]
            {
                new PointF(centerX - 3, centerY + 2), new PointF(centerX, centerY - 1),
                new PointF(centerX + 3, centerY + 2)
            });
    }

    /// <summary>刷新图标：270° 圆弧（缺口 90°）+ 右上折角箭头，不再像整圆</summary>
    public static void DrawRefresh(Graphics g, float cx, float cy, float size, Color color)
    {
        var k = size / 24f;
        using var pen = new Pen(color, 1.9f * k)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        g.DrawArc(pen, cx - 8f * k, cy - 8f * k, 16f * k, 16f * k, 0f, 315f);
        g.DrawLines(pen, new[]
        {
            new PointF(cx + 8f * k, cy - 8f * k),
            new PointF(cx + 8f * k, cy - 3.8f * k),
            new PointF(cx + 3.8f * k, cy - 3.8f * k),
        });
    }

    /// <summary>刷新进行中：270° 圆弧按角度旋转</summary>
    public static void DrawSpinner(Graphics g, float cx, float cy, float size, Color color, float angle)
    {
        var k = size / 24f;
        using var pen = new Pen(color, 1.9f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, cx - 8f * k, cy - 8f * k, 16f * k, 16f * k, angle, 270f);
    }

    /// <summary>完成态绿色对勾</summary>
    public static void DrawCheck(Graphics g, float cx, float cy, float size, Color color)
    {
        var k = size / 24f;
        using var pen = new Pen(color, 2.1f * k)
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[]
        {
            new PointF(cx - 5.5f * k, cy + 0.4f * k),
            new PointF(cx - 1.6f * k, cy + 4.4f * k),
            new PointF(cx + 5.8f * k, cy - 4.4f * k),
        });
    }

    public static void DrawClose(Graphics graphics, float centerX, float centerY, float size, Color color)
    {
        var radius = size * .27f;
        using var pen = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        graphics.DrawLine(pen, centerX - radius, centerY - radius, centerX + radius, centerY + radius);
        graphics.DrawLine(pen, centerX + radius, centerY - radius, centerX - radius, centerY + radius);
    }

    /// <summary>感叹号（警示圆底内用：竖线 + 圆点；size 为感叹号总高度，约 12–14px）</summary>
    public static void DrawAlert(Graphics g, float cx, float cy, float size, Color color)
    {
        var half = size / 2f;
        var lw = Math.Max(1.6f, size * 0.16f);
        using var pen = new Pen(color, lw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, cx, cy - half + lw / 2f, cx, cy + half * 0.12f);
        using var dot = new SolidBrush(color);
        var r = Math.Max(1.1f, size * 0.11f);
        g.FillEllipse(dot, cx - r, cy + half - r * 2f, r * 2f, r * 2f);
    }

    /// <summary>下载更新（24 视口：向下箭头 + 底部托盘线，圆头线帽）</summary>
    public static void DrawDownload(Graphics g, float cx, float cy, float size, Color color)
    {
        var k = size / 24f;
        using var pen = new Pen(color, 2f * k)
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLine(pen, cx, cy - 9f * k, cx, cy + 1.5f * k);
        g.DrawLines(pen, new[]
        {
            new PointF(cx - 4.6f * k, cy - 3f * k),
            new PointF(cx, cy + 1.5f * k),
            new PointF(cx + 4.6f * k, cy - 3f * k),
        });
        g.DrawLines(pen, new[]
        {
            new PointF(cx - 7.5f * k, cy + 3.5f * k),
            new PointF(cx - 7.5f * k, cy + 7.5f * k),
            new PointF(cx + 7.5f * k, cy + 7.5f * k),
            new PointF(cx + 7.5f * k, cy + 3.5f * k),
        });
    }

    /// <summary>齿轮（24 视口：中心孔 + 内环 + 8 个圆头齿）</summary>
    public static void DrawGear(Graphics g, float cx, float cy, float size, Color color)
    {
        var k = size / 24f;
        using var pen = new Pen(color, 1.9f * k)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        var holeR = 3.2f * k;
        g.DrawEllipse(pen, cx - holeR, cy - holeR, holeR * 2f, holeR * 2f);
        var ringR = 6.5f * k;
        g.DrawEllipse(pen, cx - ringR, cy - ringR, ringR * 2f, ringR * 2f);
        var r1 = 6.0f * k;
        var r2 = 9.2f * k;
        for (var i = 0; i < 8; i++)
        {
            var a = i * MathF.PI / 4f;
            var dx = MathF.Cos(a);
            var dy = MathF.Sin(a);
            g.DrawLine(pen, cx + dx * r1, cy + dy * r1, cx + dx * r2, cy + dy * r2);
        }
    }
}
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace BloodBarTray;

/// <summary>
/// 任务栏悬停面板，仅展示当前密钥的余额和当天曲线。
/// </summary>
public sealed class PopupForm : Form
{
    private const int WinW = 368;
    private const int WinH = 348;
    private const int PadX = 11;
    private const int HeadH = 36;
    private const int CardGap = 7;
    private const int SummaryH = 102;
    private const int FooterH = 32;
    private const int ChartCardH = WinH - HeadH - SummaryH - FooterH - CardGap * 3;

    private readonly TrayContext _ctx;
    private Palette _pal = Palette.Dark;
    private AppState? _state;
    private string? _selectedKeyId;
    private float _scale = 1f;
    private WindowCorners? _corners;
    private WindowAnimator? _anim;
    private bool _hiding;

    private enum RefreshState
    {
        Idle,
        Busy,
        Done
    }

    private RefreshState _refreshState = RefreshState.Idle;
    private float _spinAngle;
    private bool _noActivate;

    private readonly System.Windows.Forms.Timer _spinTimer = new() { Interval = 30 };
    private readonly System.Windows.Forms.Timer _doneTimer = new() { Interval = 3000 };

    private enum Hit
    {
        None,
        Close,
        Bell,
        Error,
        Refresh
    }

    private Hit _hover = Hit.None;

    private readonly ChartPanel _curveChart = new();

    // 布局矩形（逻辑像素；绘制前 g.ScaleTransform(_scale)，命中检测把鼠标坐标除以 _scale）
    private RectangleF _summaryRect, _chartCardRect;
    private RectangleF _closeRect, _bellRect, _errorRect, _refreshRect;

    public event Action? Hidden;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
            return cp;
        }
    }

    public PopupForm(TrayContext ctx)
    {
        _ctx = ctx;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        Text = "Genius Battery";
        ClientSize = new Size(WinW, WinH);

        Controls.Add(_curveChart);

        _spinTimer.Tick += (_, __) =>
        {
            _spinAngle = (_spinAngle + 24) % 360;
            Invalidate();
        };
        _doneTimer.Tick += (_, __) =>
        {
            _doneTimer.Stop();
            _refreshState = RefreshState.Idle;
            Invalidate();
        };
        LayoutAll();
    }

    public void Bind(AppState state)
    {
        _state = state;
        _pal = Palette.Current();
        BackColor = _pal.Panel;
        ForeColor = _pal.Text;
        RebuildSelection();
        Render();
    }

    protected override bool ShowWithoutActivation => _noActivate;

    private WindowAnimator Anim => _anim ??= new WindowAnimator(this, o => _corners?.SetOpacity(o));

    internal Size PrepareForScreen(Screen screen)
    {
        if (Visible && Screen.FromControl(this).DeviceName != screen.DeviceName) Hide();
        if (!Visible) Location = new Point(screen.WorkingArea.Left + 8, screen.WorkingArea.Top + 8);
        _ = Handle;
        ApplyDpi();
        return Size;
    }

    public void ShowHover(Point location)
    {
        _hiding = false;
        _noActivate = true;
        Anim.ShowAt(location, slideY: 8, durationMs: 160, activate: false);
    }

    /// <summary>主动弹出（抢焦点，托盘菜单等）：淡入 + 上滑</summary>
    public void ShowAnimated(Point location)
    {
        _hiding = false;
        _noActivate = false;
        Anim.ShowAt(location, slideY: 8, durationMs: 160, activate: true);
    }

    /// <summary>收起动画：淡出 + 下滑后隐藏；重复调用安全</summary>
    public void HideAnimated()
    {
        if (!Visible || _hiding) return;
        _hiding = true;
        Anim.PlayOut(slideY: 6, durationMs: 110, () => _hiding = false);
    }

    // ================= 数据 =================

    private void RebuildSelection()
    {
        if (_state == null) return;
        var ids = _state.Groups.SelectMany(g => g.Keys).Select(k => k.Id).ToHashSet();
        var prefer = _state.Settings.IconKeyId;
        if (!string.IsNullOrEmpty(prefer) && ids.Contains(prefer!))
            _selectedKeyId = prefer;
        else if (string.IsNullOrEmpty(_selectedKeyId) || !ids.Contains(_selectedKeyId!))
            _selectedKeyId = ids.Count > 0 ? _state.Groups.SelectMany(g => g.Keys).First().Id : null;
    }

    private LatestRecord? CurrentRecord()
    {
        if (_state == null || string.IsNullOrEmpty(_selectedKeyId)) return null;
        return _state.Latest.TryGetValue(_selectedKeyId!, out var rec) ? rec : null;
    }

    private string CurrentKeyLabel()
    {
        if (_state == null || string.IsNullOrEmpty(_selectedKeyId)) return "未配置密钥";
        foreach (var g in _state.Groups)
        foreach (var k in g.Keys)
            if (k.Id == _selectedKeyId)
                return g.Name + " / " + k.Name;
        return "未配置密钥";
    }

    private List<ChartPanel.CurvePoint> TodaySeries()
    {
        var list = new List<ChartPanel.CurvePoint>();
        if (_state == null || string.IsNullOrEmpty(_selectedKeyId)) return list;
        if (!_state.History.TryGetValue(_selectedKeyId!, out var byDay)) return list;
        var key = Algorithms.LocalDayKey(DateTime.Today);
        if (!byDay.TryGetValue(key, out var pts)) return list;
        foreach (var p in pts)
        {
            var d = DateTimeOffset.FromUnixTimeMilliseconds(p.T).LocalDateTime;
            list.Add(new ChartPanel.CurvePoint(d.Hour + d.Minute / 60.0, p.Today, p.Reset == true));
        }

        return list;
    }

    private Color TierColor(int pct) => pct >= 50 ? _pal.Green : pct >= 20 ? _pal.Orange : _pal.Red;

    private static string FmtTotal(double n)
    {
        if (double.IsNaN(n) || double.IsInfinity(n)) return "0";
        return n == Math.Floor(n) ? n.ToString("0") : Algorithms.FmtMoney(n);
    }

    private static string FmtYuan(double v) => v == 0 ? "¥0" : "¥" + Algorithms.FmtMoney(v);

    // ================= 刷新 =================

    private async Task DoRefreshAsync()
    {
        if (_refreshState != RefreshState.Idle || _state == null) return;
        _refreshState = RefreshState.Busy;
        _spinTimer.Start();
        Invalidate();
        var sw = Stopwatch.StartNew();
        try
        {
            await _ctx.SampleNowAsync();
        }
        catch
        {
            /* 保持可用 */
        }

        var remain = 800 - (int)sw.ElapsedMilliseconds;
        if (remain > 0) await Task.Delay(remain);
        if (IsDisposed) return;
        _spinTimer.Stop();
        _refreshState = RefreshState.Done;
        Invalidate();
        _doneTimer.Stop();
        _doneTimer.Start();
    }

    // ================= 窗口事件 =================

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpi();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyDpi();
    }

    /// <summary>按当前显示器 DPI 缩放：逻辑尺寸 × scale 作为物理客户区，绘制与命中检测统一使用逻辑坐标</summary>
    private void ApplyDpi()
    {
        var s = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
        if (s <= 0) s = 1f;
        _scale = s;
        ClientSize = new Size((int)Math.Round(WinW * s), (int)Math.Round(WinH * s));
        UpdateRoundRegion();
        LayoutAll();
        Invalidate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (Visible && !_noActivate) HideAnimated();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) Hidden?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) HideAnimated();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateRoundRegion();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _anim?.Dispose();
            _corners?.Dispose();
            _spinTimer.Stop();
            _spinTimer.Dispose();
            _doneTimer.Stop();
            _doneTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    private void UpdateRoundRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        var old = Region;
        Region = WindowCorners.BuildCornerRegion(Width, Height, 12f * _scale, _scale);
        old?.Dispose();
    }

    private Hit HitTest(Point p)
    {
        var x = p.X / _scale;
        var y = p.Y / _scale;
        if (_closeRect.Contains(x, y)) return Hit.Close;
        if (_bellRect.Contains(x, y)) return Hit.Bell;
        if (_errorRect.Contains(x, y)) return Hit.Error;
        if (_refreshRect.Contains(x, y)) return Hit.Refresh;
        return Hit.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTest(e.Location);
        if (hit == _hover) return;
        _hover = hit;
        Cursor = hit == Hit.None ? Cursors.Default : Cursors.Hand;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover == Hit.None) return;
        _hover = Hit.None;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        switch (HitTest(e.Location))
        {
            case Hit.Close:
                HideAnimated();
                break;
            case Hit.Bell:
                _ctx.ShowDashboard().OpenFlyout(true);
                break;
            case Hit.Error:
                ShowFailureDetails();
                break;
            case Hit.Refresh:
                _ = DoRefreshAsync();
                break;
        }
    }

    // ================= 渲染 =================

    private void Render()
    {
        if (_state == null) return;
        var rec = CurrentRecord();
        RenderChart(rec);
        LayoutAll();
        Invalidate();
    }

    private void RenderChart(LatestRecord? rec)
    {
        if (string.IsNullOrEmpty(_selectedKeyId))
        {
            _curveChart.ShowEmpty("尚未配置密钥", _pal, _pal.Bg);
            return;
        }

        // 采样失败不清空已有曲线：history 未受影响，照常展示；失败详情由顶栏感叹号提示
        var series = TodaySeries();
        if (series.Count == 0)
        {
            _curveChart.ShowEmpty("当日暂无采样", _pal, _pal.Bg);
            return;
        }

        var maxV = series.Max(p => p.Today);
        var step = Algorithms.NiceStep(maxV);
        var ymax = Math.Ceiling(maxV / step) * step;
        if (ymax <= 0) ymax = step;
        var expected = Algorithms.VisibleExpectedDaily(rec, ymax, DateTime.Now);
        var pct = rec != null && rec.HasData ? (int)Math.Round(rec.Pct ?? 50) : 50;
        _curveChart.SetCurve(series, TierColor(pct), expected, _pal, _pal.Bg);
    }

    // ================= 自绘（逻辑坐标） =================

    protected override void OnPaint(PaintEventArgs e)
    {
        try
        {
            var g = e.Graphics;
            DrawUtil.InitGraphics(g);
            g.ScaleTransform(_scale, _scale);
            // 方案 A：整窗铺边框色 → 内缩 1px 圆角面板（圆角处描边连续）
            DrawUtil.DrawWindowFrame(g, WinW, WinH, 12f, _pal.WinBorder, _pal.Panel, _pal.WinGlow);
            // 四角抗锯齿覆盖层：盖掉窗口 Region 硬裁剪的圆角阶梯
            _corners ??= new WindowCorners(this);
            _corners.SetOpacity(_anim?.Opacity ?? 1f);
            _corners.Apply(_pal.WinBorder, _pal.Panel, _pal.WinGlow, 12f, _scale);

            DrawHead(g);
            DrawSummaryCard(g);
            DrawChartCardChrome(g);
            DrawFooter(g);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Popup", ex);
        }
    }

    private void DrawHead(Graphics g)
    {
        UiIcons.DrawBrand(g, PadX, (HeadH - 20) / 2f, 20);
        using (var f = DrawUtil.Font(13f, FontStyle.Bold))
        using (var b = new SolidBrush(_pal.Text))
        using (var sf = DrawUtil.Typo())
        {
            sf.LineAlignment = StringAlignment.Center;
            g.DrawString("Genius Battery", f, b, new RectangleF(37f, 0, 200f, HeadH), sf);
            using var fTag = DrawUtil.NumFont(9.5f, FontStyle.Bold);
            DrawVersionTag(g, 37f + Measure("Genius Battery", f) + 6f, HeadH / 2f, fTag);
        }

        var warning = _state != null && Algorithms.Alerts(_state).Any();
        if (_hover == Hit.Bell) DrawUtil.FillRound(g, _bellRect, 6, _pal.PanelActive);
        UiIcons.DrawBell(g, _bellRect.X + 14, _bellRect.Y + 14, warning ? _pal.Orange : _pal.Muted);
        DrawErrorButton(g);

        // 关闭按钮（28×28 线性 ✕）
        var closeHover = _hover == Hit.Close;
        if (closeHover)
            DrawUtil.FillRound(g, _closeRect, 7f, Color.FromArgb(64, _pal.Red));
        UiIcons.DrawClose(g, _closeRect.X + _closeRect.Width / 2f, _closeRect.Y + _closeRect.Height / 2f, 16f,
            closeHover ? Color.White : _pal.Muted);

        using var sep = new Pen(_pal.Line, 1f);
        g.DrawLine(sep, 0, HeadH - 0.5f, WinW, HeadH - 0.5f);
    }

    /// <summary>标题右侧的版本号小标签（圆角胶囊：Panel2 底 + Line 细边 + Muted 字；开发构建显示 dev）</summary>
    private void DrawVersionTag(Graphics g, float x, float centerY, Font f)
    {
        var text = UpdateChecker.DisplayVersion;
        var w = Measure(text, f) + 10f;
        const float h = 17f;
        var r = new RectangleF(x, centerY - h / 2f, w, h);
        DrawUtil.FillRound(g, r, 4.5f, _pal.Panel2);
        DrawUtil.DrawRound(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), 4.5f, _pal.Line, 1f);
        using var b = new SolidBrush(_pal.Muted);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, b, r, sf);
    }

    /// <summary>顶栏采样失败感叹号（当前密钥 ok=false 时显示，位于更新按钮左侧）：红圆底 + 白色 !；悬停显示失败原因气泡</summary>
    private void DrawErrorButton(Graphics g)
    {
        var rec = CurrentRecord();
        if (rec == null || rec.Ok || _errorRect.Width <= 0) return;
        var r = _errorRect;
        var cx = r.X + r.Width / 2f;
        var cy = r.Y + r.Height / 2f;
        var hover = _hover == Hit.Error;
        if (hover) DrawUtil.FillRound(g, r, 6f, Color.FromArgb(64, _pal.Red));
        using (var bg = new SolidBrush(_pal.Red))
            g.FillEllipse(bg, cx - 8f, cy - 8f, 16f, 16f);
        UiIcons.DrawAlert(g, cx, cy, 12f, Color.White);
        if (hover) DrawErrorTooltip(g, rec);
    }

    /// <summary>失败原因悬停气泡：放在感叹号左侧，按 260px 宽换行（最多 3 行，完整内容点击查看）</summary>
    private void DrawErrorTooltip(Graphics g, LatestRecord rec)
    {
        using var f = DrawUtil.Font(11.5f);
        var lines = DrawUtil.WrapLines("采样失败：" + (string.IsNullOrEmpty(rec.Err) ? "未知错误" : rec.Err), f, 260f, 3);
        if (lines.Count == 0) return;
        var tw = 0f;
        foreach (var line in lines) tw = Math.Max(tw, Measure(line, f));
        var w = tw + 14f;
        const float lineH = 16f;
        var h = lines.Count * lineH + 10f;
        // 小面板顶栏左侧是标题：气泡放在感叹号正下方并右对齐，避免盖住「Genius Battery」标题
        var rect = new RectangleF(_errorRect.Right - w, _errorRect.Bottom + 2f, w, h);
        if (rect.X < 4f) rect.X = 4f;
        DrawUtil.FillRound(g, rect, 5f, _pal.TipBg);
        DrawUtil.DrawRound(g, new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f), 5f,
            _pal.TipBorder, 1f);
        using var brush = new SolidBrush(_pal.Text);
        using var sf = DrawUtil.Typo();
        for (var i = 0; i < lines.Count; i++)
            g.DrawString(lines[i], f, brush, new RectangleF(rect.X + 7f, rect.Y + 5f + i * lineH, w - 14f, lineH), sf);
    }

    /// <summary>供预览截图使用：强制显示感叹号悬停气泡</summary>
    internal void SetErrorHoverForPreview(bool hover)
    {
        _hover = hover ? Hit.Error : Hit.None;
        Invalidate();
    }

    /// <summary>点击感叹号：弹窗展示采样失败的完整原因与发生时间</summary>
    private void ShowFailureDetails()
    {
        var rec = CurrentRecord();
        if (rec == null) return;
        var at = rec.At > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(rec.At).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")
            : "—";
        var text = "采样失败\n\n原因：" + (string.IsNullOrEmpty(rec.Err) ? "未知错误" : rec.Err) + "\n时间：" + at;
        if (rec.HasData) text += "\n\n面板仍显示上次成功的数据。";
        MessageBox.Show(this, text, "Genius Battery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void DrawSummaryCard(Graphics g)
    {
        var r = _summaryRect;
        DrawUtil.FillRound(g, r, 10f, _pal.Bg);
        DrawUtil.DrawRound(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), 10f, _pal.Line, 1f);

        var rec = CurrentRecord();
        var hasKey = !string.IsNullOrEmpty(_selectedKeyId);

        var ringCx = r.X + 41f;
        var ringCy = r.Y + r.Height / 2f;
        const float ringR = 27f, ringLw = 5f;

        int? pct = null;
        var bigText = "—";
        var bigColor = _pal.Muted;
        var remainText = "—";
        var remainUnit = "";
        var remainColor = _pal.Text;
        var usedText = "—";
        var todayText = "—";
        var limitText = "—";
        var limitSub = "";

        if (hasKey && rec != null && rec.HasData && rec.Exhausted)
        {
            pct = 0;
            bigText = "0%";
            bigColor = _pal.Red;
            var total = rec.Total is double t && t > 0 ? FmtTotal(t) : "0";
            remainText = "¥0";
            remainUnit = " / " + total + " 元";
            remainColor = _pal.Red;
        }
        else if (hasKey && rec != null && (rec.HasData || rec.Ok))
        {
            // 采样失败但保留了上次成功读数时照常展示（HasData）；从未成功过才走下面的「!」
            var v = MathCompat.Clamp((int)Math.Round(rec.Pct ?? 0), 0, 100);
            pct = v;
            bigText = v + "%";
            bigColor = TierColor(v);
            var remain = rec.Remain ?? Math.Max(0, (rec.Total ?? 0) - (rec.Used ?? 0));
            remainText = FmtYuan(remain);
            remainUnit = " / " + FmtTotal(rec.Total ?? 0) + " 元";
        }
        else if (hasKey && rec != null)
        {
            bigText = "!";
            bigColor = _pal.Red;
        }

        if (hasKey && rec != null && (rec.HasData || rec.Ok))
        {
            usedText = rec.Used is double u ? FmtYuan(u) : "—";
            todayText = rec.Today is double td ? "+" + FmtYuan(td) : "—";
            var exp = Algorithms.ExpectedDaily(rec, DateTime.Now);
            if (exp is { } ex)
            {
                limitText = "¥" + Algorithms.FmtMoney(ex.Daily);
                limitSub = "剩 " + ex.WorkdaysLeft + " 天";
            }
        }

        // 轨道
        using (var track = new Pen(_pal.LineStrong, ringLw))
            g.DrawEllipse(track, ringCx - ringR, ringCy - ringR, ringR * 2, ringR * 2);
        if (pct is > 0)
        {
            using var arc = new Pen(bigColor, ringLw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, ringCx - ringR, ringCy - ringR, ringR * 2, ringR * 2, -90f, pct.Value / 100f * 360f);
        }

        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            using var fPct = DrawUtil.NumFont(16f, FontStyle.Bold);
            using var bPct = new SolidBrush(bigColor);
            g.DrawString(bigText, fPct, bPct, new RectangleF(ringCx - 38, ringCy - 17, 76, 20), sf);
            using var fLab = DrawUtil.Font(10f);
            using var bLab = new SolidBrush(_pal.Muted);
            g.DrawString("剩余", fLab, bLab, new RectangleF(ringCx - 38, ringCy + 3, 76, 15), sf);
        }

        // ---- 右侧文字 ----
        var mainX = r.X + 82;
        var mainW = r.Right - 10 - mainX;
        using var typo = DrawUtil.Typo();

        using (var fKey = DrawUtil.Font(11.5f))
        using (var bKey = new SolidBrush(_pal.Muted))
        {
            using var sfKey = DrawUtil.Typo();
            sfKey.FormatFlags |= StringFormatFlags.NoWrap;
            sfKey.Trimming = StringTrimming.EllipsisCharacter;
            g.DrawString(CurrentKeyLabel(), fKey, bKey, new RectangleF(mainX, r.Y + 8, mainW - 30, 17), sfKey);
        }

        using (var fRemain = DrawUtil.NumFont(18f, FontStyle.Bold))
        using (var bRemain = new SolidBrush(remainColor))
        using (var fUnit = DrawUtil.Font(11f))
        using (var bUnit = new SolidBrush(_pal.Muted))
        {
            var y = r.Y + 25;
            var w1 = g.MeasureString(remainText, fRemain, 1000, typo).Width;
            g.DrawString(remainText, fRemain, bRemain, mainX - 1, y, typo);
            if (remainUnit.Length > 0)
                g.DrawString(remainUnit, fUnit, bUnit, mainX - 1 + w1, y + 6, typo);
        }

        var metricTop = r.Y + 53;
        using var labelFont = DrawUtil.Font(10.5f);
        using var numberFont = DrawUtil.NumFont(12f, FontStyle.Bold);
        using var detailFont = DrawUtil.Font(10f);
        using var secondary = new SolidBrush(_pal.Muted);
        using var primary = new SolidBrush(_pal.Text);

        void Metric(float left, float width, string label, string value, string suffix = "")
        {
            g.DrawString(label, labelFont, secondary, left, metricTop, typo);
            var valueWidth = Measure(value, numberFont);
            var fits = valueWidth + Measure(suffix, detailFont) + 3 < width;
            g.DrawString(value, numberFont, primary, new RectangleF(left, metricTop + 15, width, 18), typo);
            if (suffix.Length > 0)
                g.DrawString(suffix, detailFont, secondary, fits ? left + valueWidth + 3 : left,
                    metricTop + (fits ? 17 : 30), typo);
        }

        typo.FormatFlags |= StringFormatFlags.NoWrap;
        typo.Trimming = StringTrimming.EllipsisCharacter;
        Metric(mainX, 69, "已用", usedText);
        Metric(mainX + 72, 76, "今日消耗", todayText);
        Metric(mainX + 151, mainW - 151, "今日上限", limitText, limitSub);

        var refreshHover = _hover == Hit.Refresh;
        DrawUtil.FillRound(g, _refreshRect, 7f, refreshHover ? _pal.PanelActive : _pal.Panel2);
        DrawUtil.DrawRound(g,
            new RectangleF(_refreshRect.X + 0.5f, _refreshRect.Y + 0.5f, _refreshRect.Width - 1f,
                _refreshRect.Height - 1f), 7f, _pal.Line, 1f);
        DrawRefreshGlyph(g, _refreshRect);
    }

    private void DrawRefreshGlyph(Graphics g, RectangleF rect)
    {
        var cx = rect.X + rect.Width / 2f;
        var cy = rect.Y + rect.Height / 2f;
        if (_refreshState == RefreshState.Busy)
        {
            UiIcons.DrawSpinner(g, cx, cy, 16f, _pal.Text, _spinAngle);
            return;
        }

        if (_refreshState == RefreshState.Done)
        {
            UiIcons.DrawCheck(g, cx, cy, 16f, _pal.Green);
            return;
        }

        UiIcons.DrawRefresh(g, cx, cy, 16f, _pal.Text);
    }

    private void DrawChartCardChrome(Graphics g)
    {
        // 卡片背景
        DrawUtil.FillRound(g, _chartCardRect, 10f, _pal.Bg);
        DrawUtil.DrawRound(g,
            new RectangleF(_chartCardRect.X + 0.5f, _chartCardRect.Y + 0.5f, _chartCardRect.Width - 1f,
                _chartCardRect.Height - 1f), 10f, _pal.Line, 1f);
    }

    private void DrawFooter(Graphics g)
    {
        using var line = new Pen(_pal.Line);
        g.DrawLine(line, 0, WinH - FooterH + .5f, WinW, WinH - FooterH + .5f);
        // 更新时间
        var rec = CurrentRecord();
        var interval = _state?.Settings.IntervalMin ?? 10;
        if (interval <= 0) interval = 10;
        var atText = rec != null && rec.At > 0 ? "更新于 " + Algorithms.HmFromTs(rec.At) : "尚未采样";
        using var fTime = DrawUtil.Font(11f);
        using var bTime = new SolidBrush(_pal.Muted);
        using var sfTime = DrawUtil.Typo(StringAlignment.Far);
        sfTime.LineAlignment = StringAlignment.Center;
        g.DrawString(atText + " · " + Algorithms.IntervalLabel(interval), fTime, bTime,
            new RectangleF(PadX, WinH - FooterH, WinW - PadX * 2, FooterH), sfTime);
    }

    // ================= 布局 =================

    // net48 的 TextRenderer 忽略 NoPadding（会多算 ~7~13px），统一用 TextCompat 的零边距测量
    private static float Measure(string text, Font font) => TextCompat.MeasureWidthNoPadding(text, font);

    private void LayoutAll()
    {
        _closeRect = new RectangleF(WinW - PadX - 28, (HeadH - 28) / 2f, 28, 28);
        _bellRect = new RectangleF(_closeRect.X - 32, _closeRect.Y, 28, 28);
        var headerLeft = _bellRect.X;
        var curRec = CurrentRecord();
        _errorRect = curRec != null && !curRec.Ok
            ? new RectangleF(headerLeft - 4f - 28f, _closeRect.Y, 28f, 28f)
            : RectangleF.Empty;

        // 余额卡片
        _summaryRect = new RectangleF(PadX, HeadH + CardGap, WinW - PadX * 2, SummaryH);
        _refreshRect = new RectangleF(_summaryRect.Right - 34, _summaryRect.Y + 8, 26, 26);

        // 图表卡片
        _chartCardRect = new RectangleF(PadX, _summaryRect.Bottom + CardGap, WinW - PadX * 2, ChartCardH);
        var chartX = _chartCardRect.X + 9;
        var chartY = _chartCardRect.Y + 7;
        var chartW = _chartCardRect.Width - 18;
        var chartH = _chartCardRect.Height - 14;
        var bounds = new Rectangle(
            (int)Math.Round(chartX * _scale), (int)Math.Round(chartY * _scale),
            (int)Math.Round(chartW * _scale), (int)Math.Round(chartH * _scale));
        _curveChart.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }
}
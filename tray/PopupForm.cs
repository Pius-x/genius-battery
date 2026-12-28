using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace BloodBarTray;

/// <summary>
/// 悬停任务栏组件展开的小面板（对齐 prototype/tray-v4.html 第 1 节：逻辑 420×464，按 DPI 等比缩放）。
/// 顶栏圆环 + 标题 + 关闭；余额卡片（86/88px 圆环 + 剩余 + 2×2 指标 + 右上角刷新）；
/// 图表卡片（tab + 日期 / 区间导航 + 图表，无底部汇总行）；底栏 34 高、设置按钮 26×26 仅图标。
/// 不含「全部密钥」列表。
/// </summary>
public sealed class PopupForm : Form
{
    private const int MaxOff = 29;
    private const int WinW = 420;
    private const int WinH = 464;
    private const int PadX = 14;
    private const int HeadH = 46;
    private const int CardGap = 10;
    private const int SummaryH = 150;
    private const int FooterH = 34;
    private const int ChartCardH = WinH - HeadH - CardGap - SummaryH - CardGap - FooterH;

    private readonly TrayContext _ctx;
    private Palette _pal = Palette.Dark;
    private AppState? _state;
    private string? _selectedKeyId;
    private string _tab = "curve";
    private int _dayOffset;
    private int _range = 7;
    private float _scale = 1f;
    private WindowCorners? _corners;
    private WindowAnimator? _anim;
    private bool _hiding;
    private enum RefreshState { Idle, Busy, Done }
    private RefreshState _refreshState = RefreshState.Idle;
    private float _spinAngle;
    private bool _noActivate;

    private readonly System.Windows.Forms.Timer _spinTimer = new() { Interval = 30 };
    private readonly System.Windows.Forms.Timer _doneTimer = new() { Interval = 3000 };

    private enum Hit { None, Close, Update, Error, Refresh, Settings, TabCurve, TabStats, Prev, Next, Today, Range7, Range14, Range30 }
    private Hit _hover = Hit.None;

    private readonly ChartPanel _curveChart = new();
    private readonly ChartPanel _barChart = new();

    // 布局矩形（逻辑像素；绘制前 g.ScaleTransform(_scale)，命中检测把鼠标坐标除以 _scale）
    private RectangleF _summaryRect, _chartCardRect;
    private RectangleF _closeRect, _updateRect, _errorRect, _refreshRect, _settingsRect;
    private RectangleF _tabCurveRect, _tabStatsRect;
    private RectangleF _prevRect, _nextRect, _todayRect, _dayRect;
    private RectangleF _range7Rect, _range14Rect, _range30Rect;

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

        _curveChart.BarClicked += _ => { };
        _barChart.BarClicked += off =>
        {
            _dayOffset = MathCompat.Clamp(off, 0, MaxOff);
            _tab = "curve";
            Render();
        };
        Controls.Add(_curveChart);
        Controls.Add(_barChart);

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
        _ctx.UpdateChanged += OnUpdateChanged;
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

    /// <summary>任务栏组件悬停时弹出：不抢焦点，淡入 + 上滑；由 TrayContext 的悬停定时器控制收起</summary>
    public void ShowHover(Point location)
    {
        _hiding = false;
        _noActivate = true;
        Anim.ShowAt(location, slideY: 8, durationMs: 160, activate: false);
        _noActivate = false;
    }

    /// <summary>主动弹出（抢焦点，托盘菜单等）：淡入 + 上滑</summary>
    public void ShowAnimated(Point location)
    {
        _hiding = false;
        Anim.ShowAt(location, slideY: 8, durationMs: 160, activate: true);
    }

    /// <summary>收起动画：淡出 + 下滑后隐藏；重复调用安全</summary>
    public void HideAnimated()
    {
        if (!Visible || _hiding) return;
        _hiding = true;
        Anim.PlayOut(slideY: 6, durationMs: 110, () => _hiding = false);
    }

    /// <summary>供原型截图使用：切换 tab / 偏移日期</summary>
    public void SetTab(string tab)
    {
        _tab = tab == "stats" ? "stats" : "curve";
        Render();
    }

    public void SetDayOffset(int off)
    {
        _dayOffset = MathCompat.Clamp(off, 0, MaxOff);
        Render();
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
                if (k.Id == _selectedKeyId) return g.Name + " / " + k.Name;
        return "未配置密钥";
    }

    private static DateTime DateOfOffset(int off) => DateTime.Today.AddDays(-off);

    private static string DayKeyOf(DateTime d) =>
        d.Year.ToString("0000") + "-" + d.Month.ToString("00") + "-" + d.Day.ToString("00");

    private static string ShortDay(int off)
    {
        var d = DateOfOffset(off);
        return d.Month.ToString("00") + "-" + d.Day.ToString("00");
    }

    private static string DayLabel(int off)
    {
        if (off == 0) return "今天";
        if (off == 1) return "昨天";
        return new[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" }[(int)DateOfOffset(off).DayOfWeek];
    }

    private List<ChartPanel.CurvePoint> SeriesFor(int off)
    {
        var list = new List<ChartPanel.CurvePoint>();
        if (_state == null || string.IsNullOrEmpty(_selectedKeyId)) return list;
        if (!_state.History.TryGetValue(_selectedKeyId!, out var byDay)) return list;
        var key = DayKeyOf(DateOfOffset(off));
        if (!byDay.TryGetValue(key, out var pts)) return list;
        foreach (var p in pts)
        {
            var d = DateTimeOffset.FromUnixTimeMilliseconds(p.T).LocalDateTime;
            list.Add(new ChartPanel.CurvePoint(d.Hour + d.Minute / 60.0, p.Today, p.Reset == true));
        }
        return list;
    }

    private List<ChartPanel.BarItem> BuildBars(int days, out bool hasRecord)
    {
        hasRecord = false;
        var items = new List<ChartPanel.BarItem>();
        var rec = CurrentRecord();
        var todayKey = DayKeyOf(DateTime.Today);
        Dictionary<string, List<HistoryPoint>>? byDay = null;
        if (_state != null && _selectedKeyId != null) _state.History.TryGetValue(_selectedKeyId, out byDay);

        for (var off = days - 1; off >= 0; off--)
        {
            var dayKey = DayKeyOf(DateOfOffset(off));
            List<HistoryPoint>? series = null;
            if (byDay != null && byDay.TryGetValue(dayKey, out var pts)) series = pts;
            if (series != null && series.Count > 0) hasRecord = true;
            double total = 0;
            if (off == 0 && rec != null && rec.Day == todayKey) total = rec.Today ?? 0;
            else if (series != null && series.Count > 0) total = series[^1].Today;
            var reset = series != null && series.Any(p => p.Reset == true);
            items.Add(new ChartPanel.BarItem(off, ShortDay(off), total, reset));
        }
        return items;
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
        try { await _ctx.SampleNowAsync(); } catch { /* 保持可用 */ }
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
        if (Visible) HideAnimated();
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
            _ctx.UpdateChanged -= OnUpdateChanged;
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
        var isCurve = _tab == "curve";
        if (_closeRect.Contains(x, y)) return Hit.Close;
        if (_ctx.UpdateAvailable != null && _updateRect.Contains(x, y)) return Hit.Update;
        if (_errorRect.Contains(x, y)) return Hit.Error;
        if (_refreshRect.Contains(x, y)) return Hit.Refresh;
        if (_settingsRect.Contains(x, y)) return Hit.Settings;
        if (_tabCurveRect.Contains(x, y)) return Hit.TabCurve;
        if (_tabStatsRect.Contains(x, y)) return Hit.TabStats;
        if (isCurve)
        {
            if (_prevRect.Contains(x, y)) return Hit.Prev;
            if (_nextRect.Contains(x, y)) return Hit.Next;
            if (_todayRect.Contains(x, y)) return Hit.Today;
        }
        else
        {
            if (_range7Rect.Contains(x, y)) return Hit.Range7;
            if (_range14Rect.Contains(x, y)) return Hit.Range14;
            if (_range30Rect.Contains(x, y)) return Hit.Range30;
        }
        return Hit.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTest(e.Location);
        if (hit == _hover) return;
        _hover = hit;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover == Hit.None) return;
        _hover = Hit.None;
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
            case Hit.Update:
                _ctx.OnUpdateClicked();
                break;
            case Hit.Error:
                ShowFailureDetails();
                break;
            case Hit.Refresh:
                _ = DoRefreshAsync();
                break;
            case Hit.Settings:
                HideAnimated();
                _ctx.ShowSettings();
                break;
            case Hit.TabCurve:
                if (_tab != "curve") { _tab = "curve"; Render(); }
                break;
            case Hit.TabStats:
                if (_tab != "stats") { _tab = "stats"; Render(); }
                break;
            case Hit.Prev:
                if (_dayOffset < MaxOff) { _dayOffset++; Render(); }
                break;
            case Hit.Next:
                if (_dayOffset > 0) { _dayOffset--; Render(); }
                break;
            case Hit.Today:
                if (_dayOffset != 0) { _dayOffset = 0; Render(); }
                break;
            case Hit.Range7:
                if (_range != 7) { _range = 7; Render(); }
                break;
            case Hit.Range14:
                if (_range != 14) { _range = 14; Render(); }
                break;
            case Hit.Range30:
                if (_range != 30) { _range = 30; Render(); }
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
        _curveChart.Visible = _tab == "curve";
        _barChart.Visible = _tab == "stats";
        Invalidate();
    }

    private void RenderChart(LatestRecord? rec)
    {
        var isCurve = _tab == "curve";
        if (isCurve)
        {
            if (string.IsNullOrEmpty(_selectedKeyId))
            {
                _curveChart.ShowEmpty("尚未配置密钥", _pal, _pal.Bg);
                return;
            }
            // 采样失败不清空已有曲线：history 未受影响，照常展示；失败详情由顶栏感叹号提示
            var series = SeriesFor(_dayOffset);
            if (series.Count == 0)
            {
                _curveChart.ShowEmpty("当日暂无采样", _pal, _pal.Bg);
                return;
            }
            var maxV = series.Max(p => p.Today);
            var step = Algorithms.NiceStep(maxV);
            var ymax = Math.Ceiling(maxV / step) * step;
            if (ymax <= 0) ymax = step;
            var expected = _dayOffset == 0 ? Algorithms.VisibleExpectedDaily(rec, ymax, DateTime.Now) : null;
            var pct = rec != null && rec.HasData ? (int)Math.Round(rec.Pct ?? 50) : 50;
            _curveChart.SetCurve(series, TierColor(pct), expected, _pal, _pal.Bg);
            return;
        }

        if (string.IsNullOrEmpty(_selectedKeyId))
        {
            _barChart.ShowEmpty("尚未配置密钥", _pal, _pal.Bg);
            return;
        }
        // 采样失败不清空已有统计：按 history 照常画（今日柱用保留的 today 旧值）
        if (rec == null)
        {
            _barChart.ShowEmpty("暂无历史数据", _pal, _pal.Bg);
            return;
        }
        var items = BuildBars(_range, out var hasRecord);
        if (!hasRecord)
        {
            _barChart.ShowEmpty("暂无历史数据", _pal, _pal.Bg);
            return;
        }
        _barChart.SetBars(items, _pal, _pal.Bg);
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
        var rec = CurrentRecord();
        var hasRec = rec != null && rec.HasData;
        var pct = hasRec ? (rec!.Exhausted ? 0 : MathCompat.Clamp((int)Math.Round(rec.Pct ?? 0), 0, 100)) : 0;
        var ringColor = hasRec ? (rec!.Exhausted ? _pal.Red : TierColor(pct)) : _pal.LineStrong;

        // 小圆环 22px（原型 .mini-ring）
        const float cx = 27f, r = 7f;
        var cy = HeadH / 2f;
        using (var track = new Pen(_pal.LineStrong, 2.6f))
            g.DrawEllipse(track, cx - r, cy - r, r * 2, r * 2);
        if (pct > 0)
        {
            using var arc = new Pen(ringColor, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, cx - r, cy - r, r * 2, r * 2, -90f, pct / 100f * 360f);
        }

        using (var f = DrawUtil.Font(16f, FontStyle.Bold))
        using (var b = new SolidBrush(_pal.Text))
        using (var sf = DrawUtil.Typo())
        {
            sf.LineAlignment = StringAlignment.Center;
            g.DrawString("Genius Battery", f, b, new RectangleF(46f, 0, 260f, HeadH), sf);
            using var fTag = DrawUtil.NumFont(9.5f, FontStyle.Bold);
            DrawVersionTag(g, 46f + Measure("Genius Battery", f) + 6f, HeadH / 2f, fTag);
        }

        // 更新提醒按钮（关闭按钮左侧，有新版本才显示）+ 采样失败感叹号（更新按钮左侧）
        DrawUpdateButton(g);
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

    /// <summary>顶栏更新按钮：空闲=下载图标+橙点，下载中=进度环，已下载=绿勾；悬停显示简要提示</summary>
    private void DrawUpdateButton(Graphics g)
    {
        var info = _ctx.UpdateAvailable;
        if (info == null) return;
        var r = _updateRect;
        var cx = r.X + r.Width / 2f;
        var cy = r.Y + r.Height / 2f;
        var downloading = _ctx.UpdateDownloading;
        var downloaded = _ctx.UpdateDownloaded;
        var hover = _hover == Hit.Update;

        if (hover && !downloading)
            DrawUtil.FillRound(g, r, 6f, downloaded ? Color.FromArgb(48, _pal.Green) : Color.FromArgb(48, _pal.Blue));

        if (downloading)
        {
            var p = (float)MathCompat.Clamp(_ctx.UpdateProgress, 0.0, 1.0);
            using var track = new Pen(_pal.LineStrong, 2f);
            g.DrawEllipse(track, cx - 7.5f, cy - 7.5f, 15f, 15f);
            if (p > 0.02f)
            {
                using var arc = new Pen(_pal.Blue, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(arc, cx - 7.5f, cy - 7.5f, 15f, 15f, -90f, p * 360f);
            }
        }
        else if (downloaded)
        {
            using (var bg = new SolidBrush(_pal.Green))
                g.FillEllipse(bg, cx - 8f, cy - 8f, 16f, 16f);
            UiIcons.DrawCheck(g, cx, cy, 12f, _pal.Panel);
        }
        else
        {
            UiIcons.DrawDownload(g, cx, cy, 16f, hover ? Color.White : _pal.Blue);
            using var dot = new SolidBrush(_pal.Orange);
            g.FillEllipse(dot, r.Right - 8f, r.Top + 4f, 6f, 6f);
        }

        if (!hover) return;
        var text = downloaded ? "已下载 " + info.Tag + " · 点击安装"
            : downloading ? "正在下载 " + (int)Math.Round(MathCompat.Clamp(_ctx.UpdateProgress, 0.0, 1.0) * 100) + "%"
            : "新版本 " + info.Tag + " · 点击下载";
        using var f = DrawUtil.Font(11.5f);
        var tw = Measure(text, f);
        var w = tw + 14f;
        const float h = 24f;
        var tip = new RectangleF(_updateRect.X - 6f - w, _updateRect.Y + (_updateRect.Height - h) / 2f, w, h);
        DrawUtil.FillRound(g, tip, 5f, _pal.TipBg);
        DrawUtil.DrawRound(g, new RectangleF(tip.X + 0.5f, tip.Y + 0.5f, tip.Width - 1f, tip.Height - 1f), 5f, _pal.TipBorder, 1f);
        using var brush = new SolidBrush(_pal.Text);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, brush, tip, sf);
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
        DrawUtil.DrawRound(g, new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f), 5f, _pal.TipBorder, 1f);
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

    private void OnUpdateChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(OnUpdateChanged)); } catch { }
            return;
        }
        LayoutAll();
        Invalidate();
    }

    private void DrawSummaryCard(Graphics g)
    {
        var r = _summaryRect;
        DrawUtil.FillRound(g, r, 10f, _pal.Bg);
        DrawUtil.DrawRound(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), 10f, _pal.Line, 1f);

        var rec = CurrentRecord();
        var hasKey = !string.IsNullOrEmpty(_selectedKeyId);

        // ---- 圆环图 88px ----
        var ringCx = r.X + 16 + 44f;
        var ringCy = r.Y + r.Height / 2f;
        const float ringR = 36f, ringLw = 6.4f;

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
            using var fPct = DrawUtil.NumFont(21f, FontStyle.Bold);
            using var bPct = new SolidBrush(bigColor);
            g.DrawString(bigText, fPct, bPct, new RectangleF(ringCx - 38, ringCy - 22, 76, 26), sf);
            using var fLab = DrawUtil.Font(11f);
            using var bLab = new SolidBrush(_pal.Muted);
            g.DrawString("剩余", fLab, bLab, new RectangleF(ringCx - 38, ringCy + 3, 76, 15), sf);
        }

        // ---- 右侧文字 ----
        var mainX = r.X + 16 + 88 + 14;
        var mainW = r.Right - 14 - 26 - mainX;
        using var typo = DrawUtil.Typo();

        using (var fKey = DrawUtil.Font(12.5f))
        using (var bKey = new SolidBrush(_pal.Muted))
        {
            var sfKey = DrawUtil.Typo();
            sfKey.Trimming = StringTrimming.EllipsisCharacter;
            g.DrawString(CurrentKeyLabel(), fKey, bKey, new RectangleF(mainX, r.Y + 8, mainW, 18), sfKey);
        }

        using (var fRemain = DrawUtil.NumFont(23f, FontStyle.Bold))
        using (var bRemain = new SolidBrush(remainColor))
        using (var fUnit = DrawUtil.Font(13f))
        using (var bUnit = new SolidBrush(_pal.Muted))
        {
            var y = r.Y + 25;
            var w1 = g.MeasureString(remainText, fRemain, 1000, typo).Width;
            g.DrawString(remainText, fRemain, bRemain, mainX - 1, y, typo);
            if (remainUnit.Length > 0)
                g.DrawString(remainUnit, fUnit, bUnit, mainX - 1 + w1, y + 12, typo);
        }

        // ---- 2×2 指标 ----
        var metricGap = 14f;
        var metricW = (mainW - metricGap) / 2f;
        // 两行指标间距按「标签行高 + 数值行高」留足，避免上一行数值压到下一行标签
        var m1 = r.Y + 61;
        var m2 = r.Y + 106;
        using var fLbl = DrawUtil.Font(12f);
        using var fVal = DrawUtil.NumFont(16.5f, FontStyle.Bold);
        using var fSmall = DrawUtil.Font(10.5f);
        using var bLbl = new SolidBrush(_pal.Muted);
        using var bVal = new SolidBrush(_pal.Text);
        DrawMetric(g, typo, fLbl, fVal, fSmall, bLbl, bVal, mainX, m1, metricW, "剩余",
            hasKey && rec != null && (rec.HasData || rec.Ok) ? FmtYuan(rec.Exhausted ? 0 : rec.Remain ?? Math.Max(0, (rec.Total ?? 0) - (rec.Used ?? 0))) : "—", "");
        DrawMetric(g, typo, fLbl, fVal, fSmall, bLbl, bVal, mainX + metricW + metricGap, m1, metricW, "已用", usedText, "");
        DrawMetric(g, typo, fLbl, fVal, fSmall, bLbl, bVal, mainX, m2, metricW, "今日消耗", todayText, "");
        DrawMetric(g, typo, fLbl, fVal, fSmall, bLbl, bVal, mainX + metricW + metricGap, m2, metricW, "今日上限", limitText, limitSub);

        // ---- 右上角刷新按钮（28×28，270° 圆弧 + 折角箭头） ----
        var refreshHover = _hover == Hit.Refresh;
        DrawUtil.FillRound(g, _refreshRect, 7f, refreshHover ? _pal.PanelActive : _pal.Panel2);
        DrawUtil.DrawRound(g, new RectangleF(_refreshRect.X + 0.5f, _refreshRect.Y + 0.5f, _refreshRect.Width - 1f, _refreshRect.Height - 1f), 7f, _pal.Line, 1f);
        DrawRefreshGlyph(g, _refreshRect);
    }

    private static void DrawMetric(Graphics g, StringFormat typo, Font fLbl, Font fVal, Font fSmall,
        SolidBrush bLbl, SolidBrush bVal, float x, float y, float w, string label, string value, string sub)
    {
        g.DrawString(label, fLbl, bLbl, x, y, typo);
        g.DrawString(value, fVal, bVal, x, y + 16.5f, typo);
        if (sub.Length == 0) return;
        var vw = g.MeasureString(value, fVal, 1000, typo).Width;
        g.DrawString(sub, fSmall, bLbl, x + vw + 3f, y + 23f, typo);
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
        DrawUtil.DrawRound(g, new RectangleF(_chartCardRect.X + 0.5f, _chartCardRect.Y + 0.5f, _chartCardRect.Width - 1f, _chartCardRect.Height - 1f), 10f, _pal.Line, 1f);

        // tabs
        DrawTab(g, _tabCurveRect, "当日曲线", _tab == "curve", _hover == Hit.TabCurve);
        DrawTab(g, _tabStatsRect, "每日统计", _tab == "stats", _hover == Hit.TabStats);

        if (_tab == "curve")
        {
            DrawNavButton(g, _prevRect, "‹", _dayOffset < MaxOff, _hover == Hit.Prev);
            DrawNavButton(g, _nextRect, "›", _dayOffset > 0, _hover == Hit.Next);
            using var fDay = DrawUtil.Font(13.5f, FontStyle.Bold);
            using var bDay = new SolidBrush(_pal.Text);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(ShortDay(_dayOffset) + " " + DayLabel(_dayOffset), fDay, bDay, _dayRect, sf);
            if (_dayOffset > 0)
                DrawTodayButton(g, _todayRect, _hover == Hit.Today);
        }
        else
        {
            DrawRange(g, _range7Rect, "近 7 天", _range == 7, _hover == Hit.Range7);
            DrawRange(g, _range14Rect, "近 14 天", _range == 14, _hover == Hit.Range14);
            DrawRange(g, _range30Rect, "近 30 天", _range == 30, _hover == Hit.Range30);
        }
    }

    private void DrawTab(Graphics g, RectangleF rect, string text, bool active, bool hover)
    {
        if (hover && !active)
            DrawUtil.FillRound(g, new RectangleF(rect.X, rect.Y + 2, rect.Width, rect.Height - 2), 6f, _pal.Panel2);
        using var f = DrawUtil.Font(14f, active ? FontStyle.Bold : FontStyle.Regular);
        using var b = new SolidBrush(active ? _pal.Text : _pal.Muted);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, b, rect, sf);
        if (!active) return;
        var tw = Measure(text, f);
        var x1 = rect.X + (rect.Width - tw) / 2f;
        using var pen = new Pen(_pal.Text, 2f);
        g.DrawLine(pen, x1, rect.Bottom - 5f, x1 + tw, rect.Bottom - 5f);
    }

    private void DrawNavButton(Graphics g, RectangleF rect, string text, bool enabled, bool hover)
    {
        if (hover && enabled)
            DrawUtil.FillRound(g, rect, 6f, _pal.Panel2);
        using var f = DrawUtil.Font(17f);
        using var b = new SolidBrush(enabled ? _pal.Muted : Color.FromArgb(56, _pal.Muted));
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, b, rect, sf);
    }

    private void DrawTodayButton(Graphics g, RectangleF rect, bool hover)
    {
        DrawUtil.FillRound(g, rect, 5f, hover ? _pal.PanelActive : _pal.Panel2);
        DrawUtil.DrawRound(g, new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f), 5f, _pal.Line, 1f);
        using var f = DrawUtil.Font(11.5f);
        using var b = new SolidBrush(_pal.Text);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("今天", f, b, rect, sf);
    }

    private void DrawRange(Graphics g, RectangleF rect, string text, bool active, bool hover)
    {
        if (hover && !active)
            DrawUtil.FillRound(g, rect, 6f, _pal.Panel2);
        using var f = DrawUtil.Font(13f, active ? FontStyle.Bold : FontStyle.Regular);
        using var b = new SolidBrush(active ? _pal.Text : _pal.Muted);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, b, rect, sf);
    }

    private void DrawFooter(Graphics g)
    {
        // 设置齿轮图标按钮（26×26，仅图标）
        var hover = _hover == Hit.Settings;
        DrawUtil.FillRound(g, _settingsRect, 6f, hover ? _pal.PanelActive : _pal.Panel2);
        DrawUtil.DrawRound(g, new RectangleF(_settingsRect.X + 0.5f, _settingsRect.Y + 0.5f, _settingsRect.Width - 1f, _settingsRect.Height - 1f), 6f, _pal.Line, 1f);
        UiIcons.DrawGear(g, _settingsRect.X + _settingsRect.Width / 2f, _settingsRect.Y + _settingsRect.Height / 2f, 15f, _pal.Text);

        // 更新时间
        var rec = CurrentRecord();
        var interval = _state?.Settings.IntervalMin ?? 10;
        if (interval <= 0) interval = 10;
        var atText = rec != null && rec.At > 0 ? "更新于 " + Algorithms.HmFromTs(rec.At) : "尚未采样";
        using var fTime = DrawUtil.Font(12f);
        using var bTime = new SolidBrush(_pal.Muted);
        using var sfTime = DrawUtil.Typo(StringAlignment.Far);
        sfTime.LineAlignment = StringAlignment.Center;
        g.DrawString(atText + " · 每 " + interval + " 分钟", fTime, bTime,
            new RectangleF(PadX, WinH - FooterH, WinW - PadX * 2, FooterH), sfTime);
    }

    // ================= 布局 =================

    // net48 的 TextRenderer 忽略 NoPadding（会多算 ~7~13px），统一用 TextCompat 的零边距测量
    private static float Measure(string text, Font font) => TextCompat.MeasureWidthNoPadding(text, font);

    private void LayoutAll()
    {
        // 顶栏按钮：关闭 ✕ + 左侧更新按钮（有新版本才显示）+ 采样失败感叹号（当前密钥失败时显示，在更新按钮左侧）
        _closeRect = new RectangleF(WinW - PadX - 28, (HeadH - 28) / 2f, 28, 28);
        var headerLeft = _closeRect.X;
        if (_ctx.UpdateAvailable != null)
        {
            _updateRect = new RectangleF(headerLeft - 4f - 28f, _closeRect.Y, 28f, 28f);
            headerLeft = _updateRect.X;
        }
        else
        {
            _updateRect = RectangleF.Empty;
        }
        var curRec = CurrentRecord();
        _errorRect = curRec != null && !curRec.Ok
            ? new RectangleF(headerLeft - 4f - 28f, _closeRect.Y, 28f, 28f)
            : RectangleF.Empty;

        // 余额卡片
        _summaryRect = new RectangleF(PadX, HeadH + CardGap, WinW - PadX * 2, SummaryH);
        _refreshRect = new RectangleF(_summaryRect.Right - 10 - 28, _summaryRect.Y + 10, 28, 28);

        // 图表卡片
        _chartCardRect = new RectangleF(PadX, _summaryRect.Bottom + CardGap, WinW - PadX * 2, ChartCardH);
        var cardX = _chartCardRect.X + 10;
        var tabY = _chartCardRect.Y + 1 + 6;

        using (var fBold = DrawUtil.Font(14f, FontStyle.Bold))
        {
            var w1 = Measure("当日曲线", fBold) + 16;
            var w2 = Measure("每日统计", fBold) + 16;
            _tabCurveRect = new RectangleF(cardX, tabY, w1, 32);
            _tabStatsRect = new RectangleF(cardX + w1 + 2, tabY, w2, 32);
        }

        var right = _chartCardRect.Right - 1 - 10;
        _prevRect = _nextRect = _todayRect = _dayRect = RectangleF.Empty;
        _range7Rect = _range14Rect = _range30Rect = RectangleF.Empty;
        if (_tab == "curve")
        {
            // 从右往左：› | 日期 96 宽 | ‹ |（仅历史日期）今天 52 宽
            _nextRect = new RectangleF(right - 24, tabY + 4, 24, 24);
            var dayX = _nextRect.X - 2 - 96;
            _dayRect = new RectangleF(dayX, tabY + 4, 96, 24);
            _prevRect = new RectangleF(dayX - 2 - 24, tabY + 4, 24, 24);
            if (_dayOffset > 0)
                _todayRect = new RectangleF(_prevRect.X - 4 - 52, tabY + 4, 52, 24);
        }
        else
        {
            using var f = DrawUtil.Font(13f);
            var w30 = Measure("近 30 天", f) + 14;
            var w14 = Measure("近 14 天", f) + 14;
            var w7 = Measure("近 7 天", f) + 14;
            var rangeY = tabY + 4;
            _range30Rect = new RectangleF(right - w30, rangeY, w30, 24);
            _range14Rect = new RectangleF(_range30Rect.X - w14 - 2, rangeY, w14, 24);
            _range7Rect = new RectangleF(_range14Rect.X - w7 - 2, rangeY, w7, 24);
        }

        // 图表区域：370 宽，按 360:160 取高 164
        var chartX = _chartCardRect.X + 1 + 10;
        var chartY = tabY + 32 + 2;
        var chartW = _chartCardRect.Width - 2 - 20;
        var chartH = (float)Math.Floor(chartW * 160.0 / 360.0);
        var bounds = new Rectangle(
            (int)Math.Round(chartX * _scale), (int)Math.Round(chartY * _scale),
            (int)Math.Round(chartW * _scale), (int)Math.Round(chartH * _scale));
        _curveChart.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        _barChart.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);

        // 底栏
        _settingsRect = new RectangleF(PadX, WinH - FooterH + (FooterH - 26) / 2f, 26, 26);
    }
}

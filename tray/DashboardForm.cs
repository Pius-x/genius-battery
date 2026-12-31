using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BloodBarTray;

/// <summary>
/// 点击任务栏组件 / 托盘左键后打开的大面板（对齐 prototype/tray-v6.html 第 2 节：逻辑 900×700，按 DPI 等比缩放）。
/// 顶栏品牌圆环 + 关闭；主体全宽：余额卡（圆环图 / 剩余 / 四列指标 / 右上刷新）
/// 与图表卡（当日曲线 / 每日统计，Y 轴刻度带 ¥）；底栏设置图标与更新时间。
/// 多密钥时大面板右缘中部显示「总剩余」半边进度条（22×120，填充 = 全部密钥剩余合计 / 总额，无文字数字，
/// 左侧居中线性 chevron）：悬停加宽并浮出金额提示，点击从右侧滑入密钥浮窗（点行切换并收起、点外部 / Esc 收起）。
/// 单密钥时不显示进度条。
/// </summary>
public sealed class DashboardForm : Form
{
    private const int WinW = 900;
    private const int WinH = 700;
    private const int PadX = 24;
    private const int HeaderH = 56;
    private const int FooterH = 48;
    private const int BodyTopGap = 14;
    private const int BodyBottomGap = 12;
    private const int SummaryH = 180;
    private const int CardGap = 14;
    private const int KeyRowH = 82;
    private const int KeyRowGap = 8;
    private const int MaxOff = 29;
    private const int FlyoutW = 348;
    private const int FlyoutOpenMs = 190;
    private const int FlyoutCloseMs = 150;
    private const float SideW = 22f; // 右缘总剩余半边进度条宽
    private const float SideWHover = 28f; // 悬停加宽（用于命中与绘制）
    private const float SideH = 120f;

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 2;

    private static readonly int[] RangeVals = { 7, 14, 30 };
    private static readonly string[] RangeLabels = { "近 7 天", "近 14 天", "近 30 天" };

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);


    private enum RefreshState
    {
        Idle,
        Busy,
        Done
    }

    private readonly TrayContext _ctx;
    private readonly WheelRouter _wheelRouter;
    private Palette _pal = Palette.Dark;
    private AppState? _state;
    private readonly List<(string Id, string GroupName, string KeyName)> _entries = new();
    private readonly List<(GroupConfig Group, KeyConfig? Key, UsageTotal Usage)> _listItems = new();
    private readonly ToolTip _feedback = new();
    private RectangleF _alertsRect;
    private bool _alertsOnly, _hoverAlert;
    private int _alertCount;
    private string? _selectedKeyId;
    private string _tab = "curve";
    private int _dayOffset;
    private int _range = 7;
    private int _keyScroll;
    private string _chartInfo = "";
    private float _scale = 1f;
    private WindowCorners? _corners;
    private WindowAnimator? _anim;

    // 刷新按钮状态：忙碌时旋转弧线，完成后绿色对勾禁用 3 秒
    private RefreshState _refreshState = RefreshState.Idle;
    private float _spinAngle;
    private readonly System.Windows.Forms.Timer _spinTimer = new() { Interval = 50 };
    private readonly System.Windows.Forms.Timer _doneTimer = new() { Interval = 3000 };

    // 密钥浮窗：展开目标状态 + 动画进度（0 收起 / 1 展开），16ms 定时器驱动
    private readonly FlyoutPanel _flyout;
    private readonly System.Windows.Forms.Timer _flyoutAnimTimer = new() { Interval = 10 };
    private readonly Stopwatch _flyoutClock = new();
    private float _flyoutStart;
    private bool _flyoutOpen;
    private float _flyoutProgress;
    private int _flyoutHoverRow = -1;
    private bool _copyHover;
    private bool _updatePressed;
    private const int ManageHeight = 50;

    private RectangleF ManageRect => _alertsOnly
        ? RectangleF.Empty
        : new RectangleF(0, _flyoutRect.Height - ManageHeight, FlyoutW, ManageHeight);

    private readonly List<int> _rowTops = new();
    private const int GroupLabelHeight = 28;
    private const int ListTop = 52;
    private int ListHeight => _rowTops.Count == 0 ? 0 : _rowTops[_rowTops.Count - 1] + KeyRowH;

    // 悬停状态
    private bool _hoverClose, _hoverRefresh, _hoverSettings, _hoverDay, _hoverSide, _hoverUpdate, _hoverError;
    private int _hoverTab = -1, _hoverNav = -1, _hoverRange = -1;

    // 运行期布局（逻辑像素）
    private RectangleF _summaryRect;
    private RectangleF _chartCardRect;
    private RectangleF _flyoutRect;
    private RectangleF _listRect;
    private RectangleF _localList;
    private RectangleF _ringRect;
    private RectangleF _refreshRect;
    private RectangleF _closeRect;
    private RectangleF _updateRect;
    private RectangleF _errorRect; // 顶栏采样失败感叹号（当前密钥 ok=false 时显示，位于更新按钮左侧）
    private RectangleF _sideRect; // 右缘总剩余进度条（默认宽 22，贴右边缘垂直居中）
    private RectangleF _settingsRect;
    private RectangleF _tabCurveRect;
    private RectangleF _tabStatsRect;
    private RectangleF _prevRect;
    private RectangleF _nextRect;
    private RectangleF _dayRect;
    private readonly RectangleF[] _rangeRects = new RectangleF[3];
    private RectangleF _chartHostRect;
    private RectangleF _infoRect;

    // 图表控件（宿主提供卡片底色，ChartPanel 内部按 Parent.BackColor 清底）
    private readonly Panel _chartHost;
    private readonly ChartPanel _curveChart = new();
    private readonly ChartPanel _barChart = new();

    /// <summary>滚轮路由：WM_MOUSEWHEEL 只发给焦点控件，光标位于密钥浮窗列表上时兜底转发滚动</summary>
    private sealed class WheelRouter : IMessageFilter
    {
        private const int WM_MOUSEWHEEL = 0x020A;
        private readonly DashboardForm _form;

        public WheelRouter(DashboardForm form)
        {
            _form = form;
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL) return false;
            if (_form.IsDisposed || !_form.Visible || Form.ActiveForm != _form) return false;
            if (!_form.IsFlyoutActive) return false;
            if (_form.MaxKeyScroll() <= 0) return false;
            var list = _form._listRect;
            var sc = _form._scale;
            var rect = _form.RectangleToScreen(new Rectangle(
                (int)Math.Round(list.X * sc), (int)Math.Round(list.Y * sc),
                (int)Math.Round(list.Width * sc), (int)Math.Round(list.Height * sc)));
            if (!rect.Contains(Cursor.Position)) return false;
            var delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            _form.ScrollKeyList(delta);
            return true;
        }
    }

    /// <summary>右侧密钥浮窗（子控件，覆盖在图表子控件之上；左侧圆角由 Region 裁剪，右侧贴齐面板右边框）</summary>
    private sealed class FlyoutPanel : Control
    {
        private readonly DashboardForm _form;
        private Bitmap? _frame;
        private Bitmap? _backdrop;
        private int Offset => (int)Math.Round(Width * (1 - _form._flyoutProgress));

        public FlyoutPanel(DashboardForm form)
        {
            _form = form;
            DoubleBuffered = true;
            TabStop = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                                             | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void ClearFrame()
        {
            _frame?.Dispose();
            _frame = null;
            _backdrop?.Dispose();
            _backdrop = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ClearFrame();
            base.Dispose(disposing);
        }

        private void PrepareFrames()
        {
            if (_backdrop != null && _frame != null) return;
            ClearFrame();
            _backdrop = new Bitmap(Width, Height);
            using (var graphics = Graphics.FromImage(_backdrop))
            {
                DrawUtil.InitGraphics(graphics);
                graphics.Clear(_form._pal.Panel);
                graphics.TranslateTransform(-Left, -Top);
                graphics.ScaleTransform(_form._scale, _form._scale);
                _form.DrawDashboardBody(graphics);
            }

            Control chart = _form._curveChart.Visible ? _form._curveChart : _form._barChart;
            if (chart.Width > 0 && chart.Height > 0)
            {
                using var plot = new Bitmap(chart.Width, chart.Height);
                chart.DrawToBitmap(plot, chart.ClientRectangle);
                using var graphics = Graphics.FromImage(_backdrop);
                graphics.DrawImageUnscaled(plot, _form._chartHost.Left - Left, _form._chartHost.Top - Top);
            }

            _frame = new Bitmap(Width, Height);
            using var foreground = Graphics.FromImage(_frame);
            PaintRows(foreground);
        }

        private void PaintRows(Graphics graphics)
        {
            DrawUtil.InitGraphics(graphics);
            graphics.ScaleTransform(_form._scale, _form._scale);
            _form.DrawFlyoutContent(graphics);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try
            {
                if (!_form._flyoutAnimTimer.Enabled)
                {
                    PaintRows(e.Graphics);
                    return;
                }

                PrepareFrames();
                e.Graphics.DrawImageUnscaled(_backdrop!, 0, 0);
                e.Graphics.DrawImageUnscaled(_frame!, Offset, 0);
            }
            catch (Exception ex)
            {
                CrashLog.Write("Flyout", ex);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_form._flyoutAnimTimer.Enabled) return;
            var row = _form.FlyoutRowAt(e.Location);
            var copy = _form.CopyHit(row, e.Location);
            if (row >= 0 && row == _form._flyoutHoverRow && copy == _form._copyHover) return;
            _form._copyHover = copy;
            _form._flyoutHoverRow = row;
            Cursor = row >= 0 || _form.ManageRect.Contains(e.X / _form._scale, e.Y / _form._scale) ||
                     (e.Y / _form._scale < ListTop && e.X / _form._scale > FlyoutW - 48)
                ? Cursors.Hand
                : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_form._flyoutHoverRow == -1) return;
            _form._flyoutHoverRow = -1;
            _form._copyHover = false;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            try
            {
                if (_form._flyoutAnimTimer.Enabled)
                {
                    if (_form._flyoutOpen) _form.CloseFlyout();
                    else _form.OpenFlyout(_form._alertsOnly);
                    return;
                }

                if (!_form._flyoutOpen) return;
                if (_form.ManageRect.Contains(e.X / _form._scale, e.Y / _form._scale))
                {
                    _form.CloseFlyout();
                    _form._ctx.ShowSettings();
                    return;
                }

                if (e.X / _form._scale > FlyoutW - 48 && e.Y / _form._scale < ListTop)
                {
                    _form.CloseFlyout();
                    return;
                }

                var row = _form.FlyoutRowAt(e.Location);
                _form.ActivateRow(row, e.Location);
            }
            catch (Exception ex)
            {
                CrashLog.Write("Flyout", ex);
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _form.ScrollKeyList(e.Delta);
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
            cp.Style |= 0x02000000; // WS_CLIPCHILDREN：父窗体自绘不覆盖图表子控件
            cp.Style |= 0x00020000; // WS_MINIMIZEBOX：让任务栏按钮「再次点击收起 / 再点还原」生效
            return cp;
        }
    }

    public DashboardForm(TrayContext ctx)
    {
        _ctx = ctx;
        _pal = Palette.Current();
        _wheelRouter = new WheelRouter(this);

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        Text = "Genius Battery";
        Icon = IconPainter.Create(new ActionState(IconKind.Ok, "63", 63, 63, 315.6, "ok"), null, 32);
        ClientSize = new Size(WinW, WinH);
        BackColor = _pal.Panel;
        ForeColor = _pal.Text;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                                         | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        // 图表宿主（宿主底色 = 卡片底色，ChartPanel 清底时使用）
        _chartHost = new Panel { TabStop = false, BackColor = _pal.Bg };
        _curveChart.Dock = DockStyle.Fill;
        _barChart.Dock = DockStyle.Fill;
        _chartHost.Controls.Add(_curveChart);
        _chartHost.Controls.Add(_barChart);
        _chartHost.MouseEnter += (_, __) => ClearHoverSafe();
        _chartHost.MouseDown += (_, __) =>
        {
            if (_flyoutOpen) CloseFlyout();
        };
        _curveChart.MouseDown += (_, __) =>
        {
            if (_flyoutOpen) CloseFlyout();
        };
        _barChart.MouseDown += (_, __) =>
        {
            if (_flyoutOpen) CloseFlyout();
        };
        _barChart.BarClicked += OnBarClicked;
        Controls.Add(_chartHost);

        _flyout = new FlyoutPanel(this) { Visible = false, BackColor = _pal.Bg };
        Controls.Add(_flyout);
        _flyout.BringToFront();

        _spinTimer.Tick += (_, __) => OnSpinTick();
        _doneTimer.Tick += (_, __) => OnDoneTick();
        _flyoutAnimTimer.Tick += (_, __) => OnFlyoutAnimTick();
        _ctx.UpdateChanged += OnUpdateChanged;

        LayoutAll();
    }

    /// <summary>绑定最新状态（由 TrayContext 在打开 / 采样完成 / 主题切换时调用）</summary>
    public void Bind(AppState state)
    {
        try
        {
            _state = state;
            _pal = Palette.Current();
            ApplyPalette();
            RebuildEntries();
            Render();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    /// <summary>供预览截图使用：切换 tab（"curve" / "stats"）</summary>
    public void SetTab(string tab)
    {
        try
        {
            _tab = tab == "stats" ? "stats" : "curve";
            Render();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    /// <summary>供预览截图使用：切到指定历史日期偏移（0 = 今天）</summary>
    public void SetDayOffset(int off)
    {
        try
        {
            _dayOffset = MathCompat.Clamp(off, 0, MaxOff);
            Render();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    private WindowAnimator Anim => _anim ??= new WindowAnimator(this, o => _corners?.SetOpacity(o));

    /// <summary>弹出大面板：淡入 + 轻微上滑（首次显示由 CenterScreen 居中后再做动画）</summary>
    public void ShowAnimated()
    {
        Anim.ShowCentered(slideY: 10, durationMs: 190);
    }

    /// <summary>收起大面板：淡出 + 轻微下滑后隐藏</summary>
    public void HideAnimated()
    {
        if (Visible) Anim.PlayOut(slideY: 8, durationMs: 130);
    }

    /// <summary>若正处在收起动画中（再次点击任务栏按钮 / 托盘 / 组件）：取消收起、恢复显示</summary>
    public void CancelHideAnimation()
    {
        _anim?.SnapVisible();
    }

    /// <summary>供预览截图使用：直接展开 / 收起密钥浮窗</summary>
    public void SetFlyoutOpen(bool open)
    {
        try
        {
            _flyoutOpen = open && _entries.Count >= 2;
            _flyoutProgress = _flyoutOpen ? 1f : 0f;
            _flyoutAnimTimer.Stop();
            _flyout.ClearFrame();
            LayoutAll();
            PositionFlyout();
            Invalidate();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    /// <summary>供预览截图使用：强制右缘总剩余进度条为悬停态（验证加宽与金额提示）</summary>
    internal void SetSideHoverForPreview(bool hover)
    {
        _hoverSide = hover;
        Invalidate();
    }

    /// <summary>预览截图用：把浮窗内容直接合成到整窗位图上（浮窗是分层子控件，DrawToBitmap 不保证能取到像素）</summary>
    internal void DrawFlyoutForPreview(Bitmap target)
    {
        if (!_flyout.Visible || _flyout.Width <= 0 || _flyout.Height <= 0) return;
        using var g = Graphics.FromImage(target);
        DrawUtil.InitGraphics(g);
        var state = g.Save();
        g.TranslateTransform(_flyout.Left, _flyout.Top);
        g.ScaleTransform(_scale, _scale);
        DrawFlyoutContent(g);
        g.Restore(state);
    }

    // ================= 数据 =================

    private void RebuildEntries()
    {
        if (_state == null) return;
        _entries.Clear();
        foreach (var g in _state.Groups)
        foreach (var k in g.Keys)
            _entries.Add((k.Id, g.Name, k.Name));

        var ids = _entries.Select(e => e.Id).ToHashSet();
        if (string.IsNullOrEmpty(_selectedKeyId) || !ids.Contains(_selectedKeyId!))
        {
            var prefer = _state.Settings.IconKeyId;
            _selectedKeyId = !string.IsNullOrEmpty(prefer) && ids.Contains(prefer!)
                ? prefer
                : _entries.Count > 0
                    ? _entries[0].Id
                    : null;
        }
    }

    private void BuildListItems()
    {
        _listItems.Clear();
        _rowTops.Clear();
        _flyoutHoverRow = -1;
        _copyHover = false;
        if (_state == null) return;
        var alerts = Algorithms.Alerts(_state).ToList();
        _alertCount = alerts.Count;
        if (_alertsOnly) _listItems.AddRange(alerts);
        else
        {
            foreach (var group in _state.Groups)
            foreach (var key in group.Keys)
            {
                _state.Latest.TryGetValue(key.Id, out var record);
                _listItems.Add((group, key, Algorithms.UsageOf(record)));
            }
        }

        var top = 0;
        for (var index = 0; index < _listItems.Count; index++)
        {
            if (ShowGroupLabel(index)) top += GroupLabelHeight;
            _rowTops.Add(top);
            top += KeyRowH + KeyRowGap;
        }
    }

    private bool ShowGroupLabel(int index) => !_alertsOnly && _state!.Groups.Count > 1 &&
                                              (index == 0 || _listItems[index - 1].Group != _listItems[index].Group);

    private static RectangleF CopyBounds(RectangleF row) => new(row.X + 8, row.Y + 31, 169, 27);

    private bool CopyHit(int index, Point point) => !_alertsOnly && index >= 0 && index < _rowTops.Count &&
                                                    CopyBounds(FlyoutRowRect(index))
                                                        .Contains(point.X / _scale, point.Y / _scale);

    internal void ShowFeedback(string message)
    {
        if (Visible && !IsDisposed) _feedback.Show(message, this, Width / 2 - 70, Height - 65, 2200);
    }

    private void ActivateRow(int index, Point point)
    {
        if (index < 0 || index >= _listItems.Count) return;
        var item = _listItems[index];
        if (_alertsOnly || item.Key == null)
        {
            CloseFlyout();
            _ctx.ShowSettings(false, item.Group.Id, item.Key?.Id);
            return;
        }

        if (CopyHit(index, point))
        {
            try
            {
                if (item.Key.Secret.Length == 0) return;
                Clipboard.SetText(item.Key.Secret);
                ShowFeedback("已复制完整密钥");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                ShowFeedback("剪贴板被占用，请重试");
            }

            return;
        }

        SelectKey(item.Key.Id);
    }

    private LatestRecord? CurrentRecord()
    {
        if (_state == null || string.IsNullOrEmpty(_selectedKeyId)) return null;
        return _state.Latest.TryGetValue(_selectedKeyId!, out var rec) ? rec : null;
    }

    private string SelectedKeyLabel()
    {
        if (string.IsNullOrEmpty(_selectedKeyId)) return "尚未配置密钥";
        var idx = _entries.FindIndex(e => e.Id == _selectedKeyId);
        return idx >= 0 ? _entries[idx].GroupName + " / " + _entries[idx].KeyName : "尚未配置密钥";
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

    // ================= 事件 =================

    private async Task DoRefreshAsync()
    {
        if (_refreshState != RefreshState.Idle || _state == null) return;
        try
        {
            _refreshState = RefreshState.Busy;
            _spinAngle = 0f;
            _spinTimer.Start();
            InvalidateRefreshArea();
            RecomputeHover();

            var sw = Stopwatch.StartNew();
            try
            {
                await _ctx.SampleNowAsync();
            }
            catch (Exception ex)
            {
                CrashLog.Write("Dashboard", ex);
            }

            var remain = 800 - (int)sw.ElapsedMilliseconds;
            if (remain > 0) await Task.Delay(remain);
            if (IsDisposed) return;

            _spinTimer.Stop();
            _refreshState = RefreshState.Done;
            _doneTimer.Stop();
            _doneTimer.Start();
            InvalidateRefreshArea();
            RecomputeHover();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
            _spinTimer.Stop();
            _refreshState = RefreshState.Idle;
            InvalidateRefreshArea();
        }
    }

    private void OnSpinTick()
    {
        try
        {
            _spinAngle = (_spinAngle + 24f) % 360f;
            InvalidateRefreshArea();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    private void OnDoneTick()
    {
        try
        {
            _doneTimer.Stop();
            _refreshState = RefreshState.Idle;
            InvalidateRefreshArea();
            RecomputeHover();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    private void OnBarClicked(int off)
    {
        try
        {
            _dayOffset = MathCompat.Clamp(off, 0, MaxOff);
            _tab = "curve";
            Render();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Application.AddMessageFilter(_wheelRouter);
        ApplyDpi();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        Application.RemoveMessageFilter(_wheelRouter);
        base.OnHandleDestroyed(e);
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
        PositionFlyout();
        Invalidate(true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode != Keys.Escape) return;
        try
        {
            if (IsFlyoutActive)
            {
                CloseFlyout();
                return;
            }

            HideAnimated();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        try
        {
            if (e.Button != MouseButtons.Left) return;
            var lx = e.X / _scale;
            var ly = e.Y / _scale;

            // 浮窗打开时点击主窗其它区域：只关闭浮窗，不触发拖动 / 底层按钮
            if (_flyoutOpen) return;

            if (ly >= HeaderH) return;
            if (_updateRect.Contains(lx, ly))
            {
                _updatePressed = true;
                Invalidate();
                return;
            }

            // 顶栏交互按钮不触发窗口拖动
            if (_closeRect.Contains(lx, ly) || _alertsRect.Contains(lx, ly) ||
                _errorRect.Contains(lx, ly)) return;
            // 无边框窗口：标题栏区域交给系统拖动
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!_updatePressed || Capture) return;
        _updatePressed = false;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        try
        {
            UpdateHover(e.Location);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        ClearHoverSafe();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        try
        {
            HandleClick(e.Location);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        try
        {
            if (!IsFlyoutActive) return;
            var lx = e.X / _scale;
            var ly = e.Y / _scale;
            if (_listRect.Contains(lx, ly)) ScrollKeyList(e.Delta);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        try
        {
            UpdateRoundRegion();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ctx.UpdateChanged -= OnUpdateChanged;
            _feedback.Dispose();
            _anim?.Dispose();
            _corners?.Dispose();
            _spinTimer.Stop();
            _spinTimer.Dispose();
            _doneTimer.Stop();
            _doneTimer.Dispose();
            _flyoutAnimTimer.Stop();
            _flyoutAnimTimer.Dispose();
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

    // ================= 密钥浮窗 =================

    private bool IsFlyoutActive => (_flyoutOpen || _flyoutProgress > 0f);

    internal void OpenFlyout(bool alertsOnly = false)
    {
        if (IsDisposed || (!alertsOnly && _entries.Count < 2)) return;
        if (alertsOnly != _alertsOnly) _flyout.ClearFrame();
        _alertsOnly = alertsOnly;
        BuildListItems();
        LayoutAll();
        _keyScroll = 0;
        _flyoutOpen = true;
        _flyoutHoverRow = -1;
        _hoverSide = false;
        EnsureSelectedRowVisible();
        StartFlyoutAnim();
    }

    private void CloseFlyout()
    {
        if (!_flyoutOpen) return;
        _flyoutOpen = false;
        _flyoutHoverRow = -1;
        StartFlyoutAnim();
    }

    private void StartFlyoutAnim()
    {
        if (!SystemInformation.IsMenuAnimationEnabled)
        {
            FinishFlyout();
            return;
        }

        _flyoutStart = _flyoutProgress;
        _flyoutAnimTimer.Start();
        PositionFlyout();
        _flyoutClock.Restart();
        _flyout.Invalidate();
    }

    private void FinishFlyout()
    {
        _flyoutAnimTimer.Stop();
        _flyoutProgress = _flyoutOpen ? 1f : 0f;
        _flyout.ClearFrame();
        PositionFlyout();
        _flyout.Invalidate();
        if (!_flyoutOpen) Invalidate();
    }

    private void OnFlyoutAnimTick()
    {
        var target = _flyoutOpen ? 1f : 0f;
        var duration = Math.Max(60, Math.Abs(target - _flyoutStart) * (_flyoutOpen ? FlyoutOpenMs : FlyoutCloseMs));
        var elapsed = (float)_flyoutClock.Elapsed.TotalMilliseconds / duration;
        if (elapsed >= 1)
        {
            FinishFlyout();
            return;
        }

        var remaining = 1 - elapsed;
        _flyoutProgress = target + (_flyoutStart - target) * remaining * remaining;
        _flyout.Invalidate();
    }

    private void PositionFlyout()
    {
        if (_flyout.IsDisposed) return;
        if (!_flyoutAnimTimer.Enabled && _flyoutProgress <= 0f)
        {
            _flyout.Visible = false;
            return;
        }

        var x = (int)Math.Round(_flyoutRect.X * _scale);
        var y = (int)Math.Round(_flyoutRect.Y * _scale);
        var w = (int)Math.Round(_flyoutRect.Width * _scale);
        var h = (int)Math.Round(_flyoutRect.Height * _scale);
        var resized = _flyout.Width != w || _flyout.Height != h;
        _flyout.SetBounds(x, y, w, h);
        if (resized)
        {
            _flyout.ClearFrame();
            using var path = DrawUtil.LeftRoundRect(new RectangleF(0, 0, w, h), 10f * _scale);
            var old = _flyout.Region;
            _flyout.Region = new Region(path);
            old?.Dispose();
        }

        var wasVisible = _flyout.Visible;
        _flyout.Visible = true;
        if (!wasVisible) _flyout.BringToFront();
    }

    /// <summary>浮窗内的命中行（局部物理坐标 → 逻辑行号）</summary>
    private int FlyoutRowAt(Point localPhysical)
    {
        var lx = localPhysical.X / _scale;
        var ly = localPhysical.Y / _scale;
        if (!_localList.Contains(lx, ly)) return -1;
        var contentY = ly - _localList.Top + _keyScroll;
        var idx = _rowTops.BinarySearch((int)Math.Floor(contentY));
        if (idx < 0) idx = ~idx - 1;
        if (idx < 0 || contentY - _rowTops[idx] >= KeyRowH) return -1;
        return idx;
    }

    private void ScrollFlyout(int delta) => ScrollKeyList(delta);

    private void SelectKey(string id)
    {
        if (id == _selectedKeyId)
        {
            CloseFlyout();
            return;
        }

        _selectedKeyId = id;
        CloseFlyout();
        _ctx.SetIconKey(id);
        // 正常情况下 TrayContext.Apply 会回调 Bind；这里兜底保证界面刷新
        if (_state != null)
        {
            RebuildEntries();
            Render();
        }
    }

    private void ScrollKeyList(int delta)
    {
        if (delta == 0 || _flyoutAnimTimer.Enabled) return;
        var max = MaxKeyScroll();
        if (max <= 0) return;
        _flyoutHoverRow = -1;
        _copyHover = false;
        var step = delta > 0 ? -KeyRowH : KeyRowH;
        _keyScroll = MathCompat.Clamp(_keyScroll + step, 0, max);
        _flyout?.Invalidate();
    }

    private int MaxKeyScroll()
    {
        return Math.Max(0, ListHeight - (int)Math.Round(_listRect.Height));
    }

    private void ClampKeyScroll()
    {
        _keyScroll = MathCompat.Clamp(_keyScroll, 0, MaxKeyScroll());
    }

    private void EnsureSelectedRowVisible()
    {
        if (_state == null) return;
        var idx = _listItems.FindIndex(item => item.Key?.Id == _selectedKeyId);
        if (idx < 0)
        {
            ClampKeyScroll();
            return;
        }

        var top = _rowTops[idx] - (ShowGroupLabel(idx) ? GroupLabelHeight : 0);
        var bottom = _rowTops[idx] + KeyRowH;
        var h = (int)Math.Round(_listRect.Height);
        if (top < _keyScroll) _keyScroll = top;
        else if (bottom > _keyScroll + h) _keyScroll = bottom - h;
        ClampKeyScroll();
    }

    // ================= 交互命中 =================

    private void HandleClick(Point p)
    {
        var lx = p.X / _scale;
        var ly = p.Y / _scale;

        // 浮窗展开时：点击主窗其它区域只收起浮窗（不穿透）
        if (_flyoutOpen)
        {
            CloseFlyout();
            return;
        }

        if (_alertsRect.Contains(lx, ly))
        {
            OpenFlyout(true);
            return;
        }

        if (_entries.Count >= 2 && _sideRect.Contains(lx, ly))
        {
            OpenFlyout();
            return;
        }

        if (_updateRect.Contains(lx, ly))
        {
            _ctx.OnUpdateClicked();
            return;
        }

        if (_errorRect.Contains(lx, ly))
        {
            ShowFailureDetails();
            return;
        }

        if (_closeRect.Contains(lx, ly))
        {
            HideAnimated();
            return;
        }

        if (_refreshRect.Contains(lx, ly))
        {
            _ = DoRefreshAsync();
            return;
        }

        if (_settingsRect.Contains(lx, ly))
        {
            // 打开设置页时不关闭大面板：设置页取消 / 保存 / 关闭后仍回到面板
            _ctx.ShowSettings();
            return;
        }

        if (_tabCurveRect.Contains(lx, ly))
        {
            SetTabInternal("curve");
            return;
        }

        if (_tabStatsRect.Contains(lx, ly))
        {
            SetTabInternal("stats");
            return;
        }

        if (_tab == "curve")
        {
            if (_dayOffset < MaxOff && _prevRect.Contains(lx, ly))
            {
                _dayOffset++;
                Render();
                return;
            }

            if (_dayOffset > 0 && _nextRect.Contains(lx, ly))
            {
                _dayOffset--;
                Render();
                return;
            }

            if (_dayOffset > 0 && _dayRect.Contains(lx, ly))
            {
                // 点日期快速回到今天
                _dayOffset = 0;
                Render();
                return;
            }
        }
        else
        {
            for (var i = 0; i < 3; i++)
            {
                if (!_rangeRects[i].Contains(lx, ly)) continue;
                _range = RangeVals[i];
                Render();
                return;
            }
        }
    }

    private void SetTabInternal(string tab)
    {
        if (_tab == tab) return;
        _tab = tab;
        Render();
    }

    private void UpdateHover(Point p)
    {
        var lx = p.X / _scale;
        var ly = p.Y / _scale;

        if (_flyoutOpen)
        {
            // 浮窗展开时右缘进度条隐藏，清空主窗悬停态
            if (!_hoverClose && !_hoverRefresh && !_hoverSettings && !_hoverDay && !_hoverSide && !_hoverAlert &&
                !_hoverUpdate &&
                !_hoverError
                && _hoverTab < 0 && _hoverNav < 0 && _hoverRange < 0) return;
            _hoverClose = _hoverRefresh =
                _hoverSettings = _hoverDay = _hoverSide = _hoverAlert = _hoverUpdate = _hoverError = false;
            _hoverTab = _hoverNav = _hoverRange = -1;
            Cursor = Cursors.Default;
            Invalidate();
            return;
        }

        var hClose = _closeRect.Contains(lx, ly);
        var hUpdate = _updateRect.Contains(lx, ly);
        var hAlert = _alertsRect.Contains(lx, ly);
        var hError = _errorRect.Contains(lx, ly);
        var hRefresh = _refreshState == RefreshState.Idle && _refreshRect.Contains(lx, ly);
        var hSettings = _settingsRect.Contains(lx, ly);
        var hSide = _entries.Count >= 2 && _sideRect.Contains(lx, ly);
        var hTab = _tabCurveRect.Contains(lx, ly) ? 0 : _tabStatsRect.Contains(lx, ly) ? 1 : -1;
        var hNav = -1;
        if (_tab == "curve")
        {
            if (_dayOffset < MaxOff && _prevRect.Contains(lx, ly)) hNav = 0;
            else if (_dayOffset > 0 && _nextRect.Contains(lx, ly)) hNav = 1;
        }

        var hRange = -1;
        if (_tab == "stats")
        {
            for (var i = 0; i < 3; i++)
            {
                if (!_rangeRects[i].Contains(lx, ly)) continue;
                hRange = i;
                break;
            }
        }

        var hDay = _tab == "curve" && _dayOffset > 0 && _dayRect.Contains(lx, ly);

        if (hAlert == _hoverAlert && hClose == _hoverClose && hRefresh == _hoverRefresh && hSettings == _hoverSettings
            && hUpdate == _hoverUpdate && hError == _hoverError
            && hSide == _hoverSide
            && hTab == _hoverTab && hNav == _hoverNav && hRange == _hoverRange && hDay == _hoverDay)
            return;

        _hoverClose = hClose;
        _hoverRefresh = hRefresh;
        _hoverSettings = hSettings;
        _hoverAlert = hAlert;
        _hoverUpdate = hUpdate;
        _hoverError = hError;
        _hoverSide = hSide;
        _hoverDay = hDay;
        _hoverTab = hTab;
        _hoverNav = hNav;
        _hoverRange = hRange;

        var clickable = hAlert || hClose || hRefresh || hSettings || hUpdate || hError || hSide || hTab >= 0 ||
                        hNav >= 0 || hRange >= 0 || hDay;
        Cursor = clickable ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    private void ClearHover()
    {
        if (!_hoverClose && !_hoverRefresh && !_hoverSettings && !_hoverDay && !_hoverSide && !_hoverAlert &&
            !_hoverUpdate &&
            !_hoverError
            && _hoverTab < 0 && _hoverNav < 0 && _hoverRange < 0)
            return;
        _hoverClose = _hoverRefresh =
            _hoverSettings = _hoverDay = _hoverSide = _hoverAlert = _hoverUpdate = _hoverError = false;
        _hoverTab = _hoverNav = _hoverRange = -1;
        Cursor = Cursors.Default;
        Invalidate();
    }

    /// <summary>更新状态变化（找到新版本 / 下载进度 / 下载完成）：刷新顶栏更新按钮并重算按钮位置</summary>
    private void OnUpdateChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(new Action(OnUpdateChanged));
            }
            catch
            {
            }

            return;
        }

        LayoutAll();
        Invalidate();
        RecomputeHover();
    }

    private void ClearHoverSafe()
    {
        try
        {
            ClearHover();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    private void RecomputeHover()
    {
        try
        {
            if (!Visible || IsDisposed) return;
            var p = PointToClient(Cursor.Position);
            if (!ClientRectangle.Contains(p)) return;
            UpdateHover(p);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    private void InvalidateRefreshArea()
    {
        if (_refreshRect.Width <= 0 || _refreshRect.Height <= 0)
        {
            Invalidate();
            return;
        }

        var r = Rectangle.Round(new RectangleF(
            _refreshRect.X * _scale, _refreshRect.Y * _scale,
            _refreshRect.Width * _scale, _refreshRect.Height * _scale));
        r.Inflate(2, 2);
        Invalidate(r);
    }

    // ================= 主题 / 渲染 =================

    private void ApplyPalette()
    {
        BackColor = _pal.Panel;
        ForeColor = _pal.Text;
        _chartHost.BackColor = _pal.Bg;
        _chartHost.Invalidate(true);
        _flyout.BackColor = _pal.Bg;
        _flyout.Invalidate();
    }

    private void Render()
    {
        if (_state == null) return;
        var rec = CurrentRecord();
        _flyout.ClearFrame();

        BuildListItems();
        var isCurve = _tab == "curve";
        _curveChart.Visible = isCurve;
        _barChart.Visible = !isCurve;
        if (isCurve) RenderCurve(rec);
        else RenderStats(rec);

        LayoutAll();
        if (_flyoutOpen) EnsureSelectedRowVisible();
        RecomputeHover();
        PositionFlyout();
        Invalidate(true);
        _flyout.Invalidate();
    }

    private void RenderCurve(LatestRecord? rec)
    {
        if (string.IsNullOrEmpty(_selectedKeyId))
        {
            _curveChart.ShowEmpty("尚未配置密钥", _pal, _pal.Bg);
            _chartInfo = "";
            return;
        }

        // 采样失败不清空已有曲线：history 未受影响，照常展示；失败详情由顶栏感叹号提示
        var series = SeriesFor(_dayOffset);
        if (series.Count == 0)
        {
            _curveChart.ShowEmpty(_dayOffset == 0 ? "当日暂无采样" : ShortDay(_dayOffset) + " 暂无采样", _pal, _pal.Bg);
            _chartInfo = "";
            return;
        }

        var maxV = series.Max(p => p.Today);
        var step = Algorithms.NiceStep(maxV);
        var ymax = Math.Ceiling(maxV / step) * step;
        if (ymax <= 0) ymax = step;
        var expected = _dayOffset == 0 ? Algorithms.VisibleExpectedDaily(rec, ymax, DateTime.Now) : null;
        var pct = rec != null && rec.HasData ? rec.Pct ?? 50 : 50;
        var color = TierColor((int)Math.Round(pct));
        _curveChart.SetCurve(series, color, expected, _pal, _pal.Bg);

        var total = series[^1].Today;
        if (_dayOffset == 0)
        {
            var info = "今日累计消耗 " + FmtYuan(total);
            var exp = Algorithms.ExpectedDaily(rec, DateTime.Now);
            if (exp is { } e)
                info += " · 今日上限 ¥" + Algorithms.FmtMoney(e.Daily) + "（剩 " + e.WorkdaysLeft + " 工作日）";
            _chartInfo = info;
        }
        else
        {
            _chartInfo = ShortDay(_dayOffset) + " 累计消耗 " + FmtYuan(total);
        }
    }

    private void RenderStats(LatestRecord? rec)
    {
        if (string.IsNullOrEmpty(_selectedKeyId))
        {
            _barChart.ShowEmpty("尚未配置密钥", _pal, _pal.Bg);
            _chartInfo = "";
            return;
        }

        // 采样失败不清空已有统计：按 history 照常画（今日柱用保留的 today 旧值）
        if (rec == null)
        {
            _barChart.ShowEmpty("暂无历史数据", _pal, _pal.Bg);
            _chartInfo = "";
            return;
        }

        var items = BuildBars(_range, out var hasRecord);
        if (!hasRecord)
        {
            _barChart.ShowEmpty("暂无历史数据", _pal, _pal.Bg);
            _chartInfo = "";
            return;
        }

        _barChart.SetBars(items, _pal, _pal.Bg);
        var sum = items.Sum(i => i.Total);
        var avg = items.Count > 0 ? sum / items.Count : 0;
        _chartInfo = "近 " + _range + " 天合计 " + FmtYuan(sum) + " · 日均 " + FmtYuan(avg);
    }

    // ================= 布局 =================

    // net48 的 TextRenderer 忽略 NoPadding（会多算 ~7~13px），统一用 TextCompat 的零边距测量
    private static float Measure(string text, Font font) => TextCompat.MeasureWidthNoPadding(text, font);

    private static float Ascent(Font f) =>
        f.FontFamily.GetCellAscent(f.Style) / (float)f.FontFamily.GetEmHeight(f.Style) * f.Size;

    private static StringFormat SfCenter(StringAlignment align = StringAlignment.Center) =>
        new(StringFormat.GenericTypographic)
        {
            Alignment = align,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };

    private void LayoutAll()
    {
        var bodyTop = HeaderH + BodyTopGap; // 70
        var bodyBottom = WinH - FooterH - BodyBottomGap; // 640
        var bodyX = PadX;
        var bodyW = WinW - PadX * 2; // 852

        // 主体全宽：余额卡 + 图表卡（密钥列表改为右缘总剩余进度条 + 浮窗）
        _summaryRect = new RectangleF(bodyX, bodyTop, bodyW, SummaryH);
        var chartTop = bodyTop + SummaryH + CardGap; // 264
        _chartCardRect = new RectangleF(bodyX, chartTop, bodyW, bodyBottom - chartTop);

        // 顶栏按钮：关闭 ✕ + 左侧更新按钮（发现新版本时才显示）+ 采样失败感叹号（当前密钥失败时显示，在更新按钮左侧）
        // 多密钥时大面板右缘中部出现「总剩余」半边进度条
        _closeRect = new RectangleF(WinW - PadX - 32, (HeaderH - 32) / 2f, 32, 32);
        var headerLeft = _closeRect.X;
        _updateRect = new RectangleF(headerLeft - 38f, _closeRect.Y, 32f, 32f);
        headerLeft = _updateRect.X;
        var curRec = CurrentRecord();
        _errorRect = curRec != null && !curRec.Ok
            ? new RectangleF(headerLeft - 6f - 32f, _closeRect.Y, 32f, 32f)
            : RectangleF.Empty;
        var alertWidth = _alertCount > 0 ? 124f : 32f;
        _alertsRect = new RectangleF((_errorRect.IsEmpty ? headerLeft : _errorRect.X) - alertWidth - 6,
            _closeRect.Y, alertWidth, 32);
        _sideRect = _entries.Count >= 2
            ? new RectangleF(WinW - 1f - SideW, (WinH - SideH) / 2f, SideW, SideH)
            : RectangleF.Empty;

        // 余额卡片：圆环 + 右上刷新（padding 均在 1px 边框内）
        _ringRect = new RectangleF(_summaryRect.X + 1f + 20f,
            _summaryRect.Y + 1f + (_summaryRect.Height - 2f - 128f) / 2f, 128, 128);
        _refreshRect = new RectangleF(_summaryRect.Right - 1f - 12f - 30f, _summaryRect.Y + 1f + 12f, 30, 30);

        // 图表卡片顶部行
        var innerX = _chartCardRect.X + 1f + 16f;
        var innerW = _chartCardRect.Width - 2f - 32f;
        var innerTop = _chartCardRect.Y + 1f + 8f;
        var topRowY = innerTop;

        using (var fTab = DrawUtil.Font(15f, FontStyle.Bold))
        {
            var wCurve = Measure("当日曲线", fTab) + 16f;
            var wStats = Measure("每日统计", fTab) + 16f;
            _tabCurveRect = new RectangleF(innerX, topRowY, wCurve, 34f);
            _tabStatsRect = new RectangleF(innerX + wCurve + 2f, topRowY, wStats, 34f);
        }

        _prevRect = _nextRect = _dayRect = RectangleF.Empty;
        for (var i = 0; i < 3; i++) _rangeRects[i] = RectangleF.Empty;

        if (_tab == "curve")
        {
            const float navW = 22f;
            using var fDayNum = DrawUtil.NumFont(14.5f, FontStyle.Bold);
            using var fDayCn = DrawUtil.Font(14.5f, FontStyle.Bold);
            var wDate = Measure(ShortDay(_dayOffset), fDayNum);
            var wCn = Measure(DayLabel(_dayOffset), fDayCn);
            var dayW = Math.Max(80f, wDate + 4f + wCn + 10f);
            var right = innerX + innerW;
            _nextRect = new RectangleF(right - navW, topRowY + 2f, navW, 30f);
            _dayRect = new RectangleF(_nextRect.X - 2f - dayW, topRowY + 2f, dayW, 30f);
            _prevRect = new RectangleF(_dayRect.X - 2f - navW, topRowY + 2f, navW, 30f);
        }
        else
        {
            using var fRange = DrawUtil.Font(13.5f, FontStyle.Bold);
            var right = innerX + innerW;
            for (var i = 2; i >= 0; i--)
            {
                var w = Measure(RangeLabels[i], fRange) + 12f;
                _rangeRects[i] = new RectangleF(right - w, topRowY + 2f, w, 30f);
                right -= w + 2f;
            }
        }

        // 图表区域：铺满卡片宽度与剩余高度（底部信息行固定 24）
        const float infoBoxH = 24f;
        const float infoPadTop = 5f;
        var areaTop = innerTop + 34f + 4f;
        var areaBottom = _chartCardRect.Bottom - 1f - 12f - infoBoxH;
        var chartW = innerW;
        var chartH = Math.Max(60f, areaBottom - areaTop);
        _chartHostRect = new RectangleF(innerX, areaTop, chartW, chartH);
        _chartHost.SetBounds(
            (int)Math.Round(_chartHostRect.X * _scale), (int)Math.Round(_chartHostRect.Y * _scale),
            (int)Math.Round(_chartHostRect.Width * _scale), (int)Math.Round(_chartHostRect.Height * _scale));
        _infoRect = new RectangleF(innerX + 2f, _chartCardRect.Bottom - 1f - 12f - infoBoxH + infoPadTop, innerW - 4f,
            19f);

        // 底栏设置按钮
        _settingsRect = new RectangleF(PadX, WinH - FooterH + (FooterH - 30) / 2f, 30, 30);

        _flyoutRect = new RectangleF(WinW - 1f - FlyoutW, 1, FlyoutW, WinH - 2);
        var legendHeight = _alertsOnly ? 0 : 32;
        _localList = new RectangleF(12, ListTop, FlyoutW - 24,
            _flyoutRect.Height - ListTop - 12 - ManageRect.Height - legendHeight);
        _listRect = _localList;
        _listRect.Offset(_flyoutRect.Location);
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

            DrawDashboardBody(g);
            DrawSideProgress(g);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Dashboard", ex);
        }
    }

    private void DrawDashboardBody(Graphics graphics)
    {
        DrawHeader(graphics);
        DrawSummaryCard(graphics);
        DrawChartCard(graphics);
        DrawFooter(graphics);
    }

    private void DrawHeader(Graphics g)
    {
        UiIcons.DrawBrand(g, PadX, (HeaderH - 20) / 2f, 20);

        // 标题：小圆环 20px + gap 10；右侧版本号小标签
        using var fTitle = DrawUtil.Font(18f, FontStyle.Bold);
        using var bText = new SolidBrush(_pal.Text);
        using var sf = DrawUtil.Typo();
        sf.LineAlignment = StringAlignment.Center;
        const float titleX = PadX + 30f;
        g.DrawString("Genius Battery", fTitle, bText, new RectangleF(titleX, 0, 240f, HeaderH), sf);
        DrawVersionTag(g, titleX + Measure("Genius Battery", fTitle) + 7f, HeaderH / 2f);

        if (_alertCount == 0)
        {
            if (_hoverAlert) DrawUtil.FillRound(g, _alertsRect, 7, _pal.PanelActive);
            UiIcons.DrawBell(g, _alertsRect.X + 16, _alertsRect.Y + 16, _hoverAlert ? _pal.Text : _pal.Muted);
        }
        else
        {
            var ink = _pal.Orange;
            DrawUtil.FillRound(g, _alertsRect, 7f, _hoverAlert ? _pal.PanelActive : _pal.Panel2);
            UiIcons.DrawBell(g, _alertsRect.X + 16, _alertsRect.Y + 16, ink);
            using var label = DrawUtil.Font(12.5f);
            using var foreground = new SolidBrush(ink);
            using var align = SfCenter();
            g.DrawString(_alertCount + " 项余额不足", label, foreground,
                new RectangleF(_alertsRect.X + 24, _alertsRect.Y, 96, 32), align);
        }

        DrawUpdateButton(g);
        DrawErrorButton(g);
        DrawCloseButton(g);

        using var sep = new Pen(_pal.Line, 1f);
        g.DrawLine(sep, 0, HeaderH - 0.5f, WinW, HeaderH - 0.5f);
    }

    /// <summary>顶栏采样失败感叹号（当前密钥 ok=false 时显示，位于更新按钮左侧）：红圆底 + 白色 !；悬停显示失败原因气泡</summary>
    private void DrawErrorButton(Graphics g)
    {
        var rec = CurrentRecord();
        if (rec == null || rec.Ok || _errorRect.Width <= 0) return;
        var r = _errorRect;
        var cx = r.X + r.Width / 2f;
        var cy = r.Y + r.Height / 2f;
        if (_hoverError) DrawUtil.FillRound(g, r, 7f, Color.FromArgb(64, _pal.Red));
        using (var bg = new SolidBrush(_pal.Red))
            g.FillEllipse(bg, cx - 9f, cy - 9f, 18f, 18f);
        UiIcons.DrawAlert(g, cx, cy, 13f, Color.White);
        if (_hoverError) DrawErrorTooltip(g, rec);
    }

    /// <summary>失败原因悬停气泡：放在感叹号左侧，按 320px 宽换行（最多 3 行，完整内容点击查看）</summary>
    private void DrawErrorTooltip(Graphics g, LatestRecord rec)
    {
        using var f = DrawUtil.Font(12f);
        var lines = DrawUtil.WrapLines("采样失败：" + (string.IsNullOrEmpty(rec.Err) ? "未知错误" : rec.Err), f, 320f, 3);
        if (lines.Count == 0) return;
        var tw = 0f;
        foreach (var line in lines) tw = Math.Max(tw, Measure(line, f));
        var w = tw + 16f;
        const float lineH = 17f;
        var h = lines.Count * lineH + 10f;
        var rect = new RectangleF(_errorRect.X - 8f - w, _errorRect.Y + (_errorRect.Height - h) / 2f, w, h);
        if (rect.X < 4f) rect.X = 4f;
        DrawUtil.FillRound(g, rect, 5f, _pal.TipBg);
        DrawUtil.DrawRound(g, new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f), 5f,
            _pal.TipBorder, 1f);
        using var brush = new SolidBrush(_pal.Text);
        using var sf = DrawUtil.Typo();
        for (var i = 0; i < lines.Count; i++)
            g.DrawString(lines[i], f, brush, new RectangleF(rect.X + 8f, rect.Y + 5f + i * lineH, w - 16f, lineH), sf);
    }

    /// <summary>供预览截图使用：强制显示感叹号悬停气泡</summary>
    internal void SetErrorHoverForPreview(bool hover)
    {
        _hoverError = hover;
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

    /// <summary>标题右侧的版本号小标签（圆角胶囊：Panel2 底 + Line 细边 + Muted 字；开发构建显示 dev）</summary>
    private void DrawVersionTag(Graphics g, float x, float centerY)
    {
        var text = UpdateChecker.DisplayVersion;
        using var f = DrawUtil.NumFont(10.5f, FontStyle.Bold);
        var w = Measure(text, f) + 12f;
        const float h = 19f;
        var r = new RectangleF(x, centerY - h / 2f, w, h);
        DrawUtil.FillRound(g, r, 5f, _pal.Panel2);
        DrawUtil.DrawRound(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), 5f, _pal.Line, 1f);
        using var b = new SolidBrush(_pal.Muted);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, b, r, sf);
    }

    private void DrawCloseButton(Graphics g)
    {
        var r = _closeRect;
        if (_hoverClose) DrawUtil.FillRound(g, r, 7f, Color.FromArgb(64, _pal.Red));
        UiIcons.DrawClose(g, r.X + r.Width / 2f, r.Y + r.Height / 2f, 18f, _hoverClose ? Color.White : _pal.Muted);
    }

    private void DrawUpdateButton(Graphics g)
    {
        var info = _ctx.UpdateAvailable;
        var r = _updateRect;
        if (_updatePressed) r.Inflate(-2, -2);
        var cx = r.X + r.Width / 2f;
        var cy = r.Y + r.Height / 2f;
        var downloading = _ctx.UpdateDownloading;
        var downloaded = _ctx.UpdateDownloaded;
        var hover = _hoverUpdate;
        if (info == null)
        {
            if (hover || _updatePressed)
                DrawUtil.FillRound(g, r, 7f, _updatePressed ? Color.FromArgb(38, _pal.Green) : _pal.PanelActive);
            var checking = _ctx.UpdateChecking;
            UiIcons.DrawCloudUp(g, cx, cy, checking ? _pal.Green : _pal.Muted);
            if (checking) DrawUtil.FillRound(g, new RectangleF(r.X + 5, r.Bottom - 3, r.Width - 10, 2), 1, _pal.Green);
            if (hover && !_updatePressed) DrawUpdateHint(g, checking ? "正在检查更新…" : "检查更新");
            return;
        }

        if (hover && !downloading)
            DrawUtil.FillRound(g, r, 7f, downloaded ? Color.FromArgb(48, _pal.Green) : Color.FromArgb(48, _pal.Blue));

        if (downloading)
        {
            var p = (float)MathCompat.Clamp(_ctx.UpdateProgress, 0.0, 1.0);
            using var track = new Pen(_pal.LineStrong, 2.2f);
            g.DrawEllipse(track, cx - 8.5f, cy - 8.5f, 17f, 17f);
            if (p > 0.02f)
            {
                using var arc = new Pen(_pal.Blue, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(arc, cx - 8.5f, cy - 8.5f, 17f, 17f, -90f, p * 360f);
            }
        }
        else if (downloaded)
        {
            using (var bg = new SolidBrush(_pal.Green))
                g.FillEllipse(bg, cx - 9f, cy - 9f, 18f, 18f);
            UiIcons.DrawCheck(g, cx, cy, 13f, _pal.Panel);
        }
        else
        {
            UiIcons.DrawDownload(g, cx, cy, 18f, hover ? Color.White : _pal.Blue);
            using var dot = new SolidBrush(_pal.Orange);
            g.FillEllipse(dot, r.Right - 9f, r.Top + 5f, 7f, 7f);
        }

        if (hover) DrawUpdateTooltip(g, info, downloading, downloaded);
    }

    private void DrawUpdateTooltip(Graphics g, UpdateInfo info, bool downloading, bool downloaded)
    {
        var text = downloaded ? "已下载 " + info.Tag + " · 点击安装"
            : downloading ? "正在下载更新 " + (int)Math.Round(MathCompat.Clamp(_ctx.UpdateProgress, 0.0, 1.0) * 100) + "%"
            : "发现新版本 " + info.Tag + " · 点击下载";
        DrawUpdateHint(g, text);
    }

    private void DrawUpdateHint(Graphics g, string text)
    {
        using var f = DrawUtil.Font(12f);
        var tw = Measure(text, f);
        var w = tw + 16f;
        const float h = 26f;
        var rect = new RectangleF(_updateRect.X - 8f - w, _updateRect.Y + (_updateRect.Height - h) / 2f, w, h);
        DrawUtil.FillRound(g, rect, 5f, _pal.TipBg);
        DrawUtil.DrawRound(g, new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f), 5f,
            _pal.TipBorder, 1f);
        using var brush = new SolidBrush(_pal.Text);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, brush, rect, sf);
    }

    /// <summary>
    /// 右缘「总剩余」半边进度条（多密钥时显示）：贴右边缘、垂直居中；整块是竖向进度条，
    /// 从下往上填充 = 全部密钥总剩余 / 总额（档位色渐变 + 顶部 1.5px 亮线），不带文字和数字，
    /// 左侧垂直居中放线性 chevron；悬停加宽并浮出金额提示；浮窗展开时隐藏。
    /// </summary>
    private void DrawSideProgress(Graphics g)
    {
        if (_entries.Count < 2 || _flyoutOpen || _sideRect.Width <= 0) return;
        var hover = _hoverSide;
        var w = hover ? SideWHover : SideW;
        var r = new RectangleF(WinW - 1f - w, _sideRect.Y, w, SideH);
        var usage = Algorithms.SumUsage(_state);
        var pct = usage.HasData ? usage.Pct : 0;

        using var path = DrawUtil.LeftRoundRect(r, 11f);
        using (var bg = new SolidBrush(_pal.Panel2))
            g.FillPath(bg, path);

        // 进度填充（从下往上，裁在把手内）
        if (pct > 0)
        {
            var tier = _pal.Tier(pct);
            var fillH = Math.Max(2f, r.Height * pct / 100f);
            var state = g.Save();
            try
            {
                g.SetClip(path, CombineMode.Intersect);
                using (var grad = new LinearGradientBrush(
                           new PointF(0, r.Bottom), new PointF(0, r.Bottom - fillH),
                           Color.FromArgb(102, tier), Color.FromArgb(36, tier)))
                {
                    g.FillRectangle(grad, r.X, r.Bottom - fillH, r.Width, fillH);
                }

                using var top = new Pen(tier, 1.5f);
                g.DrawLine(top, r.X, r.Bottom - fillH, r.Right, r.Bottom - fillH);
            }
            finally
            {
                g.Restore(state);
            }
        }

        // 1px 边框（左/上/下；右侧贴边不画）
        using (var border = new Pen(hover ? _pal.LineStrong : _pal.Line, 1f))
        using (var edge = DrawUtil.LeftRoundRect(
                   new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 0.5f, r.Height - 1f), 10.5f))
        {
            g.DrawPath(border, edge);
        }

        // 左拉符号：16 视口线性 chevron（方案 A），11px、垂直居中靠左；悬停左移 2px
        const float chevSize = 11f;
        var k = chevSize / 16f;
        var left = r.X + 3f - (hover ? 2f : 0f);
        var cy = r.Y + r.Height / 2f;
        PointF P(float x, float y) => new(left + x * k, cy + (y - 8f) * k);
        using (var pen = new Pen(hover ? _pal.Text : _pal.Muted, 2.6f * k)
               {
                   StartCap = LineCap.Round,
                   EndCap = LineCap.Round,
                   LineJoin = LineJoin.Round,
               })
        {
            g.DrawLines(pen, new[] { P(10.5f, 3.5f), P(5.5f, 8f), P(10.5f, 12.5f) });
        }

        if (hover) DrawSideTooltip(g, r, usage);
    }

    /// <summary>
    /// 进度条悬停提示：浮在把手上方（避开图表子控件遮挡），
    /// 「全部密钥 · 总剩余 ¥x / ¥y 元（z%）」，金额用档位色；无数据时显示「—」。
    /// </summary>
    private void DrawSideTooltip(Graphics g, RectangleF handle, UsageTotal usage)
    {
        const float padX = 10f;
        const float boxH = 30f;
        using var f = DrawUtil.Font(12f);
        using var fNum = DrawUtil.NumFont(12f, FontStyle.Bold);
        using var typo = DrawUtil.Typo();
        var prefix = "全部密钥 · 总剩余 ";
        var amount = usage.HasData ? FmtYuan(usage.Remain) : "—";
        var suffix = usage.HasData ? " / " + FmtTotal(usage.Total) + " 元（" + usage.Pct + "%）" : "";
        // 分段测量与绘制都用同一套 GenericTypographic 格式，避免宽度不足导致金额末尾被截断
        var wPre = g.MeasureString(prefix, f, 1000, typo).Width;
        var wAmt = g.MeasureString(amount, fNum, 1000, typo).Width;
        var wSuf = suffix.Length > 0 ? g.MeasureString(suffix, f, 1000, typo).Width : 0f;
        var w = padX * 2 + wPre + wAmt + wSuf + 6f;
        var x = Math.Max(6f, handle.X - 4f - w);
        var y = Math.Max(HeaderH + 6f, handle.Y - 14f - boxH);
        var rect = new RectangleF(x, y, w, boxH);
        DrawUtil.FillRound(g, rect, 8f, _pal.Bg);
        DrawUtil.DrawRound(g, new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, rect.Width - 1f, rect.Height - 1f), 8f,
            _pal.LineStrong, 1f);
        using var bText = new SolidBrush(_pal.Text);
        using var bAccent = new SolidBrush(usage.HasData ? _pal.Tier(usage.Pct) : _pal.Muted);
        using var sf = DrawUtil.Typo();
        sf.LineAlignment = StringAlignment.Center;
        var tx = rect.X + padX;
        var cy = rect.Y + rect.Height / 2f;

        void Seg(string text, Font font, Brush brush, float sx, float sw)
        {
            // GenericTypographic 的矩形起点即基线参考；用整高矩形 + 居中行高偏移绘制
            g.DrawString(text, font, brush, new RectangleF(sx, cy - 9f, sw + 8f, 18f), sf);
        }

        Seg(prefix, f, bText, tx, wPre);
        Seg(amount, fNum, bAccent, tx + wPre, wAmt);
        if (suffix.Length > 0) Seg(suffix, f, bText, tx + wPre + wAmt, wSuf);
    }

    private void DrawSummaryCard(Graphics g)
    {
        var card = _summaryRect;
        DrawUtil.FillRound(g, card, 10f, _pal.Bg);
        DrawUtil.DrawRound(g, new RectangleF(card.X + 0.5f, card.Y + 0.5f, card.Width - 1f, card.Height - 1f), 10f,
            _pal.Line, 1f);

        var rec = CurrentRecord();
        var hasKey = !string.IsNullOrEmpty(_selectedKeyId);
        // 采样失败但保留了上次成功读数时照常展示（ok 表示「有数据」，exhausted 只在真实 ok 记录下成立）
        var ok = hasKey && rec != null && rec.HasData;
        var exhausted = ok && rec!.Exhausted;
        var pct = ok ? (exhausted ? 0 : MathCompat.Clamp((int)Math.Round(rec!.Pct ?? 0), 0, 100)) : -1;

        DrawRing(g, pct, ok, exhausted);

        // 中间信息区（padding 在卡片 1px 边框内，右侧留 34 给刷新按钮让位）
        var mainX = _ringRect.Right + 18f;
        var mainW = card.Right - 1f - 20f - 34f - mainX;
        const float top = 38f; // 内容块垂直居中：(180 - 104) / 2
        var keyNameY = card.Y + top;
        var remainY = keyNameY + 19f;
        var lblY = remainY + 29f + 14f;
        var valY = lblY + 19f;

        using var typo = DrawUtil.Typo();
        using var bMuted = new SolidBrush(_pal.Muted);
        using var bText = new SolidBrush(_pal.Text);

        // ① 密钥名：分组 / 密钥
        using (var fKeyName = DrawUtil.Font(13f))
        using (var sfKey = DrawUtil.Typo())
        {
            sfKey.Trimming = StringTrimming.EllipsisCharacter;
            var keyLabel = hasKey ? SelectedKeyLabel() : "尚未配置密钥";
            g.DrawString(keyLabel, fKeyName, bMuted, new RectangleF(mainX, keyNameY, mainW, 18f), sfKey);
        }

        // ② 剩余大行：¥315.6 / 501 元
        using (var fBig = DrawUtil.NumFont(24f, FontStyle.Bold))
        using (var fSmall = DrawUtil.Font(13f))
        {
            if (ok)
            {
                var remain = exhausted ? 0 : rec!.Remain ?? Math.Max(0, (rec!.Total ?? 0) - (rec!.Used ?? 0));
                var big = FmtYuan(remain);
                g.DrawString(big, fBig, bText, new RectangleF(mainX, remainY, mainW, 30f), typo);
                if (rec!.Total is double total && total > 0)
                {
                    var bigW = g.MeasureString(big, fBig, 1000, typo).Width;
                    var smallY = remainY + Ascent(fBig) - Ascent(fSmall);
                    g.DrawString(" / " + FmtTotal(total) + " 元", fSmall, bMuted, mainX + bigW + 2f, smallY, typo);
                }
            }
            else
            {
                g.DrawString("—", fBig, bMuted, new RectangleF(mainX, remainY, mainW, 30f), typo);
            }
        }

        // ③ 四列指标：剩余 / 已用 / 今日消耗 / 今日上限
        var remainText = "—";
        var usedText = "—";
        var todayText = "—";
        var limitText = "—";
        var limitSub = "";
        if (ok)
        {
            var remain = exhausted ? 0 : rec!.Remain ?? Math.Max(0, (rec!.Total ?? 0) - (rec!.Used ?? 0));
            remainText = FmtYuan(remain);
            usedText = rec!.Used is double u ? FmtYuan(u) : "—";
            todayText = rec!.Today is double td ? "+" + FmtYuan(td) : "—";
            var exp = Algorithms.ExpectedDaily(rec, DateTime.Now);
            if (exp is { } ex)
            {
                limitText = "¥" + Algorithms.FmtMoney(ex.Daily);
                limitSub = "剩 " + ex.WorkdaysLeft + " 工作日";
            }
        }

        var labels = new[] { "剩余", "已用", "今日消耗", "今日上限" };
        var values = new[] { remainText, usedText, todayText, limitText };
        var colW = (mainW - 3f * 8f) / 4f;
        using var fLbl = DrawUtil.Font(12.5f);
        using var fVal = DrawUtil.NumFont(18f, FontStyle.Bold);
        using var fSub = DrawUtil.Font(11f);
        for (var i = 0; i < 4; i++)
        {
            var x = mainX + i * (colW + 8f);
            g.DrawString(labels[i], fLbl, bMuted, x, lblY, typo);
            g.DrawString(values[i], fVal, bText, x, valY, typo);
            if (i == 3 && limitSub.Length > 0)
            {
                var vw = g.MeasureString(values[i], fVal, 1000, typo).Width;
                var subY = valY + Ascent(fVal) - Ascent(fSub);
                g.DrawString(limitSub, fSub, bMuted, x + vw + 3f, subY, typo);
            }
        }

        DrawRefreshButton(g);
    }

    private void DrawRing(Graphics g, int pct, bool ok, bool exhausted)
    {
        var ring = _ringRect;
        var cx = ring.X + ring.Width / 2f;
        var cy = ring.Y + ring.Height / 2f;
        const float r = 52f;
        const float sw = 9f;

        using (var track = new Pen(_pal.LineStrong, sw))
            g.DrawEllipse(track, cx - r, cy - r, r * 2, r * 2);

        var arcColor = !ok ? _pal.LineStrong : (exhausted ? _pal.Red : TierColor(pct));
        if (ok && pct > 0)
        {
            using var arc = new Pen(arcColor, sw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, cx - r, cy - r, r * 2, r * 2, -90f, pct / 100f * 360f);
        }

        using var fPct = DrawUtil.NumFont(28f, FontStyle.Bold);
        using var fLab = DrawUtil.Font(12f);
        using var bPct = new SolidBrush(ok ? arcColor : _pal.Muted);
        using var bLab = new SolidBrush(_pal.Muted);
        using var sf = SfCenter();
        g.DrawString(ok ? pct + "%" : "—", fPct, bPct, new RectangleF(ring.X, cy - 24f, ring.Width, 32f), sf);
        g.DrawString("剩余", fLab, bLab, new RectangleF(ring.X, cy + 9f, ring.Width, 16f), sf);
    }

    private void DrawRefreshButton(Graphics g)
    {
        var r = _refreshRect;
        var hover = _hoverRefresh && _refreshState == RefreshState.Idle;
        DrawUtil.FillRound(g, r, 7f, hover ? _pal.PanelActive : _pal.Panel2);
        DrawUtil.DrawRound(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), 7f, _pal.Line, 1f);

        var cx = r.X + r.Width / 2f;
        var cy = r.Y + r.Height / 2f;
        if (_refreshState == RefreshState.Done)
        {
            UiIcons.DrawCheck(g, cx, cy, 16f, _pal.Green);
            return;
        }

        if (_refreshState == RefreshState.Busy)
        {
            UiIcons.DrawSpinner(g, cx, cy, 16f, _pal.Text, _spinAngle);
            return;
        }

        UiIcons.DrawRefresh(g, cx, cy, 16f, _pal.Text);
    }

    private void DrawChartCard(Graphics g)
    {
        var card = _chartCardRect;
        DrawUtil.FillRound(g, card, 10f, _pal.Bg);
        DrawUtil.DrawRound(g, new RectangleF(card.X + 0.5f, card.Y + 0.5f, card.Width - 1f, card.Height - 1f), 10f,
            _pal.Line, 1f);

        // 顶部行：左侧 tab，右侧日期导航 / 范围
        DrawTab(g, _tabCurveRect, "当日曲线", _tab == "curve", _hoverTab == 0);
        DrawTab(g, _tabStatsRect, "每日统计", _tab == "stats", _hoverTab == 1);

        if (_tab == "curve")
        {
            var prevEnabled = _dayOffset < MaxOff;
            var nextEnabled = _dayOffset > 0;
            DrawNavButton(g, _prevRect, "‹", prevEnabled, _hoverNav == 0);
            DrawNavButton(g, _nextRect, "›", nextEnabled, _hoverNav == 1);

            using var fNum = DrawUtil.NumFont(14.5f, FontStyle.Bold);
            using var fCn = DrawUtil.Font(14.5f, FontStyle.Bold);
            using var bText = new SolidBrush(_pal.Text);
            using var sf = SfCenter(StringAlignment.Near);
            var datePart = ShortDay(_dayOffset);
            var cnPart = DayLabel(_dayOffset);
            var wDate = Measure(datePart, fNum);
            var wCn = Measure(cnPart, fCn);
            const float gap = 4f;
            var x = _dayRect.X + (_dayRect.Width - (wDate + gap + wCn)) / 2f;
            g.DrawString(datePart, fNum, bText, new RectangleF(x, _dayRect.Y, wDate + 6f, _dayRect.Height), sf);
            g.DrawString(cnPart, fCn, bText, new RectangleF(x + wDate + gap, _dayRect.Y, wCn + 6f, _dayRect.Height),
                sf);
        }
        else
        {
            using var fBold = DrawUtil.Font(13.5f, FontStyle.Bold);
            using var fReg = DrawUtil.Font(13.5f);
            using var bText = new SolidBrush(_pal.Text);
            using var bMuted = new SolidBrush(_pal.Muted);
            using var sf = SfCenter();
            for (var i = 0; i < 3; i++)
            {
                var r = _rangeRects[i];
                var active = RangeVals[i] == _range;
                var hovered = _hoverRange == i;
                if (hovered) DrawUtil.FillRound(g, r, 6f, _pal.Panel2);
                g.DrawString(RangeLabels[i], active ? fBold : fReg, active || hovered ? bText : bMuted, r, sf);
            }
        }

        // 底部信息行
        if (_chartInfo.Length > 0)
        {
            using var fInfo = DrawUtil.Font(13f);
            using var bInfo = new SolidBrush(_pal.Muted);
            using var sfInfo = DrawUtil.Typo();
            sfInfo.Alignment = StringAlignment.Far;
            sfInfo.Trimming = StringTrimming.EllipsisCharacter;
            g.DrawString(_chartInfo, fInfo, bInfo, _infoRect, sfInfo);
        }
    }

    private void DrawTab(Graphics g, RectangleF r, string text, bool active, bool hovered)
    {
        if (hovered) DrawUtil.FillRound(g, r, 6f, _pal.Panel2);
        using var f = DrawUtil.Font(15f, active ? FontStyle.Bold : FontStyle.Regular);
        using var b = new SolidBrush(active ? _pal.Text : _pal.Muted);
        using var sf = SfCenter(StringAlignment.Near);
        g.DrawString(text, f, b, new RectangleF(r.X + 8f, r.Y, r.Width - 16f, r.Height), sf);
        if (active)
            DrawUtil.FillRound(g, new RectangleF(r.X + 8f, r.Bottom - 5f, r.Width - 16f, 2f), 1f, _pal.Text);
    }

    private void DrawNavButton(Graphics g, RectangleF r, string glyph, bool enabled, bool hovered)
    {
        if (hovered && enabled) DrawUtil.FillRound(g, r, 6f, _pal.Panel2);
        var color = !enabled ? Color.FromArgb(110, _pal.Muted) : hovered ? _pal.Text : _pal.Muted;
        using var f = DrawUtil.Font(18f);
        using var b = new SolidBrush(color);
        using var sf = SfCenter();
        g.DrawString(glyph, f, b, r, sf);
    }

    /// <summary>浮窗内容绘制：传入的 Graphics 已缩放到逻辑像素，但尚未平移——统一用浮窗局部坐标（0,0 为浮窗左上）</summary>
    private void DrawFlyoutContent(Graphics g)
    {
        var w = _flyoutRect.Width;
        var h = _flyoutRect.Height;
        // 左侧两角圆角、右侧直边贴齐面板右缘；边框用与卡片一致的 1px 细线 _pal.Line（不画右边框）
        using (var fill = DrawUtil.LeftRoundRect(new RectangleF(0, 0, w, h), 10f))
        using (var bg = new SolidBrush(_pal.Panel))
            g.FillPath(bg, fill);
        using (var border = new GraphicsPath())
        {
            const float br = 10f;
            var bd = br * 2f;
            border.AddArc(0.5f, 0.5f, bd, bd, 180f, 90f);
            border.AddLine(br + 0.5f, 0.5f, w, 0.5f);
            border.AddLine(w, h - 0.5f, br + 0.5f, h - 0.5f);
            border.AddArc(0.5f, h - 0.5f - bd, bd, bd, 90f, 90f);
            border.AddLine(0.5f, h - 0.5f - br, 0.5f, br + 0.5f);
            using var pen = new Pen(_pal.Line, 1f);
            g.DrawPath(pen, border);
        }

        using var heading = DrawUtil.Font(16f, FontStyle.Bold);
        using var headingInk = new SolidBrush(_pal.Text);
        var titleText = _alertsOnly ? "余额告警" : "全部密钥";
        g.DrawString(titleText + "  " + _listItems.Count, heading, headingInk, 14, 14);
        UiIcons.DrawClose(g, w - 26, 24, 16, _pal.Muted);
        if (!_alertsOnly)
        {
            var footer = ManageRect;
            UiIcons.DrawQuotaLegend(g, 29, footer.Top - 20, _pal);
            using var separator = new Pen(_pal.Line);
            using var actionInk = new SolidBrush(_pal.Green);
            using var actionFont = DrawUtil.Font(13f, FontStyle.Bold);
            g.DrawLine(separator, 0, footer.Y, footer.Right, footer.Y);
            UiIcons.DrawGear(g, 26, footer.Y + 25, 16, _pal.Green);
            g.DrawString("管理分组与密钥", actionFont, actionInk, 43, footer.Y + 15);
        }

        var list = _localList;
        ClampKeyScroll();

        using var bMutedRow = new SolidBrush(_pal.Muted);
        using var fName = DrawUtil.Font(14f);
        using var fNameBold = DrawUtil.Font(14f, FontStyle.Bold);
        using var fVal = DrawUtil.NumFont(15f, FontStyle.Bold);
        using var fSmall = DrawUtil.Font(12f);
        using var sfVal = SfCenter(StringAlignment.Far);
        using var sfName = DrawUtil.Typo();
        sfName.LineAlignment = StringAlignment.Center;
        sfName.Trimming = StringTrimming.EllipsisCharacter;
        var multiGroup = _state != null && _state.Groups.Count > 1;

        if (_listItems.Count == 0)
        {
            using var fEmpty = DrawUtil.Font(13f);
            using var sfEmpty = SfCenter();
            if (_alertsOnly)
            {
                var centerY = list.Y + list.Height * .42f;
                UiIcons.DrawEmptyAlerts(g, list.X + list.Width / 2, centerY, _pal);
                g.DrawString("暂无余额告警", fNameBold, headingInk,
                    new RectangleF(list.X, centerY + 39, list.Width, 26), sfEmpty);
            }
            else g.DrawString("尚未配置密钥", fEmpty, bMutedRow, list, sfEmpty);

            return;
        }

        var state = g.Save();
        try
        {
            g.SetClip(list);
            for (var index = 0; index < _listItems.Count; index++)
            {
                var row = FlyoutRowRect(index);
                var (group, key, usage) = _listItems[index];
                if (ShowGroupLabel(index))
                    g.DrawString(group.Name, fSmall, bMutedRow,
                        new RectangleF(row.X + 5, row.Y - GroupLabelHeight, row.Width - 10, 24), sfName);
                if (!row.IntersectsWith(list)) continue;
                var selected = !_alertsOnly && key != null && key.Id == _selectedKeyId;
                var limit = key == null ? group.AlertLimit : key.AlertLimit;
                var hovered = index == _flyoutHoverRow;
                DrawUtil.FillRound(g, row, 9, hovered ? _pal.Panel2 : _pal.Bg);
                if (selected) DrawUtil.FillRound(g, row, 9, Color.FromArgb(32, _pal.Green));
                DrawUtil.DrawRound(g, row, 9, selected ? _pal.Green : hovered ? _pal.LineStrong : _pal.Line, 1f);
                var title = key == null
                    ? group.Name + " · 全组"
                    : (_alertsOnly && multiGroup ? group.Name + " / " : "") + key.Name;
                sfName.FormatFlags |= StringFormatFlags.NoWrap;
                using var nameInk = new SolidBrush(selected ? _pal.Green : _pal.Text);
                var amount = usage.HasData ? $"¥{usage.Remain:0.00}" : "暂无数据";
                var total = usage.HasData ? " / ¥" + Algorithms.FmtMoney(usage.Total) : "";
                var totalWidth = g.MeasureString(total, fSmall, int.MaxValue, sfVal).Width;
                var amountWidth = g.MeasureString(amount, fVal, int.MaxValue, sfVal).Width;
                var amountRight = row.Right - 12 - totalWidth;
                var nameWidth = Math.Max(0, amountRight - amountWidth - row.X - 22);
                g.DrawString(title, selected ? fNameBold : fName, nameInk,
                    new RectangleF(row.X + 10, row.Y + 7, nameWidth, 23), sfName);
                using var ink = new SolidBrush(Algorithms.IsLow(usage, limit) ? _pal.Orange : _pal.Text);
                g.DrawString(amount, fVal, ink,
                    new RectangleF(amountRight - amountWidth - 2, row.Y + 7, amountWidth + 2, 23), sfVal);
                if (usage.HasData)
                    g.DrawString(total, fSmall, bMutedRow,
                        new RectangleF(amountRight - 2, row.Y + 8, totalWidth + 2, 23), sfVal);
                var detail = _alertsOnly ? "提醒金额 ¥" + limit + " · 点击调整" : Storage.MaskSecret(key?.Secret);
                var copy = hovered && _copyHover;
                var bounds = CopyBounds(row);
                if (copy)
                {
                    DrawUtil.FillRound(g, bounds, 6, Color.FromArgb(36, _pal.Green));
                    UiIcons.DrawCopy(g, bounds.Right - 14, bounds.Y + 13, _pal.Green);
                }

                using var detailInk = new SolidBrush(copy ? _pal.Green : _pal.Muted);
                var detailWidth = _alertsOnly ? 228 : 144;
                g.DrawString(detail, fSmall, detailInk, new RectangleF(row.X + 12, row.Y + 31, detailWidth, 27),
                    sfName);
                if (!_alertsOnly && usage.HasData)
                    g.DrawString(usage.TodayText, fSmall, bMutedRow,
                        new RectangleF(bounds.Right + 2, row.Y + 31, row.Right - bounds.Right - 59, 27), sfVal);
                if (usage.HasData)
                    g.DrawString(usage.Pct + "%", fSmall, bMutedRow,
                        new RectangleF(row.Right - 65, row.Y + 31, 53, 27), sfVal);
                UiIcons.DrawQuota(g, new RectangleF(row.X + 10, row.Bottom - 12, row.Width - 22, 5), usage, limit,
                    _pal);
            }
        }
        finally
        {
            g.Restore(state);
        }

        // 内容超出时的细滚动条
        var maxScroll = MaxKeyScroll();
        if (maxScroll > 0)
        {
            var contentH = ListHeight;
            var thumbH = Math.Max(24f, list.Height * list.Height / contentH);
            var thumbY = list.Y + (list.Height - thumbH) * ((float)_keyScroll / maxScroll);
            DrawUtil.FillRound(g, new RectangleF(list.Right - 4f, thumbY, 3f, thumbH), 1.5f, _pal.LineStrong);
        }
    }

    private RectangleF FlyoutRowRect(int index) =>
        new(_localList.X + 1, _localList.Y + _rowTops[index] - _keyScroll + 1, _localList.Width - 2, KeyRowH - 2);

    private void DrawFooter(Graphics g)
    {
        var top = WinH - FooterH;
        using (var sep = new Pen(_pal.Line, 1f))
            g.DrawLine(sep, 0, top + 0.5f, WinW, top + 0.5f);

        // 设置按钮（仅图标，30×30）
        var r = _settingsRect;
        DrawUtil.FillRound(g, r, 7f, _hoverSettings ? _pal.PanelActive : _pal.Panel2);
        DrawUtil.DrawRound(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), 7f, _pal.Line, 1f);
        UiIcons.DrawGear(g, r.X + r.Width / 2f, r.Y + r.Height / 2f, 17f, _pal.Text);

        // 更新时间
        var rec = CurrentRecord();
        var interval = _state?.Settings.IntervalMin ?? 10;
        if (interval <= 0) interval = 10;
        var atText = rec != null && rec.At > 0 ? "更新于 " + Algorithms.HmFromTs(rec.At) : "尚未采样";
        var text = atText + " · " + Algorithms.IntervalLabel(interval);
        using var f = DrawUtil.Font(12.5f);
        using var b = new SolidBrush(_pal.Muted);
        using var sf = DrawUtil.Typo(StringAlignment.Far);
        sf.LineAlignment = StringAlignment.Center;
        g.DrawString(text, f, b, new RectangleF(WinW - PadX - 420f, top, 420f, FooterH), sf);
    }
}
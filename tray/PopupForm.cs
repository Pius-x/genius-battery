using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace BloodBarTray;

/// <summary>错误 / 提示条（圆角背景 + 自动换行）</summary>
public sealed class BannerLabel : Control
{
    public Palette Pal = Palette.Dark;
    public Color Bg, Border, Fore;
    public string Message = "";

    public BannerLabel()
    {
        DoubleBuffered = true;
        TabStop = false;
        Visible = false;
    }

    public int MeasureHeight(int width)
    {
        using var font = DrawUtil.Font(11f);
        var sz = TextRenderer.MeasureText(Message, font, new Size(Math.Max(40, width - 18), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        return Math.Max(26, sz.Height + 12);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(Parent?.BackColor ?? Pal.Panel);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        DrawUtil.FillRound(g, rect, 8, Bg);
        DrawUtil.DrawRound(g, rect, 7, Border, 1f);
        using var font = DrawUtil.Font(11f);
        TextRenderer.DrawText(g, Message, font, new Rectangle(9, 6, Width - 18, Height - 12), Fore,
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
    }
}

/// <summary>
/// 点击托盘图标后弹出的面板（Argus 风格：大号白色数字 + 细 sparkline + 三列指标 + 分隔线 +
/// 密钥列表（细进度条，可点击切换）+ 底栏文字按钮）
/// </summary>
public sealed class PopupForm : Form
{
    private const int MaxOff = 29;
    private const int WinW = 380;
    private const int PadX = 18;
    private const int RowHeight = 38;
    private const int ListMax = 4;

    private readonly TrayContext _ctx;
    private Palette _pal = Palette.Dark;
    private AppState? _state;
    private readonly List<(string Id, string GroupName, string KeyName)> _entries = new();
    private readonly List<(string Id, string GroupName, string KeyName, LatestRecord? Rec)> _listItems = new();
    private readonly List<(RectangleF Rect, string KeyId)> _rows = new();
    private string? _selectedKeyId;
    private string _tab = "curve";
    private int _dayOffset;
    private int _range = 7;
    private int _hoverRow = -1;
    private enum RefreshState { Idle, Busy, Done }
    private RefreshState _refreshState = RefreshState.Idle;

    private readonly System.Windows.Forms.Timer _doneTimer = new() { Interval = 3000 };

    // 布局坐标
    private int _yHero = 40;
    private int _yMetrics = 132;
    private int _ySep1 = 184;
    private int _yTabs = 187;
    private int _yChart = 221;
    private int _ySep2 = 396;
    private int _yListTitle = 408;
    private int _listTop = 428;
    private int _ySep3 = 0;
    private int _yFoot = 0;
    private bool _listVisible;
    private int _restCount;
    private string _restText = "";

    // 顶栏
    private readonly ChipLabel _keyBtn = new();
    private ContextMenuStrip? _keyMenu;
    private bool _keyMenuOpen;
    private bool _noActivate;

    // 提示条
    private readonly BannerLabel _banner = new();

    // tab
    private readonly ChipLabel _tabCurve = new(), _tabStats = new();

    // 当日曲线
    private readonly ChipLabel _btnPrev = new(), _btnNext = new();
    private readonly Label _dayCur = new();
    private readonly ChipLabel _btnToday = new();
    private readonly ChartPanel _curveChart = new();

    // 每日统计
    private readonly ChipLabel[] _rangeBtns = new ChipLabel[3];
    private readonly ChartPanel _barChart = new();

    // 底栏
    private readonly ChipLabel _btnSettings = new();
    private readonly ChipLabel _refresh = new();
    private readonly Label _footTime = new();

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
        Text = "血条余额";

        // ---- 顶栏 ----
        _keyBtn.Align = StringAlignment.Far;
        _keyBtn.Ellipsis = true;
        _keyBtn.FontSize = 12f;
        _keyBtn.Click += (_, __) => ShowKeyMenu();

        // ---- 提示条 ----
        _banner.Visible = false;

        // ---- tab ----
        _tabCurve.Text = "当日曲线";
        _tabStats.Text = "每日统计";
        _tabCurve.Click += (_, __) => { _tab = "curve"; Render(); };
        _tabStats.Click += (_, __) => { _tab = "stats"; Render(); };

        // ---- 当日曲线导航 ----
        _btnPrev.Text = "‹";
        _btnNext.Text = "›";
        _btnPrev.Click += (_, __) => { if (_dayOffset < MaxOff) { _dayOffset++; Render(); } };
        _btnNext.Click += (_, __) => { if (_dayOffset > 0) { _dayOffset--; Render(); } };
        _dayCur.TextAlign = ContentAlignment.MiddleCenter;
        _dayCur.Font = DrawUtil.Font(12.5f, FontStyle.Bold);
        _btnToday.Text = "回到今天";
        _btnToday.Click += (_, __) => { _dayOffset = 0; Render(); };
        _curveChart.BarClicked += _ => { };

        // ---- 每日统计 ----
        var vals = new[] { 7, 14, 30 };
        for (var i = 0; i < 3; i++)
        {
            var val = vals[i];
            var b = new ChipLabel { Text = "近 " + val + " 天", FontSize = 11.5f };
            b.Click += (_, __) => { _range = val; Render(); };
            _rangeBtns[i] = b;
        }
        _barChart.BarClicked += off =>
        {
            _dayOffset = Math.Clamp(off, 0, MaxOff);
            _tab = "curve";
            Render();
        };

        // ---- 底栏 ----
        _btnSettings.Text = "⚙ 设置";
        _btnSettings.Align = StringAlignment.Near;
        _btnSettings.FontSize = 12f;
        _btnSettings.Click += (_, __) => { Hide(); _ctx.ShowSettings(); };
        _refresh.FontSize = 12f;
        _refresh.Click += async (_, __) => await DoRefreshAsync();
        _footTime.TextAlign = ContentAlignment.MiddleRight;
        _footTime.AutoSize = false;
        _footTime.AutoEllipsis = true;
        _footTime.Font = DrawUtil.Font(11.5f);

        Controls.AddRange(new Control[]
        {
            _keyBtn, _banner, _tabCurve, _tabStats,
            _btnPrev, _dayCur, _btnNext, _btnToday, _curveChart,
            _barChart, _btnSettings, _refresh, _footTime,
        });
        foreach (var b in _rangeBtns) Controls.Add(b);

        _doneTimer.Tick += (_, __) =>
        {
            _doneTimer.Stop();
            _refreshState = RefreshState.Idle;
            StyleRefresh();
        };
    }

    public void Bind(AppState state)
    {
        _state = state;
        _pal = Palette.Current();
        ApplyPalette();
        RebuildEntries();
        Render();
    }

    protected override bool ShowWithoutActivation => _noActivate;

    /// <summary>任务栏组件悬停时弹出：不抢焦点，由 TrayContext 的悬停定时器控制收起</summary>
    public void ShowHover(Point location)
    {
        _noActivate = true;
        Location = location;
        Show();
        _noActivate = false;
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
        if (string.IsNullOrEmpty(_selectedKeyId) || !ids.Contains(_selectedKeyId))
        {
            var prefer = _state.Settings.IconKeyId;
            _selectedKeyId = !string.IsNullOrEmpty(prefer) && ids.Contains(prefer)
                ? prefer
                : _entries.Count > 0 ? _entries[0].Id : null;
        }
        UpdateKeyBtnText();
    }

    private void UpdateKeyBtnText()
    {
        var text = "未配置密钥";
        var cur = _entries.FindIndex(e => e.Id == _selectedKeyId);
        if (cur >= 0) text = _entries[cur].GroupName + " / " + _entries[cur].KeyName;
        _keyBtn.Text = text + " ▾";
    }

    private void BuildListItems()
    {
        _listItems.Clear();
        if (_state == null) return;
        var all = new List<(string Id, string GroupName, string KeyName, LatestRecord? Rec)>();
        foreach (var g in _state.Groups)
            foreach (var k in g.Keys)
            {
                _state.Latest.TryGetValue(k.Id, out var rec);
                all.Add((k.Id, g.Name, k.Name, rec));
            }
        var sorted = all
            .OrderBy(x => x.Id == _selectedKeyId ? 0 : 1)
            .ThenBy(x => SortPct(x.Rec))
            .ToList();
        _listItems.AddRange(sorted);
    }

    private static int SortPct(LatestRecord? rec)
    {
        if (rec == null || !rec.Ok) return 101;
        if (rec.Exhausted) return 0;
        return Math.Clamp((int)Math.Round(rec.Pct ?? 0), 0, 100);
    }

    private void ShowKeyMenu()
    {
        if (_state == null || _entries.Count == 0) return;
        // 复用同一个菜单实例：不在 Closed 回调里 Dispose（WinForms 在菜单项点击后续处理中会再访问句柄，
        // 同步 Dispose 会抛 ObjectDisposedException 并导致切换密钥失败 / 进程崩溃）
        if (_keyMenu == null)
        {
            _keyMenu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                ShowCheckMargin = false,
                Font = DrawUtil.Font(12f),
            };
            _keyMenu.Closed += (_, __) => _keyMenuOpen = false;
        }
        var menu = _keyMenu;
        menu.Renderer = new MenuPaletteRenderer(_pal);
        menu.BackColor = _pal.Panel2;
        menu.ForeColor = _pal.Text;
        menu.Items.Clear();
        foreach (var e in _entries)
        {
            var id = e.Id;
            var item = new ToolStripMenuItem((id == _selectedKeyId ? "✓ " : "   ") + e.GroupName + " / " + e.KeyName)
            {
                ForeColor = _pal.Text,
                BackColor = _pal.Panel2,
            };
            item.Click += (_, __) =>
            {
                if (_selectedKeyId == id) return;
                SelectKey(id);
            };
            menu.Items.Add(item);
        }
        _keyMenuOpen = true;
        menu.Show(_keyBtn, new Point(_keyBtn.Width - 4, _keyBtn.Height));
    }

    private void SelectKey(string id)
    {
        if (id == _selectedKeyId) return;
        _selectedKeyId = id;
        _hoverRow = -1;
        _ctx.SetIconKey(id);
    }

    private LatestRecord? CurrentRecord()
    {
        if (_state == null || string.IsNullOrEmpty(_selectedKeyId)) return null;
        return _state.Latest.TryGetValue(_selectedKeyId, out var rec) ? rec : null;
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
        if (!_state.History.TryGetValue(_selectedKeyId, out var byDay)) return list;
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

    // ================= 事件 =================

    private async Task DoRefreshAsync()
    {
        if (_refreshState != RefreshState.Idle || _state == null) return;
        _refreshState = RefreshState.Busy;
        StyleRefresh();
        var sw = Stopwatch.StartNew();
        try { await _ctx.SampleNowAsync(); } catch { /* 保持可用 */ }
        var remain = 800 - (int)sw.ElapsedMilliseconds;
        if (remain > 0) await Task.Delay(remain);
        _refreshState = RefreshState.Done;
        StyleRefresh();
        _doneTimer.Stop();
        _doneTimer.Start();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // 密钥下拉菜单展开时面板失焦不隐藏
        if (_keyMenuOpen) return;
        if (Visible) Hide();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) Hidden?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Hide();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var idx = -1;
        for (var i = 0; i < _rows.Count; i++)
        {
            if (_rows[i].Rect.Contains(e.Location)) { idx = i; break; }
        }
        if (idx != _hoverRow)
        {
            _hoverRow = idx;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverRow != -1)
        {
            _hoverRow = -1;
            Invalidate();
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        foreach (var row in _rows)
        {
            if (!row.Rect.Contains(e.Location)) continue;
            SelectKey(row.KeyId);
            return;
        }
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
            _keyMenu?.Dispose();
            _keyMenu = null;
        }
        base.Dispose(disposing);
    }

    private void UpdateRoundRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using var path = DrawUtil.RoundRect(new RectangleF(0, 0, Width, Height), 12f);
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    // ================= 主题 / 样式 =================

    private void ApplyPalette()
    {
        BackColor = _pal.Panel;
        ForeColor = _pal.Text;

        _keyBtn.Pal = _pal;
        _keyBtn.Back = Color.Transparent;
        _keyBtn.HoverBack = _pal.Panel2;
        _keyBtn.Border = Color.Transparent;
        _keyBtn.Fore = _pal.Muted;
        _keyBtn.BackColor = Color.Transparent;
        _keyBtn.Invalidate();

        _banner.Pal = _pal;
        _dayCur.BackColor = _pal.Panel;
        _dayCur.ForeColor = _pal.Text;
        _footTime.BackColor = _pal.Panel;
        _footTime.ForeColor = _pal.Muted;

        _btnSettings.Pal = _pal;
        _btnSettings.Back = Color.Transparent;
        _btnSettings.HoverBack = _pal.Panel2;
        _btnSettings.Fore = _pal.Muted;
        _btnSettings.BackColor = Color.Transparent;
        _btnSettings.Invalidate();

        _tabCurve.BackColor = Color.Transparent;
        _tabStats.BackColor = Color.Transparent;
        _btnPrev.BackColor = Color.Transparent;
        _btnNext.BackColor = Color.Transparent;
        _btnToday.BackColor = Color.Transparent;
        _refresh.BackColor = Color.Transparent;
        foreach (var b in _rangeBtns) b.BackColor = Color.Transparent;

        StyleRefresh();
        StyleTabs();
        StyleRangeButtons();
        Invalidate(true);
    }

    private void StyleRefresh()
    {
        _refresh.Pal = _pal;
        _refresh.Back = Color.Transparent;
        _refresh.HoverBack = _pal.Panel2;
        _refresh.Border = Color.Transparent;
        _refresh.Radius = 6f;
        _refresh.Bold = false;
        if (_refreshState == RefreshState.Busy)
        {
            _refresh.Enabled = false;
            _refresh.Text = "↻ 刷新中…";
            _refresh.Fore = _pal.Muted;
        }
        else if (_refreshState == RefreshState.Done)
        {
            _refresh.Enabled = false;
            _refresh.Text = "✓ 已刷新";
            _refresh.Fore = _pal.Green;
        }
        else
        {
            _refresh.Enabled = true;
            _refresh.Text = "↻ 刷新";
            _refresh.Fore = _pal.Muted;
        }
        _refresh.Invalidate();
    }

    private void StyleTabs()
    {
        foreach (var (chip, name) in new[] { (_tabCurve, "curve"), (_tabStats, "stats") })
        {
            var active = _tab == name;
            chip.Pal = _pal;
            chip.Back = Color.Transparent;
            chip.HoverBack = _pal.Panel2;
            chip.Border = Color.Transparent;
            chip.Fore = active ? _pal.Text : _pal.Muted;
            chip.Bold = active;
            chip.Underline = active;
            chip.UnderlineColor = _pal.Text;
            chip.Radius = 6f;
            chip.FontSize = 12.5f;
            chip.Invalidate();
        }
    }

    private void StyleRangeButtons()
    {
        var vals = new[] { 7, 14, 30 };
        for (var i = 0; i < 3; i++)
        {
            var active = vals[i] == _range;
            var b = _rangeBtns[i];
            b.Pal = _pal;
            b.Back = Color.Transparent;
            b.HoverBack = _pal.Panel2;
            b.Border = Color.Transparent;
            b.Fore = active ? _pal.Text : _pal.Muted;
            b.Bold = active;
            b.Underline = false;
            b.Radius = 6f;
            b.FontSize = 11.5f;
            b.Invalidate();
        }
    }

    private void StyleNavButtons()
    {
        foreach (var chip in new[] { _btnPrev, _btnNext })
        {
            chip.Pal = _pal;
            chip.Back = Color.Transparent;
            chip.HoverBack = _pal.Panel2;
            chip.Border = Color.Transparent;
            chip.Fore = chip.Enabled ? _pal.Muted : Color.FromArgb(56, _pal.Muted);
            chip.FontSize = 15f;
            chip.Radius = 6f;
            chip.Underline = false;
            chip.Invalidate();
        }
        _btnToday.Pal = _pal;
        _btnToday.Back = Color.Transparent;
        _btnToday.HoverBack = _pal.Panel2;
        _btnToday.Border = Color.Transparent;
        _btnToday.Fore = _pal.Muted;
        _btnToday.FontSize = 11f;
        _btnToday.Radius = 6f;
        _btnToday.Underline = false;
        _btnToday.Invalidate();
    }

    // ================= 渲染 =================

    private void Render()
    {
        if (_state == null) return;
        var rec = CurrentRecord();

        _keyBtn.Enabled = _entries.Count > 0;

        // 提示条
        var failed = rec != null && !rec.Ok;
        var exhausted = rec != null && rec.Ok && rec.Exhausted;
        if (failed)
        {
            _banner.Message = "该密钥采样失败：" + (string.IsNullOrEmpty(rec!.Err) ? "未知错误" : rec.Err);
            _banner.Bg = _pal.ErrBg;
            _banner.Border = _pal.ErrBorder;
            _banner.Fore = _pal.ErrText;
            _banner.Visible = true;
        }
        else if (exhausted)
        {
            _banner.Message = "该令牌额度已用尽，充值或额度重置后会自动恢复";
            _banner.Bg = _pal.WarnBg;
            _banner.Border = _pal.WarnBorder;
            _banner.Fore = _pal.WarnText;
            _banner.Visible = true;
        }
        else
        {
            _banner.Visible = false;
        }
        _banner.Invalidate();

        // tab 高亮与控件显隐
        StyleTabs();
        var isCurve = _tab == "curve";
        _curveChart.Visible = isCurve;
        _barChart.Visible = !isCurve;
        _btnPrev.Visible = isCurve;
        _btnNext.Visible = isCurve;
        _dayCur.Visible = isCurve;
        foreach (var b in _rangeBtns) b.Visible = !isCurve;

        // 底栏文案
        var interval = _state.Settings.IntervalMin <= 0 ? 10 : _state.Settings.IntervalMin;
        var atText = rec != null && rec.At > 0 ? "更新于 " + Algorithms.HmFromTs(rec.At) : "尚未采样";
        _footTime.Text = atText + " · 每 " + interval + " 分钟";

        // 密钥列表
        BuildListItems();
        _restCount = Math.Max(0, _listItems.Count - ListMax);
        _restText = "";
        if (_restCount > 0)
        {
            double sum = 0;
            for (var i = ListMax; i < _listItems.Count; i++)
            {
                var r = _listItems[i].Rec;
                if (r == null || !r.Ok) continue;
                sum += r.Exhausted ? 0 : r.Remain ?? Math.Max(0, (r.Total ?? 0) - (r.Used ?? 0));
            }
            _restText = "合计剩余 " + FmtYuan(sum);
        }

        if (isCurve) RenderCurve(rec);
        else RenderStats(rec);

        LayoutAll();
        Invalidate();
    }

    private static string FmtTotal(double n)
    {
        if (double.IsNaN(n) || double.IsInfinity(n)) return "0";
        return n == Math.Floor(n) ? n.ToString("0") : Algorithms.FmtMoney(n);
    }

    private static string FmtYuan(double v) => v == 0 ? "¥0" : "¥" + Algorithms.FmtMoney(v);

    private void RenderCurve(LatestRecord? rec)
    {
        _dayCur.Text = ShortDay(_dayOffset) + "  " + DayLabel(_dayOffset);
        _btnPrev.Enabled = _dayOffset < MaxOff;
        _btnNext.Enabled = _dayOffset > 0;
        _btnToday.Visible = _dayOffset > 0;
        StyleNavButtons();

        if (string.IsNullOrEmpty(_selectedKeyId))
        {
            _curveChart.ShowEmpty("尚未配置密钥", _pal);
            return;
        }
        if (rec != null && !rec.Ok)
        {
            _curveChart.ShowEmpty("采样失败，暂无曲线", _pal);
            return;
        }
        var series = SeriesFor(_dayOffset);
        if (series.Count == 0)
        {
            _curveChart.ShowEmpty("当日暂无采样", _pal);
            return;
        }

        var maxV = series.Max(p => p.Today);
        var step = Algorithms.NiceStep(maxV);
        var ymax = Math.Ceiling(maxV / step) * step;
        if (ymax <= 0) ymax = step;
        var expected = _dayOffset == 0 ? Algorithms.VisibleExpectedDaily(rec, ymax, DateTime.Now) : null;
        var pct = rec != null && rec.Ok ? rec.Pct ?? 50 : 50;
        var color = TierColor((int)Math.Round(pct));
        _curveChart.SetCurve(series, color, expected, _pal, _pal.Panel);
    }

    private void RenderStats(LatestRecord? rec)
    {
        StyleRangeButtons();

        void Empty(string msg)
        {
            foreach (var b in _rangeBtns) b.Visible = false;
            _barChart.ShowEmpty(msg, _pal);
        }

        if (string.IsNullOrEmpty(_selectedKeyId)) { Empty("尚未配置密钥"); return; }
        if (rec != null && !rec.Ok) { Empty("采样失败，暂无历史数据"); return; }
        if (rec == null) { Empty("暂无历史数据"); return; }

        foreach (var b in _rangeBtns) b.Visible = true;

        var items = BuildBars(_range, out var hasRecord);
        if (!hasRecord) { Empty("暂无历史数据"); return; }
        _barChart.SetBars(items, _pal, _pal.Panel);
    }

    // ================= 自绘 =================

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(_pal.Panel);

        DrawHead(g);
        DrawHero(g);
        DrawSparkline(g);
        DrawMetrics(g);
        using (var sep = new Pen(_pal.Line, 1f))
        {
            g.DrawLine(sep, PadX, _ySep1, WinW - PadX, _ySep1);
            g.DrawLine(sep, PadX, _ySep2, WinW - PadX, _ySep2);
            if (_ySep3 > 0) g.DrawLine(sep, PadX, _ySep3, WinW - PadX, _ySep3);
        }
        DrawKeyList(g);
    }

    private void DrawHead(Graphics g)
    {
        var rec = CurrentRecord();
        var hasRec = rec != null && rec.Ok;
        var pct = hasRec ? (rec!.Exhausted ? 0 : Math.Clamp((int)Math.Round(rec.Pct ?? 0), 0, 100)) : 0;
        var color = hasRec ? (rec!.Exhausted ? _pal.Red : TierColor(pct)) : _pal.LineStrong;

        const float cx = PadX + 7, cy = 22, r = 6.5f;
        using (var track = new Pen(_pal.LineStrong, 2.4f))
            g.DrawEllipse(track, cx - r, cy - r, r * 2, r * 2);
        if (pct > 0)
        {
            using var arcPen = new Pen(color, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arcPen, cx - r, cy - r, r * 2, r * 2, -90f, pct / 100f * 360f);
        }

        using var f = DrawUtil.Font(15f, FontStyle.Bold);
        using var b = new SolidBrush(_pal.Text);
        using var sf = DrawUtil.Typo();
        sf.LineAlignment = StringAlignment.Center;
        g.DrawString("血条余额", f, b, new RectangleF(PadX + 22, 8, 150, 28), sf);
    }

    private void DrawHero(Graphics g)
    {
        var rec = CurrentRecord();
        var hasKey = !string.IsNullOrEmpty(_selectedKeyId);

        var big = "—";
        var unit = "";
        var sub = "尚未配置密钥";
        var bigColor = _pal.Muted;

        if (hasKey && rec != null && rec.Ok && rec.Exhausted)
        {
            big = "0";
            unit = "% 剩余";
            bigColor = _pal.Red;
            sub = "¥0" + (rec.Total is double t && t > 0 ? " / " + FmtTotal(t) + " 元" : "");
        }
        else if (hasKey && rec != null && rec.Ok)
        {
            var pct = Math.Clamp((int)Math.Round(rec.Pct ?? 0), 0, 100);
            big = pct.ToString();
            unit = "% 剩余";
            bigColor = _pal.Text;
            var remain = rec.Remain ?? Math.Max(0, (rec.Total ?? 0) - (rec.Used ?? 0));
            sub = "剩余 " + FmtYuan(remain) + " / " + FmtTotal(rec.Total ?? 0) + " 元";
        }
        else if (hasKey && rec != null)
        {
            sub = "采样失败";
        }
        else if (hasKey)
        {
            sub = "暂无采样数据";
        }

        using var fBig = DrawUtil.NumFont(44f, FontStyle.Bold);
        using var bBig = new SolidBrush(bigColor);
        using var typo = DrawUtil.Typo();
        var bigW = g.MeasureString(big, fBig, 1000, typo).Width;
        g.DrawString(big, fBig, bBig, PadX - 2, _yHero, typo);

        if (unit.Length > 0)
        {
            using var fUnit = DrawUtil.Font(12.5f);
            using var bUnit = new SolidBrush(_pal.Muted);
            g.DrawString(unit, fUnit, bUnit, PadX - 2 + bigW + 4, _yHero + 41, typo);
        }

        using var fSub = DrawUtil.Font(12.5f);
        using var bSub = new SolidBrush(_pal.Muted);
        g.DrawString(sub, fSub, bSub, PadX - 2, _yHero + 62, typo);
    }

    private void DrawMetrics(Graphics g)
    {
        var rec = CurrentRecord();
        var hasKey = !string.IsNullOrEmpty(_selectedKeyId);
        var ok = hasKey && rec != null && rec.Ok;

        var remain = "—";
        var used = "—";
        var today = "—";
        if (ok)
        {
            var rv = rec!.Exhausted ? 0 : rec.Remain ?? Math.Max(0, (rec.Total ?? 0) - (rec.Used ?? 0));
            remain = FmtYuan(rv);
            used = rec.Used is double u ? FmtYuan(u) : "—";
            today = rec.Today is double td ? "+" + FmtYuan(td) : "—";
        }

        var labels = new[] { "剩余", "已用", "今日消耗" };
        var values = new[] { remain, used, today };
        var colW = (WinW - PadX * 2) / 3f;
        using var fLabel = DrawUtil.Font(11.5f);
        using var fValue = DrawUtil.NumFont(16.5f, FontStyle.Bold);
        using var bLabel = new SolidBrush(_pal.Muted);
        using var bValue = new SolidBrush(_pal.Text);
        using var left = DrawUtil.Typo();
        for (var i = 0; i < 3; i++)
        {
            var x = PadX + colW * i;
            g.DrawString(labels[i], fLabel, bLabel, new RectangleF(x, _yMetrics, colW, 16), left);
            g.DrawString(values[i], fValue, bValue, new RectangleF(x, _yMetrics + 16, colW, 22), left);
        }
    }

    private void DrawSparkline(Graphics g)
    {
        var rec = CurrentRecord();
        if (rec == null || !rec.Ok) return;
        var series = SeriesFor(0);
        if (series.Count < 2) return;

        var rect = new RectangleF(WinW - PadX - 126, _yHero + 10, 126, 42);
        var maxV = series.Max(p => p.Today);
        if (maxV <= 0) maxV = 1;
        var pts = new PointF[series.Count];
        for (var i = 0; i < series.Count; i++)
        {
            pts[i] = new PointF(
                rect.Left + (float)(series[i].H / 24.0 * rect.Width),
                rect.Bottom - (float)(series[i].Today / maxV * rect.Height));
        }
        var color = rec.Exhausted ? _pal.Red : TierColor((int)Math.Round(rec.Pct ?? 0));

        using (var path = new GraphicsPath())
        {
            path.AddLines(pts);
            path.AddLine(pts[^1], new PointF(pts[^1].X, rect.Bottom));
            path.AddLine(new PointF(pts[^1].X, rect.Bottom), new PointF(pts[0].X, rect.Bottom));
            path.CloseFigure();
            using var grad = new LinearGradientBrush(
                new PointF(0, rect.Top), new PointF(0, rect.Bottom),
                Color.FromArgb(36, color), Color.FromArgb(0, color));
            g.FillPath(grad, path);
        }
        using (var pen = new Pen(color, 1.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLines(pen, pts);
        using var dot = new SolidBrush(color);
        g.FillEllipse(dot, pts[^1].X - 2.2f, pts[^1].Y - 2.2f, 4.4f, 4.4f);
    }

    private void DrawKeyList(Graphics g)
    {
        if (!_listVisible) return;

        using var fTitle = DrawUtil.Font(12f);
        using var bMuted = new SolidBrush(_pal.Muted);
        using var sfLeft = DrawUtil.Typo();
        using var sfRight = DrawUtil.Typo(StringAlignment.Far);
        g.DrawString("全部密钥", fTitle, bMuted, PadX, _yListTitle + 2, sfLeft);
        g.DrawString("剩余", fTitle, bMuted, new RectangleF(PadX, _yListTitle + 2, WinW - PadX * 2, 18), sfRight);

        using var fName = DrawUtil.Font(12.5f);
        using var fNameBold = DrawUtil.Font(12.5f, FontStyle.Bold);
        using var fVal = DrawUtil.NumFont(12.5f, FontStyle.Bold);
        using var fSmall = DrawUtil.Font(11.5f);
        using var bText = new SolidBrush(_pal.Text);
        using var bPanel2 = new SolidBrush(_pal.Panel2);
        using var sfEll = DrawUtil.Typo();
        sfEll.Trimming = StringTrimming.EllipsisCharacter;
        var multiGroup = _state != null && _state.Groups.Count > 1;

        for (var i = 0; i < _rows.Count && i < _listItems.Count; i++)
        {
            var (rect, _) = _rows[i];
            var (id, gname, kname, rec) = _listItems[i];
            var selected = id == _selectedKeyId;
            if (i == _hoverRow)
            {
                using var path = DrawUtil.RoundRect(rect, 6);
                g.FillPath(bPanel2, path);
            }

            var yRow = rect.Y;
            var pct = rec != null && rec.Ok ? (rec.Exhausted ? 0 : Math.Clamp((int)Math.Round(rec.Pct ?? 0), 0, 100)) : -1;
            var dotColor = pct >= 0 ? TierColor(pct) : _pal.LineStrong;
            using (var bDot = new SolidBrush(dotColor))
                g.FillEllipse(bDot, PadX, yRow + 10, 7, 7);

            var val = "—";
            if (rec != null && rec.Ok)
            {
                var rv = rec.Exhausted ? 0 : rec.Remain ?? Math.Max(0, (rec.Total ?? 0) - (rec.Used ?? 0));
                val = FmtYuan(rv);
            }
            else if (rec != null)
            {
                val = "失败";
            }

            var valFont = rec != null && rec.Ok ? fVal : fSmall;
            var valW = TextRenderer.MeasureText(val, valFont, new Size(1000, 100), TextFormatFlags.NoPadding).Width;
            g.DrawString(val, valFont, bText, new RectangleF(PadX, yRow + 6, WinW - PadX * 2, 18), sfRight);

            var name = multiGroup ? gname + " / " + kname : kname;
            var nameRect = new RectangleF(PadX + 14, yRow + 6, WinW - PadX * 2 - 14 - valW - 10, 18);
            g.DrawString(name, selected ? fNameBold : fName, bText, nameRect, sfEll);

            // 进度条（余额方向）
            var bx = PadX;
            var by = yRow + 28;
            var bw = WinW - PadX * 2;
            const float bh = 2.5f;
            DrawUtil.FillRound(g, new RectangleF(bx, by, bw, bh), bh / 2f, _pal.Line);
            if (pct > 0)
            {
                var fillW = Math.Max(2f, bw * pct / 100f);
                DrawUtil.FillRound(g, new RectangleF(bx, by, fillW, bh), bh / 2f, dotColor);
            }
        }

        if (_restCount > 0)
        {
            var ry = _listTop + _rows.Count * RowHeight;
            g.DrawString("其余 " + _restCount + " 个密钥", fSmall, bMuted, PadX + 2, ry + 4, sfLeft);
            g.DrawString(_restText, fSmall, bMuted, new RectangleF(PadX, ry + 4, WinW - PadX * 2, 16), sfRight);
        }
    }

    // ================= 布局 =================

    private static int Measure(string text, Font font) =>
        TextRenderer.MeasureText(text, font, new Size(1000, 100), TextFormatFlags.NoPadding).Width;

    private int KeyBtnWidth()
    {
        using var f = _keyBtn.MakeFont();
        return Math.Clamp(Measure(_keyBtn.Text, f) + 18, 84, 236);
    }

    private void LayoutAll()
    {
        var kw = KeyBtnWidth();
        _keyBtn.SetBounds(WinW - PadX - kw, 9, kw, 26);

        _yHero = 40;
        _yMetrics = 132;
        var y = 184;
        if (_banner.Visible)
        {
            var h = _banner.MeasureHeight(WinW - PadX * 2);
            _banner.SetBounds(PadX, y, WinW - PadX * 2, h);
            y += h + 8;
        }

        _ySep1 = y;
        y = _ySep1 + 11;
        _yTabs = y;
        y += 28 + 6;

        _yChart = y;
        var cw = WinW - PadX * 2;
        var ch = (int)Math.Round(cw * 140.0 / 300.0);
        _curveChart.SetBounds(PadX, _yChart, cw, ch);
        _barChart.SetBounds(PadX, _yChart, cw, ch);
        y += ch + 14;

        _ySep2 = y;
        y = _ySep2 + 1 + 12;

        _listVisible = _listItems.Count > 1;
        _rows.Clear();
        if (_listVisible)
        {
            _yListTitle = y;
            y += 20;
            _listTop = y;
            var show = Math.Min(_listItems.Count, ListMax);
            for (var i = 0; i < show; i++)
            {
                _rows.Add((new RectangleF(PadX - 8, y, cw + 16, RowHeight), _listItems[i].Id));
                y += RowHeight;
            }
            if (_restCount > 0) y += 24;
            y += 10;
            _ySep3 = y;
            y = _ySep3 + 1 + 8;
        }
        else
        {
            y += 4;
            _ySep3 = y;
            y = _ySep3 + 1 + 8;
        }

        _yFoot = y;
        _btnSettings.SetBounds(PadX - 4, _yFoot, 66, 32);
        _refresh.SetBounds(PadX + 58, _yFoot, 96, 32);
        _footTime.SetBounds(WinW - PadX - 190, _yFoot, 190, 32);
        y += 32 + 8;

        if (ClientSize.Width != WinW || ClientSize.Height != y)
            ClientSize = new Size(WinW, y);

        LayoutTabRow();
    }

    private void LayoutTabRow()
    {
        var y = _yTabs;
        using (var fBold = DrawUtil.Font(12.5f, FontStyle.Bold))
        {
            var w1 = Measure(_tabCurve.Text, fBold) + 14;
            var w2 = Measure(_tabStats.Text, fBold) + 14;
            _tabCurve.SetBounds(PadX - 6, y, w1, 28);
            _tabStats.SetBounds(PadX - 6 + w1, y, w2, 28);
        }

        var right = WinW - PadX;
        if (_tab == "curve")
        {
            if (_btnToday.Visible)
            {
                _btnToday.SetBounds(right - 54, y, 54, 28);
                right -= 54 + 4;
            }
            _btnNext.SetBounds(right - 24, y, 24, 28);
            _dayCur.SetBounds(right - 24 - 90, y, 90, 28);
            _btnPrev.SetBounds(right - 24 - 90 - 24, y, 24, 28);
        }
        else
        {
            using var f = DrawUtil.Font(11.5f);
            for (var i = 2; i >= 0; i--)
            {
                var w = Measure(_rangeBtns[i].Text, f) + 14;
                _rangeBtns[i].SetBounds(right - w, y + 1, w, 26);
                right -= w + 2;
            }
        }
    }

    /// <summary>供原型截图使用：切换 tab / 偏移日期</summary>
    public void SetTab(string tab)
    {
        _tab = tab == "stats" ? "stats" : "curve";
        Render();
    }

    public void SetDayOffset(int off)
    {
        _dayOffset = Math.Clamp(off, 0, MaxOff);
        Render();
    }
}

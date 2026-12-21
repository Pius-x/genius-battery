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
        return Math.Max(24, sz.Height + 12);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(Parent?.BackColor ?? Pal.Panel);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        DrawUtil.FillRound(g, rect, 8, Bg);
        DrawUtil.DrawRound(g, rect, 8, Border, 1f);
        using var font = DrawUtil.Font(11f);
        TextRenderer.DrawText(g, Message, font, new Rectangle(9, 6, Width - 18, Height - 12), Fore,
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
    }
}

/// <summary>点击托盘图标后弹出的面板（Argus 风格：大数字 + sparkline + 三列指标 + 圆角卡片）</summary>
public sealed class PopupForm : Form
{
    private const int MaxOff = 29;
    private const int WinW = 400;
    private const int PadX = 16;

    private readonly TrayContext _ctx;
    private Palette _pal = Palette.Dark;
    private AppState? _state;
    private readonly List<(string Id, string GroupName, string KeyName)> _entries = new();
    private string? _selectedKeyId;
    private string _tab = "curve";
    private int _dayOffset;
    private int _range = 7;
    private enum RefreshState { Idle, Busy, Done }
    private RefreshState _refreshState = RefreshState.Idle;

    private readonly System.Windows.Forms.Timer _doneTimer = new() { Interval = 3000 };

    // 布局坐标（Render / LayoutAll / OnPaint 共用）
    private int _yHero = 48;
    private int _yMetrics = 134;
    private int _ySep1 = 192;
    private int _yTabs = 204;
    private int _yChart = 242;
    private int _ySep2;
    private int _yFoot;

    // 顶栏
    private readonly ChipLabel _keyBtn = new();
    private ContextMenuStrip? _keyMenu;
    private bool _keyMenuOpen;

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
        _keyBtn.FontSize = 11.5f;
        _keyBtn.Click += (_, __) => ShowKeyMenu();

        // ---- 主区提示条 ----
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
        _dayCur.Font = DrawUtil.Font(12f, FontStyle.Bold);
        _btnToday.Text = "回到今天";
        _btnToday.Click += (_, __) => { _dayOffset = 0; Render(); };
        _curveChart.BarClicked += _ => { };

        // ---- 每日统计 ----
        var vals = new[] { 7, 14, 30 };
        for (var i = 0; i < 3; i++)
        {
            var val = vals[i];
            var b = new ChipLabel { Text = "近 " + val + " 天", FontSize = 11f };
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
        _btnSettings.FontSize = 11.5f;
        _btnSettings.Click += (_, __) => { Hide(); _ctx.ShowSettings(); };
        _refresh.FontSize = 11.5f;
        _refresh.Click += async (_, __) => await DoRefreshAsync();
        _footTime.TextAlign = ContentAlignment.MiddleRight;
        _footTime.AutoSize = false;
        _footTime.AutoEllipsis = true;
        _footTime.Font = DrawUtil.Font(11f);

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

    private void ShowKeyMenu()
    {
        if (_state == null || _entries.Count == 0) return;
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Renderer = new MenuPaletteRenderer(_pal),
            BackColor = _pal.Panel2,
            ForeColor = _pal.Text,
            Font = DrawUtil.Font(11.5f),
        };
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
                _selectedKeyId = id;
                _ctx.SetIconKey(id);
            };
            menu.Items.Add(item);
        }
        _keyMenuOpen = true;
        _keyMenu?.Dispose();
        _keyMenu = menu;
        menu.Closed += (_, __) =>
        {
            _keyMenuOpen = false;
            menu.Dispose();
            if (ReferenceEquals(_keyMenu, menu)) _keyMenu = null;
        };
        menu.Show(_keyBtn, new Point(_keyBtn.Width - 4, _keyBtn.Height));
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

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateRoundRegion();
    }

    private void UpdateRoundRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using var path = DrawUtil.RoundRect(new RectangleF(0, 0, Width, Height), 10f);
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
        _keyBtn.Back = _pal.Panel2;
        _keyBtn.HoverBack = _pal.PanelActive;
        _keyBtn.Border = _pal.Line;
        _keyBtn.Fore = _pal.Text;
        _keyBtn.Radius = 7f;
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
        if (_refreshState == RefreshState.Busy)
        {
            _refresh.Enabled = false;
            _refresh.Text = "↻ 刷新中";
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
            chip.Back = active ? _pal.PanelActive : Color.Transparent;
            chip.HoverBack = active ? Color.Transparent : _pal.Panel2;
            chip.Border = Color.Transparent;
            chip.Fore = active ? _pal.Text : _pal.Muted;
            chip.Bold = active;
            chip.Radius = 7f;
            chip.FontSize = 11.5f;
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
            b.Back = active ? _pal.PanelActive : Color.Transparent;
            b.HoverBack = active ? Color.Transparent : _pal.Panel2;
            b.Border = Color.Transparent;
            b.Fore = active ? _pal.Text : _pal.Muted;
            b.Bold = active;
            b.Radius = 7f;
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
            chip.Fore = chip.Enabled ? _pal.Muted : Color.FromArgb(64, _pal.Muted);
            chip.FontSize = 15f;
            chip.Radius = 6f;
            chip.Invalidate();
        }
        _btnToday.Pal = _pal;
        _btnToday.Back = Color.Transparent;
        _btnToday.HoverBack = _pal.Panel2;
        _btnToday.Border = _pal.Line;
        _btnToday.Fore = _pal.Muted;
        _btnToday.FontSize = 10.5f;
        _btnToday.Radius = 6f;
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

        // 底栏
        var interval = _state.Settings.IntervalMin <= 0 ? 10 : _state.Settings.IntervalMin;
        var atText = rec != null && rec.At > 0 ? "更新于 " + Algorithms.HmFromTs(rec.At) : "尚未采样";
        _footTime.Text = atText + " · 每 " + interval + " 分钟";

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
        _curveChart.SetCurve(series, color, expected, _pal, _pal.ChartBg);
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
        _barChart.SetBars(items, _pal, _pal.ChartBg);
    }

    // ================= 自绘 =================

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(_pal.Panel);

        DrawHead(g);
        DrawHero(g);
        DrawMetrics(g);
        DrawSparkline(g);

        using var sep = new Pen(_pal.Line, 1f);
        g.DrawLine(sep, PadX, _ySep1, WinW - PadX, _ySep1);
        if (_ySep2 > 0) g.DrawLine(sep, PadX, _ySep2, WinW - PadX, _ySep2);
    }

    private void DrawHead(Graphics g)
    {
        var rec = CurrentRecord();
        var hasRec = rec != null && rec.Ok;
        var pct = hasRec ? (rec!.Exhausted ? 0 : Math.Clamp((int)Math.Round(rec.Pct ?? 0), 0, 100)) : 0;
        var color = hasRec ? (rec!.Exhausted ? _pal.Red : TierColor(pct)) : _pal.LineStrong;

        const float cx = PadX + 9, cy = 24, r = 7f;
        using (var track = new Pen(_pal.LineStrong, 2.4f))
            g.DrawEllipse(track, cx - r, cy - r, r * 2, r * 2);
        if (pct > 0)
        {
            using var arcPen = new Pen(color, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arcPen, cx - r, cy - r, r * 2, r * 2, -90f, pct / 100f * 360f);
        }

        using var f = DrawUtil.Font(14.5f, FontStyle.Bold);
        using var b = new SolidBrush(_pal.Text);
        using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        g.DrawString("血条余额", f, b, new RectangleF(PadX + 24, 8, 160, 32), sf);
    }

    private void DrawHero(Graphics g)
    {
        var rec = CurrentRecord();
        var hasKey = !string.IsNullOrEmpty(_selectedKeyId);

        var big = "—";
        var unit = "";
        var sub = "尚未配置密钥";
        var color = _pal.Muted;

        if (hasKey && rec != null && rec.Ok && rec.Exhausted)
        {
            big = "0";
            unit = "% 剩余";
            color = _pal.Red;
            sub = "¥0" + (rec.Total is double t && t > 0 ? " / " + FmtTotal(t) + " 元" : "");
        }
        else if (hasKey && rec != null && rec.Ok)
        {
            var pct = Math.Clamp((int)Math.Round(rec.Pct ?? 0), 0, 100);
            big = pct.ToString();
            unit = "% 剩余";
            color = TierColor(pct);
            var remain = rec.Remain ?? Math.Max(0, (rec.Total ?? 0) - (rec.Used ?? 0));
            sub = FmtYuan(remain) + " / " + FmtTotal(rec.Total ?? 0) + " 元";
        }
        else if (hasKey && rec != null)
        {
            sub = "采样失败";
        }
        else if (hasKey)
        {
            sub = "暂无采样数据";
        }

        using var fBig = DrawUtil.Font(40f, FontStyle.Bold);
        using var bBig = new SolidBrush(color);
        using var typo = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.MeasureTrailingSpaces,
        };
        var bigSize = g.MeasureString(big, fBig, 1000, typo);
        g.DrawString(big, fBig, bBig, PadX - 2, _yHero, typo);

        if (unit.Length > 0)
        {
            using var fUnit = DrawUtil.Font(12.5f);
            using var bUnit = new SolidBrush(_pal.Muted);
            g.DrawString(unit, fUnit, bUnit, PadX - 2 + bigSize.Width + 3, _yHero + bigSize.Height - 14, typo);
        }

        using var fSub = DrawUtil.Font(12f);
        using var bSub = new SolidBrush(_pal.Muted);
        g.DrawString(sub, fSub, bSub, PadX - 2, _yHero + 55, typo);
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
            used = rec.Used is double u ? "¥" + Algorithms.FmtMoney(u) : "—";
            today = rec.Today is double td ? "+¥" + Algorithms.FmtMoney(td) : "—";
        }

        var labels = new[] { "剩余", "已用", "今日消耗" };
        var values = new[] { remain, used, today };
        var colW = (WinW - PadX * 2) / 3f;
        using var fLabel = DrawUtil.Font(11.5f);
        using var fValue = DrawUtil.Font(15.5f, FontStyle.Bold);
        using var bLabel = new SolidBrush(_pal.Muted);
        using var bValue = new SolidBrush(_pal.Text);
        using var left = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near };
        for (var i = 0; i < 3; i++)
        {
            var x = PadX + colW * i;
            g.DrawString(labels[i], fLabel, bLabel, new RectangleF(x, _yMetrics, colW, 16), left);
            g.DrawString(values[i], fValue, bValue, new RectangleF(x, _yMetrics + 17, colW, 22), left);
        }
    }

    private void DrawSparkline(Graphics g)
    {
        var rec = CurrentRecord();
        if (rec == null || !rec.Ok) return;
        var series = SeriesFor(0);
        if (series.Count < 2) return;

        var rect = new RectangleF(WinW - PadX - 140, _yHero + 10, 140, 48);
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
                Color.FromArgb(56, color), Color.FromArgb(0, color));
            g.FillPath(grad, path);
        }
        using (var pen = new Pen(color, 1.8f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLines(pen, pts);
        using var dot = new SolidBrush(color);
        g.FillEllipse(dot, pts[^1].X - 2.4f, pts[^1].Y - 2.4f, 4.8f, 4.8f);
    }

    // ================= 布局 =================

    private int KeyBtnWidth()
    {
        using var f = DrawUtil.Font(11.5f);
        var w = TextRenderer.MeasureText(_keyBtn.Text, f).Width;
        return Math.Clamp(w + 18, 84, 240);
    }

    private void LayoutAll()
    {
        // 顶栏
        var kw = KeyBtnWidth();
        _keyBtn.SetBounds(WinW - PadX - kw, 11, kw, 26);

        _yHero = 48;
        _yMetrics = 134;
        _ySep1 = 192;
        var y = _ySep1 + 12;

        // 提示条
        if (_banner.Visible)
        {
            var h = _banner.MeasureHeight(WinW - PadX * 2);
            _banner.SetBounds(PadX, y, WinW - PadX * 2, h);
            y += h + 8;
        }

        // tab 行
        _yTabs = y;
        y += 28 + 10;

        // 图表
        _yChart = y;
        var cw = WinW - PadX * 2;
        var ch = (int)Math.Round(cw * 140.0 / 300.0);
        _curveChart.SetBounds(PadX, _yChart, cw, ch);
        _barChart.SetBounds(PadX, _yChart, cw, ch);
        y += ch + 14;

        // 底栏
        _ySep2 = y;
        y += 10;
        _yFoot = y;
        _btnSettings.SetBounds(PadX - 4, _yFoot, 74, 30);
        _refresh.SetBounds(PadX + 70, _yFoot, 96, 30);
        _footTime.SetBounds(WinW - PadX - 196, _yFoot, 196, 30);
        y += 30 + 8;

        if (ClientSize.Width != WinW || ClientSize.Height != y)
            ClientSize = new Size(WinW, y);

        LayoutTabRow();
    }

    private void LayoutTabRow()
    {
        var y = _yTabs;
        _tabCurve.SetBounds(PadX, y, 76, 28);
        _tabStats.SetBounds(PadX + 80, y, 76, 28);

        var right = WinW - PadX;
        if (_tab == "curve")
        {
            if (_btnToday.Visible)
            {
                _btnToday.SetBounds(right - 62, y, 62, 28);
                right -= 62 + 4;
            }
            _btnNext.SetBounds(right - 24, y, 24, 28);
            _dayCur.SetBounds(right - 24 - 82, y, 82, 28);
            _btnPrev.SetBounds(right - 24 - 82 - 24, y, 24, 28);
        }
        else
        {
            const int bw = 58, gap = 6;
            for (var i = 2; i >= 0; i--)
            {
                _rangeBtns[i].SetBounds(right - bw, y + 1, bw, 26);
                right -= bw + gap;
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

using System.Diagnostics;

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
        DrawUtil.FillRound(g, rect, 7, Bg);
        DrawUtil.DrawRound(g, rect, 7, Border, 1f);
        using var font = DrawUtil.Font(11f);
        TextRenderer.DrawText(g, Message, font, new Rectangle(9, 6, Width - 18, Height - 12), Fore,
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
    }
}

/// <summary>点击托盘图标后弹出的面板（复刻扩展 popup 的 360px 小窗）</summary>
public sealed class PopupForm : Form
{
    private const int MaxOff = 29;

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

    // 顶栏
    private readonly Panel _head = new();
    private readonly Label _title = new();
    private readonly ChipLabel _keyBtn = new();
    private readonly FlatButton _refresh = new();
    private ContextMenuStrip? _keyMenu;
    private bool _keyMenuOpen;

    // 主区
    private readonly RingPanel _ring = new();
    private readonly Label _lblRemainK = new(), _lblRemainV = new();
    private readonly Label _lblUsedK = new(), _lblUsedV = new();
    private readonly Label _lblTodayK = new(), _lblTodayV = new();
    private readonly BannerLabel _banner = new();

    // tab
    private readonly Panel _tabs = new();
    private readonly ChipLabel _tabCurve = new(), _tabStats = new();

    // 当日曲线
    private readonly Panel _paneCurve = new();
    private readonly ChipLabel _btnPrev = new(), _btnNext = new();
    private readonly Label _dayCur = new();
    private readonly ChipLabel _btnToday = new();
    private readonly ChartPanel _curveChart = new();

    // 每日统计
    private readonly Panel _paneStats = new();
    private readonly ChipLabel[] _rangeBtns = new ChipLabel[3];
    private readonly ChartPanel _barChart = new();

    // 底栏
    private readonly Panel _foot = new();
    private readonly ChipLabel _btnSettings = new();
    private readonly Label _footTime = new();

    public event Action? Hidden;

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
        _head.Controls.AddRange(new Control[] { _title, _keyBtn, _refresh });
        _title.Text = "血条余额";
        _title.AutoSize = false;
        _title.AutoEllipsis = true;
        _title.TextAlign = ContentAlignment.MiddleLeft;
        _title.Font = DrawUtil.Font(13f, FontStyle.Bold);

        _keyBtn.Align = StringAlignment.Near;
        _keyBtn.Ellipsis = true;
        _keyBtn.Click += (_, __) => ShowKeyMenu();

        _refresh.Text = "↻";
        _refresh.Font = new Font("Segoe UI Symbol", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        _refresh.Click += async (_, __) => await DoRefreshAsync();

        // ---- 主区 ----
        _ring.Pal = _pal;
        _lblRemainK.Text = "剩余";
        _lblUsedK.Text = "已用";
        _lblTodayK.Text = "今日消耗";
        _lblTodayV.Font = DrawUtil.Font(11f, FontStyle.Bold);
        _lblUsedV.Font = DrawUtil.Font(11f, FontStyle.Bold);
        _lblRemainV.Font = DrawUtil.Font(16f, FontStyle.Bold);
        _lblRemainK.Font = DrawUtil.Font(11f);
        _lblUsedK.Font = DrawUtil.Font(11f);
        _lblTodayK.Font = DrawUtil.Font(11f);
        foreach (var l in new[] { _lblRemainK, _lblUsedK, _lblTodayK })
            l.TextAlign = ContentAlignment.MiddleLeft;
        foreach (var l in new[] { _lblRemainV, _lblUsedV, _lblTodayV })
            l.TextAlign = ContentAlignment.MiddleRight;

        // ---- tab ----
        _tabs.Controls.AddRange(new Control[] { _tabCurve, _tabStats });
        _tabCurve.Text = "当日曲线";
        _tabStats.Text = "每日统计";
        _tabCurve.Click += (_, __) => { _tab = "curve"; Render(); };
        _tabStats.Click += (_, __) => { _tab = "stats"; Render(); };
        _tabs.Paint += (_, e) => DrawUtil.DrawRound(e.Graphics, new RectangleF(0.5f, 0.5f, _tabs.Width - 1, _tabs.Height - 1), 8, _pal.Line, 1f);

        // ---- 当日曲线 pane ----
        _paneCurve.Controls.AddRange(new Control[] { _btnPrev, _dayCur, _btnNext, _btnToday, _curveChart });
        _btnPrev.Text = "‹";
        _btnNext.Text = "›";
        _btnPrev.Click += (_, __) => { if (_dayOffset < MaxOff) { _dayOffset++; Render(); } };
        _btnNext.Click += (_, __) => { if (_dayOffset > 0) { _dayOffset--; Render(); } };
        _dayCur.TextAlign = ContentAlignment.MiddleCenter;
        _dayCur.Font = DrawUtil.Font(12f, FontStyle.Bold);
        _btnToday.Text = "回到今天";
        _btnToday.Click += (_, __) => { _dayOffset = 0; Render(); };
        _curveChart.BarClicked += _ => { };

        // ---- 每日统计 pane ----
        for (var i = 0; i < 3; i++)
        {
            var val = i == 0 ? 7 : i == 1 ? 14 : 30;
            var b = new ChipLabel { Text = "近 " + val + " 天" };
            b.Click += (_, __) => { _range = val; Render(); };
            _rangeBtns[i] = b;
            _paneStats.Controls.Add(b);
        }
        _paneStats.Controls.Add(_barChart);
        _barChart.BarClicked += off =>
        {
            _dayOffset = Math.Clamp(off, 0, MaxOff);
            _tab = "curve";
            Render();
        };

        // ---- 底栏 ----
        _foot.Controls.AddRange(new Control[] { _btnSettings, _footTime });
        _btnSettings.Text = "⚙ 设置";
        _btnSettings.Align = StringAlignment.Near;
        _btnSettings.Click += (_, __) => { Hide(); _ctx.ShowSettings(); };
        _footTime.TextAlign = ContentAlignment.MiddleRight;
        _footTime.Font = DrawUtil.Font(11f);
        _foot.Paint += (_, e) =>
        {
            using var p = new Pen(_pal.Line, 1f);
            e.Graphics.DrawLine(p, 0, 0, _foot.Width, 0);
        };

        Controls.AddRange(new Control[]
        {
            _head, _ring, _lblRemainK, _lblRemainV, _lblUsedK, _lblUsedV, _lblTodayK, _lblTodayV,
            _banner, _tabs, _paneCurve, _paneStats, _foot,
        });

        _paneCurve.BackColor = _pal.Panel;
        _paneStats.BackColor = _pal.Panel;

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
            BackColor = _pal.Panel,
            ForeColor = _pal.Text,
            Font = DrawUtil.Font(11f),
        };
        foreach (var e in _entries)
        {
            var id = e.Id;
            var item = new ToolStripMenuItem((id == _selectedKeyId ? "✓ " : "   ") + e.GroupName + " / " + e.KeyName)
            {
                ForeColor = _pal.Text,
                BackColor = _pal.Panel,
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
        menu.Show(_keyBtn, new Point(0, _keyBtn.Height));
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

    // ================= 主题 / 样式 =================

    private void ApplyPalette()
    {
        BackColor = _pal.Panel;
        ForeColor = _pal.Text;

        _head.BackColor = _pal.HeadBg;
        _head.Paint -= Head_Paint;
        _head.Paint += Head_Paint;
        _title.ForeColor = _pal.Text;
        _keyBtn.Pal = _pal;
        _keyBtn.Back = _pal.Panel2;
        _keyBtn.Border = _pal.Line;
        _keyBtn.Fore = _pal.Text;
        _keyBtn.Invalidate();

        _ring.Pal = _pal;
        _ring.BackColor = _pal.Panel;
        foreach (var l in new[] { _lblRemainK, _lblUsedK, _lblTodayK })
        {
            l.BackColor = _pal.Panel;
            l.ForeColor = _pal.Muted;
        }
        foreach (var l in new[] { _lblRemainV, _lblUsedV, _lblTodayV })
            l.BackColor = _pal.Panel;

        _banner.Pal = _pal;
        _tabs.BackColor = _pal.ChartBg;
        _tabs.Invalidate();
        foreach (var c in new Control[] { _tabCurve, _tabStats, _btnPrev, _btnNext, _btnToday, _btnSettings })
        {
            if (c is ChipLabel cl)
            {
                cl.Pal = _pal;
                cl.Invalidate();
            }
        }
        _paneCurve.BackColor = _pal.Panel;
        _paneStats.BackColor = _pal.Panel;
        _dayCur.BackColor = _pal.Panel;
        _dayCur.ForeColor = _pal.Text;
        _btnPrev.BackColor = Color.Transparent;
        _btnNext.BackColor = Color.Transparent;
        _btnToday.BackColor = Color.Transparent;
        _foot.BackColor = _pal.HeadBg;
        _footTime.ForeColor = _pal.Muted;
        _footTime.BackColor = _pal.HeadBg;
        _btnSettings.BackColor = Color.Transparent;
        _btnSettings.Pal = _pal;
        _btnSettings.Fore = _pal.Muted;
        _btnSettings.Invalidate();
        _refresh.Pal = _pal;
        _refresh.BackColor = Color.Transparent;

        StyleRefresh();
        Invalidate(true);
    }

    private void Head_Paint(object? sender, PaintEventArgs e)
    {
        using var p = new Pen(_pal.Line, 1f);
        e.Graphics.DrawLine(p, 0, _head.Height - 1, _head.Width, _head.Height - 1);
    }

    private void StyleRefresh()
    {
        if (_refreshState == RefreshState.Busy)
        {
            _refresh.Enabled = false;
            _refresh.Text = "↻";
            _refresh.Fore = _pal.Muted;
            _refresh.Border = _pal.Line;
        }
        else if (_refreshState == RefreshState.Done)
        {
            _refresh.Enabled = false;
            _refresh.Text = "✓";
            _refresh.Fore = _pal.Green;
            _refresh.Border = _pal.Green;
        }
        else
        {
            _refresh.Enabled = true;
            _refresh.Text = "↻";
            _refresh.Fore = _pal.Muted;
            _refresh.Border = _pal.Line;
        }
        _refresh.Invalidate();
    }

    private void StyleTabs()
    {
        foreach (var (chip, name) in new[] { (_tabCurve, "curve"), (_tabStats, "stats") })
        {
            var active = _tab == name;
            chip.Back = active ? _pal.Panel2 : Color.Transparent;
            chip.Border = Color.Transparent;
            chip.Fore = active ? _pal.Text : _pal.Muted;
            chip.Bold = active;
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
            b.Back = active ? _pal.PanelActive : _pal.Panel2;
            b.Border = active ? _pal.LineStrong : _pal.Line;
            b.Fore = active ? _pal.Text : _pal.Muted;
            b.Bold = active;
            b.Invalidate();
        }
    }

    private void StyleNavButtons()
    {
        foreach (var chip in new[] { _btnPrev, _btnNext })
        {
            chip.Back = chip.Enabled ? _pal.Panel2 : Color.Transparent;
            chip.Border = _pal.Line;
            chip.Fore = _pal.Muted;
            chip.Radius = 6f;
            chip.Invalidate();
        }
        _btnToday.Back = Color.Transparent;
        _btnToday.Border = _pal.Line;
        _btnToday.Fore = _pal.Muted;
        _btnToday.Radius = 6f;
        _btnToday.Invalidate();
    }

    // ================= 渲染 =================

    private void Render()
    {
        if (_state == null) return;
        var rec = CurrentRecord();

        // 顶栏
        _keyBtn.Enabled = _entries.Count > 0;

        // 环形 + 三行
        if (rec != null && rec.Ok && rec.Exhausted)
        {
            var red = _pal.Red;
            _ring.ArcPct = 0;
            _ring.ArcColor = red;
            _ring.CenterText = "0%";
            _ring.CenterColor = red;
            _ring.Invalidate();
            _lblRemainV.Text = "¥0" + (rec.Total is double t && t > 0 ? " / " + FmtTotal(t) + " 元" : "");
            _lblRemainV.ForeColor = red;
            _lblUsedV.Text = rec.Used is double u ? "¥" + Algorithms.FmtMoney(u) : "—";
            _lblUsedV.ForeColor = _pal.Text;
            _lblTodayV.Text = rec.Today is double td ? "+¥" + Algorithms.FmtMoney(td) : "—";
            _lblTodayV.ForeColor = _pal.Text;
        }
        else if (rec == null || !rec.Ok)
        {
            _ring.ArcPct = 0;
            _ring.ArcColor = _pal.Line;
            _ring.CenterText = "—";
            _ring.CenterColor = _pal.Text;
            _ring.Invalidate();
            _lblRemainV.Text = "—";
            _lblRemainV.ForeColor = _pal.Text;
            _lblUsedV.Text = "—";
            _lblUsedV.ForeColor = _pal.Text;
            _lblTodayV.Text = "—";
            _lblTodayV.ForeColor = _pal.Text;
        }
        else
        {
            var pct = Math.Max(0, Math.Min(100, (int)Math.Round(rec.Pct ?? 0)));
            var color = pct >= 50 ? _pal.Green : pct >= 20 ? _pal.Orange : _pal.Red;
            _ring.ArcPct = pct;
            _ring.ArcColor = color;
            _ring.CenterText = pct + "%";
            _ring.CenterColor = color;
            _ring.Invalidate();
            var remain = rec.Remain ?? Math.Max(0, (rec.Total ?? 0) - (rec.Used ?? 0));
            _lblRemainV.Text = "¥" + Algorithms.FmtMoney(remain) + " / " + FmtTotal(rec.Total ?? 0) + " 元";
            _lblRemainV.ForeColor = color;
            _lblUsedV.Text = "¥" + Algorithms.FmtMoney(rec.Used ?? 0);
            _lblUsedV.ForeColor = _pal.Text;
            _lblTodayV.Text = "+¥" + Algorithms.FmtMoney(rec.Today ?? 0);
            _lblTodayV.ForeColor = _pal.Text;
        }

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

        // tab 高亮
        StyleTabs();
        _paneCurve.Visible = _tab == "curve";
        _paneStats.Visible = _tab == "stats";

        // 底栏
        var interval = _state.Settings.IntervalMin <= 0 ? 10 : _state.Settings.IntervalMin;
        var atText = rec != null && rec.At > 0 ? "更新于 " + Algorithms.HmFromTs(rec.At) : "尚未采样";
        _footTime.Text = atText + " · 每 " + interval + " 分钟";

        if (_tab == "curve") RenderCurve(rec);
        else RenderStats(rec);

        LayoutAll();
    }

    private static string FmtTotal(double n)
    {
        if (double.IsNaN(n) || double.IsInfinity(n)) return "0";
        return n == Math.Floor(n) ? n.ToString("0") : Algorithms.FmtMoney(n);
    }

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
        var color = pct >= 50 ? _pal.Green : pct >= 20 ? _pal.Orange : _pal.Red;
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

        var n = _range;
        var todayKey = DayKeyOf(DateTime.Today);
        var items = new List<ChartPanel.BarItem>();
        var hasRecord = false;

        Dictionary<string, List<HistoryPoint>>? byDay = null;
        if (_state != null && _selectedKeyId != null) _state.History.TryGetValue(_selectedKeyId, out byDay);

        for (var off = n - 1; off >= 0; off--)
        {
            var dayKey = DayKeyOf(DateOfOffset(off));
            List<HistoryPoint>? series = null;
            if (byDay != null && byDay.TryGetValue(dayKey, out var pts)) series = pts;
            if (series != null && series.Count > 0) hasRecord = true;
            double total = 0;
            if (off == 0 && rec.Day == todayKey) total = rec.Today ?? 0;
            else if (series != null && series.Count > 0) total = series[^1].Today;
            var reset = series != null && series.Any(p => p.Reset == true);
            items.Add(new ChartPanel.BarItem(off, ShortDay(off), total, reset));
        }
        if (!hasRecord) { Empty("暂无历史数据"); return; }
        _barChart.SetBars(items, _pal, _pal.ChartBg);
    }

    // ================= 布局 =================

    private void LayoutAll()
    {
        // 顶栏
        _head.SetBounds(0, 0, 360, 36);
        _title.SetBounds(12, 4, 82, 28);
        _keyBtn.SetBounds(96, 5, 196, 26);
        _refresh.SetBounds(296, 5, 52, 26);

        var y = 36 + 6;

        // hero
        _ring.SetBounds(12, y + 2, 68, 68);
        const int sx = 92, kw = 60, sw = 348 - sx;
        _lblRemainK.SetBounds(sx, y, kw, 24);
        _lblRemainV.SetBounds(sx + kw, y, sw - kw, 24);
        _lblUsedK.SetBounds(sx, y + 26, kw, 18);
        _lblUsedV.SetBounds(sx + kw, y + 26, sw - kw, 18);
        _lblTodayK.SetBounds(sx, y + 46, kw, 18);
        _lblTodayV.SetBounds(sx + kw, y + 46, sw - kw, 18);
        y += 70;

        // 提示条
        if (_banner.Visible)
        {
            var h = _banner.MeasureHeight(336);
            _banner.SetBounds(12, y, 336, h);
            y += h;
        }

        // tabs
        _tabs.SetBounds(12, y + 8, 336, 28);
        var tw = (336 - 12) / 2;
        _tabCurve.SetBounds(4, 3, tw, 22);
        _tabStats.SetBounds(4 + tw + 4, 3, tw, 22);
        y += 8 + 28;

        // panes
        _paneCurve.SetBounds(12, y + 6, 336, 196);
        _paneStats.SetBounds(12, y + 6, 336, 196);
        y += 6 + 196;

        // 底栏
        _foot.SetBounds(0, y + 8, 360, 30);
        _btnSettings.SetBounds(12, 3, 70, 24);
        _footTime.SetBounds(100, 3, 248, 24);
        y += 8 + 30;

        ClientSize = new Size(360, y + 4);

        LayoutCurvePane();
        LayoutStatsPane();
    }

    private void LayoutCurvePane()
    {
        var mid = 168;
        var lw = 96;
        var g = _curveChart;
        _btnPrev.SetBounds(mid - lw / 2 - 6 - 24, 0, 24, 24);
        _btnNext.SetBounds(mid + lw / 2 + 6, 0, 24, 24);
        _dayCur.SetBounds(mid - lw / 2, 0, lw, 24);
        _btnToday.SetBounds(336 - 58, 0, 58, 24);

        var cw = 336;
        var ch = (int)Math.Round(cw * 140.0 / 300.0); // 157
        g.SetBounds(0, 30, cw, ch);
    }

    private void LayoutStatsPane()
    {
        const int gap = 4;
        var bw = (336 - gap * 2) / 3;
        for (var i = 0; i < 3; i++)
            _rangeBtns[i].SetBounds(i * (bw + gap), 0, bw, 24);

        var cw = 336;
        var ch = (int)Math.Round(cw * 140.0 / 300.0);
        _barChart.SetBounds(0, 32, cw, ch);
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

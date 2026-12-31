using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace BloodBarTray;

/// <summary>
/// 设置窗口（自绘无边框圆角 Window + 卡片分区）：采样周期 / 主题 / 托盘图标 / 任务栏组件 / 开机自启 / 分组 / 多密钥。
/// 编辑草稿副本，保存时校验后写回；取消不改原状态。
/// </summary>
public sealed class SettingsForm : Form
{
    private const int WinW = 844;
    private const int TitleH = 62;
    private const int FooterH = 66;
    private const int BodyPadX = 24;
    private const int RowH = 39;
    private const int WinH = 662;
    private const int GroupHeight = 66;
    private float _scale = 1f;
    private int Pixels(int value) => (int)Math.Round(value * _scale);
    private readonly Dictionary<Control, Rectangle> _logicalBounds = new();
    private const int KeyHeight = 54;
    private const int FooterTop = WinH - FooterH - 1;
    private const string WindowTitle = "Genius Battery · 设置";
    private const string FooterHintText = "拖动左侧手柄排序 · 点击掩码复制 · 点击铃铛设置提醒";
    private static readonly string[] ThemeValues = { Palette.ThemeSystem, Palette.ThemeLight, Palette.ThemeDark };
    private static readonly string[] ThemeLabels = { "跟随系统", "浅色", "深色" };
    private static readonly string[] TrayIconLabels = { "应用图标", "环形百分比" };

    // ---------- Win32 ----------
    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 2;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    // ---------- 状态 ----------
    private readonly AppState _draft;
    private readonly Action<AppState> _onSaved;
    private readonly bool _initialAutoStart;
    private readonly bool _focusSecret;
    private readonly ToolTip _tip = new();
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = 2200 };
    private string? _toastText;

    private Palette _pal;
    private WindowCorners? _corners;

    private string? _errorText;

    // ---------- 标题栏 ----------
    private readonly FlatButton _btnClose = new() { Kind = FlatButton.ButtonKind.Close, AccessibleName = "关闭" };

    // ---------- 通用 ----------
    private readonly SelectBox _intervalSelect = new() { Placeholder = "每 10 分钟" };
    private readonly SegmentedControl _themeSeg = new();
    private readonly SegmentedControl _trayIconSeg = new();
    private readonly CheckChip _widgetPct = new() { Text = "剩余比例" };
    private readonly CheckChip _widgetToday = new() { Text = "今日消耗" };
    private readonly CheckChip _widgetCurve = new() { Text = "消耗曲线" };
    private readonly ToggleSwitch _autoStartToggle = new();

    private readonly UiLabel _btnAddGroup = new()
    {
        Text = "新建分组", ShowPlus = true, Kind = UiLabel.Tone.Green, Bold = true,
        Hoverable = true, Cursor = Cursors.Hand, Align = StringAlignment.Center
    };

    private readonly UiLabel _alertSummary = new()
    {
        ShowBell = true, FontSize = 13, Hoverable = true, Cursor = Cursors.Hand
    };

    // ---------- 底栏 ----------
    private readonly UiLabel _footHint = new();
    private readonly FlatButton _btnCancel = new() { Text = "取消" };
    private readonly FlatButton _btnSave = new() { Text = "保存", Kind = FlatButton.ButtonKind.Primary };

    public SettingsForm(AppState state, Action<AppState> onSaved, bool focusSecret = false)
    {
        _draft = Storage.Clone(state);
        Storage.Normalize(_draft);
        _onSaved = onSaved;
        _focusSecret = focusSecret;

        _pal = Palette.Current();

        Text = WindowTitle;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        ClientSize = new Size(WinW, WinH);
        BackColor = _pal.Panel;
        ForeColor = _pal.Text;
        Font = DrawUtil.Font(14f);
        Icon = IconPainter.Create(new ActionState(IconKind.Ok, "63", 63, 63, 315.6, "ok"), null, 32);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                                         | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        BuildUi();
        foreach (Control control in Controls)
        {
            _logicalBounds[control] = control.Bounds;
            if (control != _btnCancel && control != _btnClose && control != _btnSave)
                control.MouseDown += (_, __) => StageEdit();
        }

        _rows.MouseDown += (_, __) => StageEdit();
        ApplyScale();
        _foldTimer.Tick += (_, __) => AdvanceFold();

        // 初始数据绑定
        _themeSeg.SetSelected(ThemeIndex(_draft.Settings.Theme));
        _trayIconSeg.SetSelected(TrayIconStyles.Normalize(_draft.Settings.TrayIconStyle) == TrayIconStyles.Ring
            ? 1
            : 0);
        _widgetPct.SetChecked(_draft.Settings.WidgetPct);
        _widgetToday.SetChecked(_draft.Settings.WidgetToday);
        _widgetCurve.SetChecked(_draft.Settings.WidgetCurve);
        _initialAutoStart = Startup.IsEnabled();
        _autoStartToggle.Checked = _initialAutoStart;
        _toastTimer.Tick += (_, __) =>
        {
            _toastTimer.Stop();
            _toastText = null;
            RefreshFooterHint();
        };
        var ivIdx = Array.IndexOf(Storage.Intervals, _draft.Settings.IntervalMin);
        _intervalSelect.SetItems(Storage.Intervals.Select(Algorithms.IntervalLabel).ToArray(), ivIdx >= 0 ? ivIdx : 1);
        foreach (var group in _draft.Groups.Skip(1)) _collapsed.Add(group.Id);
        RebuildRows();
        _dirty = false;
        ApplyTheme();
    }

    /// <summary>按当前全局主题重读配色并刷新本窗全部控件（供主程序在主题变化时调用）</summary>
    public void ApplyTheme()
    {
        if (_foldGroup != null) RebuildRows(true);
        _pal = _draft.Settings.Theme switch
        {
            Palette.ThemeLight => Palette.Light,
            Palette.ThemeSystem when Palette.IsSystemLight() => Palette.Light,
            _ => Palette.Dark
        };
        if (Palette.ForceLight.HasValue) _pal = Palette.Current();
        BackColor = _pal.Panel;
        ForeColor = _pal.Text;
        ApplyPaletteTree(this);
        RefreshFooterHint();
        _viewport.BackColor = _rows.BackColor = _pal.Panel;
        foreach (Control row in _rows.Controls)
            row.BackColor = row.Tag is GroupConfig ? _pal.Panel2 : row.Tag is KeyConfig ? _pal.Bg : _pal.Panel;
        Invalidate(true);
    }

    /// <summary>托盘菜单切换主题时同步设置窗：更新草稿主题、分段选中和整套配色</summary>
    public void SyncTheme(string theme)
    {
        _draft.Settings.Theme = Palette.NormalizeTheme(theme);
        _themeSeg.SetSelected(ThemeIndex(_draft.Settings.Theme));
        ApplyTheme();
    }

    /// <summary>托盘菜单或外部切换托盘图标样式时同步设置窗：更新草稿与分段选中</summary>
    public void SyncTrayIcon(string style)
    {
        _draft.Settings.TrayIconStyle = TrayIconStyles.Normalize(style);
        _trayIconSeg.SetSelected(_draft.Settings.TrayIconStyle == TrayIconStyles.Ring ? 1 : 0);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        StageEdit();
        if (e.Button != MouseButtons.Left || e.Y >= Pixels(TitleH)) return;
        // 无边框窗口：标题栏按下时交给系统拖动
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!_focusSecret || _draft.Groups.FirstOrDefault() is not { } group) return;
        BeginEdit(group, group.Keys.FirstOrDefault());
        _value?.FocusInput();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs args)
    {
        base.OnDpiChanged(args);
        ApplyScale();
        RebuildRows();
    }

    private void ApplyScale()
    {
        var work = Screen.FromControl(this).WorkingArea;
        _scale = Math.Min(DeviceDpi / 96f, Math.Min((work.Height - 16f) / WinH, (work.Width - 16f) / WinW));
        ClientSize = new Size(Pixels(WinW), Pixels(WinH));
        foreach (var pair in _logicalBounds)
        {
            var bounds = pair.Value;
            pair.Key.SetBounds(Pixels(bounds.X), Pixels(bounds.Y), Pixels(bounds.Width), Pixels(bounds.Height));
            if (pair.Key is ThemedControl control) control.UiScale = _scale;
        }

        _intervalSelect.LayoutMenu();
        UpdateRoundRegion();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateRoundRegion();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.ScaleTransform(_scale, _scale);
        DrawUtil.DrawWindowFrame(g, WinW, WinH, 12f, _pal.WinBorder, _pal.Panel, _pal.WinGlow);
        // 四角抗锯齿覆盖层：盖掉窗口 Region 硬裁剪的圆角阶梯
        _corners ??= new WindowCorners(this);

        _corners.Apply(_pal.WinBorder, _pal.Panel, _pal.WinGlow, 12f, _scale);
        DrawTitleBar(g);
        using var sep = new Pen(_pal.Line, 1f);
        // 整数坐标的 1px 线会被抗锯齿摊到两行，偏移半像素保证与原型一致的清晰分隔线
        g.DrawLine(sep, 0, TitleH + 0.5f, WinW, TitleH + 0.5f);
        g.DrawLine(sep, BodyPadX, 173, WinW - BodyPadX, 173);
        g.DrawLine(sep, 0, FooterTop + 0.5f, WinW, FooterTop + 0.5f);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Enter && _editGroup != null)
        {
            StageEdit();
            return true;
        }

        if (keyData == Keys.Escape)
        {
            if (_intervalSelect.CloseMenu()) return true;
            if (_editGroup != null) CancelEdit();
            else Close();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _foldTimer.Dispose();
            _corners?.Dispose();
            _toastTimer.Stop();
            _toastTimer.Dispose();
            _tip.Dispose();
        }

        base.Dispose(disposing);
    }

    // ---------- 构建界面 ----------
    private void BuildUi()
    {
        _btnClose.SetBounds(WinW - BodyPadX - 34, 14, 34, 34);
        _btnClose.Click += (_, __) => Close();
        Controls.Add(_btnClose);

        BuildGeneralCard();

        BuildFooter();
    }

    private readonly Panel _viewport = new() { AutoScroll = true };
    private readonly Panel _rows = new();
    private readonly HashSet<string> _collapsed = new();
    private readonly System.Windows.Forms.Timer _foldTimer = new() { Interval = 15 };
    private readonly Stopwatch _foldClock = new();
    private GroupConfig? _foldGroup;
    private FoldStrip? _strip;
    private float _foldFrom;
    private readonly UiLabel _summary = new() { Bold = true, FontSize = 18f };
    private object? _changedRow;
    private GroupConfig? _editGroup;
    private KeyConfig? _editKey;
    private bool _adding;
    private bool _editingAlert;
    private InputBox? _name, _value, _limit;
    private bool _dirty;
    private bool _saved;
    private int ListWidth => Pixels(WinW - BodyPadX * 2 - 2);

    private void BuildGeneralCard()
    {
        void Place(Control control, int left, int top, int width, int height = 34)
        {
            control.SetBounds(left, top, width, height);
            Controls.Add(control);
        }

        _themeSeg.Items = ThemeLabels;
        _trayIconSeg.Items = TrayIconLabels;
        _trayIconSeg.Icons = BuildTrayIconSegIcons();
        Place(MakeLabel("主题", 14), 24, 78, 64);
        Place(_themeSeg, 95, 78, 230);
        Place(MakeLabel("采样间隔", 14), 476, 78, 65);
        Place(_intervalSelect, 544, 80, 120, 30);
        Place(MakeLabel("开机自启", 14), 717, 78, 65);
        Place(_autoStartToggle, 785, 85, 34, 20);
        Place(MakeLabel("托盘图标", 14), 24, 125, 68);
        Place(_trayIconSeg, 95, 125, 252);
        Place(MakeLabel("任务栏组件", 14), 476, 125, 78);
        Place(_widgetPct, 558, 127, 82, 29);
        Place(_widgetToday, 649, 127, 82, 29);
        Place(_widgetCurve, 740, 127, 82, 29);
        _summary.Text = "分组与密钥";
        _summary.Kind = UiLabel.Tone.Text;
        Place(_summary, 25, 180, 98, 38);
        Place(_alertSummary, 130, 183, 110, 32);
        var legend = new UiLabel { PaintText = graphics => UiIcons.DrawQuotaLegend(graphics, 0, 16, _pal) };
        Place(legend, 252, 183, 300, 32);
        _alertSummary.Click += (_, __) =>
        {
            foreach (var group in _draft.Groups)
            {
                if (Algorithms.IsLow(Algorithms.SumUsage(_draft, group.Keys), group.AlertLimit))
                {
                    EditAlert(group.Id, null);
                    return;
                }

                foreach (var key in group.Keys)
                {
                    if (!_draft.Latest.TryGetValue(key.Id, out var record) ||
                        !Algorithms.IsLow(Algorithms.UsageOf(record), key.AlertLimit)) continue;
                    EditAlert(group.Id, key.Id);
                    return;
                }
            }
        };
        Place(_btnAddGroup, 728, 183, 91, 32);
        _btnAddGroup.Click += (_, __) =>
        {
            if (!FinishEdit()) return;
            var group = new GroupConfig { Id = Storage.NewId(), Name = "新分组", BaseUrl = "", Adapter = "packy" };
            _draft.Groups.Add(group);
            BeginEdit(group, null, true);
        };
        Place(_viewport, BodyPadX + 1, 235, WinW - BodyPadX - 2, FooterTop - 247);
        _viewport.Controls.Add(_rows);
        _intervalSelect.SelectedIndexChanged += index =>
        {
            if (index < 0 || index >= Storage.Intervals.Length) return;
            _draft.Settings.IntervalMin = Storage.Intervals[index];
            _dirty = true;
        };
        _themeSeg.SelectionChanged += index =>
        {
            _draft.Settings.Theme = ThemeValues[index];
            _dirty = true;
            ApplyTheme();
        };
        _trayIconSeg.SelectionChanged += index =>
        {
            _draft.Settings.TrayIconStyle = index == 1 ? TrayIconStyles.Ring : TrayIconStyles.App;
            _dirty = true;
        };
        foreach (var chip in new[] { _widgetPct, _widgetToday, _widgetCurve })
        {
            chip.CheckedChanged += (_, __) =>
            {
                _dirty = true;
                if (!_widgetPct.Checked && !_widgetToday.Checked && !_widgetCurve.Checked)
                    ShowFooterToast("保存后将隐藏任务栏组件");
            };
        }

        _autoStartToggle.CheckedChanged += (_, __) => _dirty = true;
    }

    private void ToggleGroup(GroupConfig group)
    {
        if (!FinishEdit()) return;
        if (_foldGroup != null && _foldGroup != group) RebuildRows(true);
        var expanding = _collapsed.Remove(group.Id);
        if (!expanding) _collapsed.Add(group.Id);
        if (!SystemInformation.IsMenuAnimationEnabled || group.Keys.Count == 0)
        {
            RebuildRows(true);
            return;
        }

        if (_strip == null)
        {
            _foldGroup = group;
            var height = Math.Min(_viewport.Height, group.Keys.Count * Pixels(KeyHeight));
            _strip = new FoldStrip(ListWidth, height) { Progress = expanding ? 0 : 1 };
            using (var graphics = Graphics.FromImage(_strip.Image)) graphics.Clear(_pal.Panel);
            var top = 0;
            foreach (var key in group.Keys)
            {
                if (top >= height) break;
                using var preview = AddRow(group, key, ref top, false);
                ApplyPaletteTree(preview);
                preview.DrawToBitmap(_strip.Image, preview.Bounds);
            }

            _strip.ApplyPalette(_pal);
            _rows.Controls.Add(_strip);
            RebuildRows(true, true);
        }

        _foldFrom = _strip.Progress;
        _foldClock.Restart();
        _foldTimer.Start();
    }

    private void AdvanceFold()
    {
        if (_strip == null || _foldGroup == null) return;
        var target = _collapsed.Contains(_foldGroup.Id) ? 0f : 1f;
        var duration = Math.Max(60, 200 * Math.Abs(target - _foldFrom));
        var elapsed = (float)_foldClock.Elapsed.TotalMilliseconds / duration;
        if (elapsed >= 1)
        {
            RebuildRows(true);
            return;
        }

        var remaining = 1 - elapsed;
        _strip.Progress = target + (_foldFrom - target) * remaining * remaining * remaining;
        var height = (int)Math.Round(_strip.Progress * _strip.Image.Height);
        var delta = height - _strip.Height;
        _rows.SuspendLayout();
        foreach (Control row in _rows.Controls)
        {
            if (row.Tag == _foldGroup)
                row.Invalidate(new Rectangle(Pixels(12), Pixels(10), Pixels(34), Pixels(49)), true);
            else if (row != _strip && row.Top >= _strip.Bottom) row.Top += delta;
        }

        _strip.Height = height;
        _strip.Invalidate();
        _rows.Height += delta;
        _rows.ResumeLayout(true);
    }

    private void RebuildRows(bool reuse = false, bool startingFold = false)
    {
        var offset = -_viewport.AutoScrollPosition.Y;
        var batch = _viewport.IsHandleCreated && _viewport.Visible;
        const int setRedraw = 0x000B;
        if (batch) SendMessage(_viewport.Handle, setRedraw, IntPtr.Zero, IntPtr.Zero);
        try
        {
            if (!startingFold && _strip != null)
            {
                _foldTimer.Stop();
                _foldGroup = null;
                _strip.Dispose();
                _strip = null;
            }

            LayoutRows(reuse);
            var maxOffset = Math.Max(0, _rows.Height - _viewport.ClientSize.Height);
            _viewport.AutoScrollPosition = new Point(0, Math.Min(offset, maxOffset));
            if ((_name ?? _limit)?.Parent is Control editor) _viewport.ScrollControlIntoView(editor);
        }
        finally
        {
            if (batch)
            {
                SendMessage(_viewport.Handle, setRedraw, (IntPtr)1, IntPtr.Zero);
                _viewport.Invalidate(true);
            }
        }
    }

    private void LayoutRows(bool reuse)
    {
        _rows.SuspendLayout();
        var existing = new Dictionary<object, Panel>();
        foreach (var row in _rows.Controls.OfType<Panel>().ToArray())
        {
            if (reuse && row.Tag != null && row.Tag != _changedRow && row.Tag != ((object?)_editKey ?? _editGroup))
                existing.Add(row.Tag, row);
            else row.Dispose();
        }

        _changedRow = null;
        _rows.BackColor = _pal.Panel;
        _name = _value = _limit = null;
        var count = Algorithms.Alerts(_draft).Count();
        _alertSummary.Visible = count > 0;
        _alertSummary.Text = count + " 项余额不足";
        _alertSummary.Kind = UiLabel.Tone.Orange;
        var top = 0;

        void PlaceRow(GroupConfig group, KeyConfig? key)
        {
            var id = (object?)key ?? group;
            if (!existing.TryGetValue(id, out var row))
            {
                row = AddRow(group, key, ref top);
                ApplyPaletteTree(row);
            }
            else
            {
                existing.Remove(id);
                row.Top = top;
                top += row.Height;
            }
        }

        foreach (var group in _draft.Groups)
        {
            if (top > 0) top += Pixels(10);
            PlaceRow(group, null);
            if (group == _foldGroup && _strip != null)
            {
                _strip.SetBounds(0, top, ListWidth, (int)(_strip.Image.Height * _strip.Progress));
                top += _strip.Height;
            }
            else if (!_collapsed.Contains(group.Id))
                foreach (var key in group.Keys)
                    PlaceRow(group, key);
        }

        _rows.Size = new Size(ListWidth, top);
        foreach (var removed in existing.Values) removed.Dispose();
        _rows.ResumeLayout(true);
    }

    private Panel AddRow(GroupConfig group, KeyConfig? key, ref int top, bool attach = true)
    {
        var header = key == null;
        var row = new Panel { Tag = (object?)key ?? group, BackColor = header ? _pal.Panel2 : _pal.Bg };
        var rowHeight = header ? GroupHeight : KeyHeight;
        row.Click += (_, __) => StageEdit();
        row.SetBounds(0, top, ListWidth, Pixels(rowHeight));
        if (attach) _rows.Controls.Add(row);
        top += row.Height;
        var usage = header
            ? Algorithms.SumUsage(_draft, group.Keys)
            : Algorithms.UsageOf(_draft.Latest.TryGetValue(key!.Id, out var record) ? record : null);
        var threshold = header ? group.AlertLimit : key!.AlertLimit;
        var low = Algorithms.IsLow(usage, threshold);
        row.Paint += (_, args) =>
        {
            var graphics = args.Graphics;
            DrawUtil.InitGraphics(graphics);
            graphics.ScaleTransform(_scale, _scale);
            var bottom = (header
                ? group.Keys.Count == 0 || (_collapsed.Contains(group.Id) && _foldGroup != group)
                : group.Keys.LastOrDefault() == key);
            var card = new RectangleF(.5f, header ? .5f : -12, ListWidth / _scale - 1,
                row.Height / _scale + (header ? -.5f : 12) + (bottom ? -.5f : 12));
            graphics.Clear(_pal.Panel);
            DrawUtil.FillRound(graphics, card, 10, row.BackColor);
            DrawUtil.DrawRound(graphics, card, 10, _pal.LineStrong);
            if (!header)
            {
                using var divider = new Pen(_pal.Line);
                graphics.DrawLine(divider, 1, .5f, card.Right, .5f);
            }
        };

        UiLabel LabelAt(string title, int left, int width, int yPos, int height, bool bold = false, float size = 14)
        {
            var label = MakeLabel(title, size);
            label.Click += (_, __) =>
            {
                if (label.Cursor == Cursors.Default) StageEdit();
            };
            label.Kind = UiLabel.Tone.Text;
            label.Bold = bold;
            label.SetBounds(Pixels(left), Pixels(yPos), Pixels(width), Pixels(height));
            row.Controls.Add(label);
            return label;
        }

        void ActionLabel(string title, int left, int width, Action action, UiLabel.Tone tone,
            bool plus = false, bool bell = false, bool editIcon = false, bool deleteIcon = false)
        {
            var label = LabelAt(title, left, width, (rowHeight - 32) / 2, 32, plus, plus ? 14 : 12);
            label.EditIcon = editIcon;
            label.DeleteIcon = deleteIcon;
            if (editIcon || deleteIcon || bell)
            {
                label.AccessibleName = bell ? "余额提醒" : title;
                _tip.SetToolTip(label, label.AccessibleName);
            }

            label.Cursor = Cursors.Hand;
            label.Kind = tone;
            label.ShowPlus = plus;
            label.ShowBell = bell;
            label.Align = StringAlignment.Center;
            label.Hoverable = true;
            label.Click += (_, __) => action();
        }

        var caption = LabelAt("", 406, 145, rowHeight / 2 - 19, 39);
        caption.PaintText = graphics =>
        {
            var preview = threshold;
            if (_editGroup == group && _editKey == key && _limit != null)
                preview = decimal.TryParse(_limit.Value, out var entered) && entered >= 0 ? entered : null;
            UiIcons.DrawQuota(graphics, new RectangleF(0, 29, 145, 5), usage, preview, _pal);
            if (!usage.HasData)
            {
                RowText(graphics, "暂无额度数据", 0, 0, 145, 23, 13, _pal.Muted);
                return;
            }

            var amount = "¥" + usage.Remain.ToString("0.00");
            var total = " / " + usage.Total.ToString("0.##");
            var compact = amount.Length + total.Length > 15;
            var width = RowText(graphics, amount, 0, 0, 103, 23, compact ? 12 : 13, low ? _pal.Orange : _pal.Text,
                true);
            if (width < 101) RowText(graphics, total, width, 0, 106 - width, 23, 11, _pal.Muted);
            RowText(graphics, usage.Pct + "%", 106, 0, 39, 23, 12, _pal.Muted, false, StringAlignment.Far);
        };
        _tip.SetToolTip(caption,
            usage.HasData ? $"¥{usage.Remain:0.00} / {usage.Total:0.##} · {usage.Pct}% · {usage.TodayText}" : "暂无额度数据");
        var editing = attach && _editGroup == group && _editKey == key;
        var alert = editing && _editingAlert;
        if (alert)
        {
            LabelAt("≤ ¥", 559, 25, (rowHeight - 26) / 2, 26, size: 12);
            _limit = AddField(row, "提醒金额", 585, 62, 26, threshold?.ToString("0.##") ?? "");
            _limit.ValueChanged += (_, __) => caption.Invalidate();
            ActionLabel("预览提醒", 650, 82, PreviewAlert, UiLabel.Tone.Green);
            if (threshold.HasValue)
                ActionLabel("关闭提醒", 744, 34, () =>
                {
                    _limit.Value = "";
                    StageEdit();
                }, UiLabel.Tone.Red, deleteIcon: true);
        }
        else if (!_adding || !editing)
        {
            var tone = low ? UiLabel.Tone.Orange : UiLabel.Tone.Muted;
            if (!low && threshold.HasValue) tone = UiLabel.Tone.Green;
            ActionLabel(threshold.HasValue ? "¥" + threshold.Value.ToString("0.##") : "", 561, 82,
                () => BeginEdit(group, key, alert: true), tone, bell: true);
        }

        if (editing && !alert)
        {
            AddEditor(row, group, key);
            if (header && !_adding)
                ActionLabel("删除分组", 744, 34, () => Remove(group, null), UiLabel.Tone.Red, deleteIcon: true);
            return row;
        }

        if (!alert) ActionLabel("编辑", 653, 34, () => BeginEdit(group, key), UiLabel.Tone.Muted, editIcon: true);
        if (header)
        {
            var fold = LabelAt("", 13, 383, (rowHeight - 48) / 2, 48);
            fold.Hoverable = true;
            fold.Cursor = Cursors.Hand;
            fold.AccessibleName = group.Name;
            fold.Click += (_, __) => ToggleGroup(group);
            fold.PaintText = graphics =>
            {
                var progress = group == _foldGroup && _strip != null ? _strip.Progress :
                    _collapsed.Contains(group.Id) ? 0 : 1;
                DrawChevron(graphics, 11, 24, 90 * (progress - 1), _pal.Muted);
                using var pen = new Pen(_pal.Green, 1.4f) { LineJoin = LineJoin.Round };
                graphics.DrawPolygon(pen, new[]
                {
                    new Point(31, 18), new Point(37, 18), new Point(40, 20),
                    new Point(47, 20), new Point(47, 30), new Point(31, 30)
                });
                RowText(graphics, group.Name, 58, 2, 318, 23, 13, _pal.Text, true);
                RowText(graphics, group.BaseUrl, 58, 25, 318, 21, 12, _pal.Muted);
            };
            if (alert) return row;
            ActionLabel("添加密钥", 691, 90, () =>
            {
                if (!FinishEdit()) return;
                var added = new KeyConfig { Id = Storage.NewId(), Name = "新密钥" };
                group.Keys.Add(added);
                BeginEdit(group, added, true);
            }, UiLabel.Tone.Green, plus: true);
        }
        else
        {
            var entry = key!;
            var handle = LabelAt("⠿", 10, 29, 4, rowHeight - 8, false, 18);
            handle.Cursor = Cursors.SizeNS;
            AttachDrag(handle, row, group, entry);
            var current = entry.Id == _draft.Settings.IconKeyId;
            var name = LabelAt(entry.Name, 48, 156, 4, rowHeight - 8, current, 13);
            if (current)
            {
                name.PaintText = graphics =>
                {
                    var nameWidth = RowText(graphics, entry.Name, 0, 0, 108, 46, 13, _pal.Text, true);
                    var badge = new RectangleF(nameWidth + 6, 13, 38, 20);
                    DrawUtil.FillRound(graphics, badge, 5, Color.FromArgb(32, _pal.Green));
                    RowText(graphics, "当前", badge.X, badge.Y, badge.Width, 20, 12, _pal.Green, false,
                        StringAlignment.Center);
                };
            }

            ActionLabel(Storage.MaskSecret(entry.Secret), 214, 182, () =>
            {
                StageEdit();
                if (entry.Secret.Length == 0) return;
                try
                {
                    Clipboard.SetText(entry.Secret);
                    ShowFooterToast("已复制完整密钥");
                }
                catch (ExternalException)
                {
                    ShowFooterError("剪贴板被占用，请重试");
                }
            }, UiLabel.Tone.Muted);
            if (!alert) ActionLabel("删除密钥", 744, 34, () => Remove(group, entry), UiLabel.Tone.Red, deleteIcon: true);
        }

        return row;
    }

    private void AttachDrag(Control handle, Panel row, GroupConfig group, KeyConfig key)
    {
        var target = -1;
        Panel? marker = null;

        void ClearMarker()
        {
            marker?.Dispose();
            marker = null;
        }

        handle.MouseDown += (_, args) =>
        {
            if (args.Button != MouseButtons.Left) return;
            StageEdit();
            if (_editGroup != null || handle.IsDisposed) return;
            target = group.Keys.IndexOf(key);
            handle.Capture = true;
            row.BackColor = _pal.PanelActive;
        };
        handle.MouseMove += (_, args) =>
        {
            if (target < 0) return;
            var point = _rows.PointToClient(handle.PointToScreen(args.Location));
            var scroll = -_viewport.AutoScrollPosition.Y;
            var visibleY = point.Y - scroll;
            if (visibleY < 16 || visibleY > _viewport.Height - 16)
                _viewport.AutoScrollPosition = new Point(0, Math.Max(0, scroll + (visibleY < 16 ? -16 : 16)));
            var delta = (int)Math.Round((point.Y - row.Top - row.Height / 2.0) / row.Height);
            target = MathCompat.Clamp(group.Keys.IndexOf(key) + delta, 0, group.Keys.Count - 1);
            ClearMarker();
            if (delta != 0)
            {
                var targetTop = row.Top + (target - group.Keys.IndexOf(key)) * row.Height;
                marker = new Panel
                {
                    BackColor = _pal.Green,
                    Bounds = new Rectangle(0, targetTop + (delta > 0 ? row.Height - 2 : 0), ListWidth, 2)
                };
                _rows.Controls.Add(marker);
                marker.BringToFront();
            }

            ShowFooterToast("移动到「" + group.Name + "」第 " + (target + 1) + " 位");
        };
        handle.MouseUp += (_, __) =>
        {
            if (target < 0) return;
            var index = group.Keys.IndexOf(key);
            if (index != target)
            {
                group.Keys.RemoveAt(index);
                group.Keys.Insert(target, key);
                _dirty = true;
            }

            target = -1;
            ClearMarker();
            RebuildRows();
        };
    }

    private void Remove(GroupConfig group, KeyConfig? key)
    {
        if (MessageBox.Show(this, "确认删除「" + (key?.Name ?? group.Name) + "」" + (key == null ? "及组内所有密钥" : "") + "？",
                "删除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        if (_editGroup == group && (key == null || key == _editKey)) _editGroup = null;
        else if (!FinishEdit()) return;
        if (key == null) _draft.Groups.Remove(group);
        else group.Keys.Remove(key);
        _dirty = true;
        RebuildRows();
    }

    internal void EditAlert(string groupId, string? keyId)
    {
        var group = _draft.Groups.Find(item => item.Id == groupId);
        if (group == null) return;
        var key = group.Keys.Find(item => item.Id == keyId);
        if (keyId != null && key == null) return;
        BeginEdit(group, key, alert: true);
    }

    private void BeginEdit(GroupConfig group, KeyConfig? key, bool adding = false, bool alert = false)
    {
        if (!FinishEdit()) return;
        _editGroup = group;
        _editKey = key;
        _adding = adding;
        _editingAlert = alert;
        if (key != null) _collapsed.Remove(group.Id);
        RebuildRows(!adding);
        (_limit ?? _name)?.FocusInput();
    }

    private InputBox AddField(Panel row, string title, int left, int width, int height, string value)
    {
        var input = new InputBox { AccessibleName = title, UiScale = _scale, Value = value };
        input.SetBounds(Pixels(left), (row.Height - Pixels(height)) / 2, Pixels(width), Pixels(height));
        row.Controls.Add(input);
        _tip.SetToolTip(input, title);
        return input;
    }

    private void AddEditor(Panel row, GroupConfig group, KeyConfig? key)
    {
        if (key == null)
        {
            _name = AddField(row, "分组名称", 13, 126, 30, group.Name);
            _value = AddField(row, "Base URL", 147, 249, 30, group.BaseUrl);
            return;
        }

        _name = AddField(row, "密钥名称", 48, 156, 30, key.Name);
        _value = AddField(row, "密钥", 214, 182, 30, key.Secret);
        if (key != null)
        {
            _value.PasswordChar = '•';
            _value.EyeVisible = true;
            _value.EyeClicked += (_, __) =>
            {
                var plain = !_value.EyeRevealed;
                _value.PasswordChar = plain ? '\0' : '•';
                _value.EyeRevealed = plain;
                _value.SetMaskPreview(!plain);
            };
            _value.SetMaskPreview(true);
        }
    }

    private void PreviewAlert()
    {
        if (!TryReadLimit(out var limit)) return;
        if (!limit.HasValue)
        {
            ShowFooterError("请先填写提醒金额");
            return;
        }

        ShowFooterError(null);
        ShowFooterToast("提醒预览 · " + (_editKey?.Name ?? _editGroup!.Name) + " 余额不足，提醒金额 ¥" + limit);
    }

    private void StageEdit()
    {
        if (_editGroup != null && FinishEdit()) RebuildRows(true);
    }

    private void CancelEdit()
    {
        if (_adding && _editGroup != null)
        {
            if (_editKey == null) _draft.Groups.Remove(_editGroup);
            else _editGroup.Keys.Remove(_editKey);
        }

        _changedRow = (object?)_editKey ?? _editGroup;
        _editGroup = null;
        ShowFooterError(null);
        RebuildRows(!_adding);
    }

    private bool TryReadLimit(out decimal? limit)
    {
        limit = null;
        if (_limit!.Value.Trim().Length > 0)
        {
            if (!decimal.TryParse(_limit.Value.Trim(), System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.CurrentCulture, out var parsed) || parsed < 0 ||
                parsed > 99999999.99m || decimal.Round(parsed, 2) != parsed)
            {
                ShowFooterError("提醒金额须为非负数，最多两位小数。留空关闭提醒。");
                return false;
            }

            limit = parsed;
        }

        return true;
    }

    private bool FinishEdit()
    {
        if (_editGroup == null) return true;
        if (_editingAlert)
        {
            if (!TryReadLimit(out var limit)) return false;
            if (_editKey != null)
            {
                _dirty |= _editKey.AlertLimit != limit;
                _editKey.AlertLimit = limit;
            }
            else
            {
                _dirty |= _editGroup.AlertLimit != limit;
                _editGroup.AlertLimit = limit;
            }
        }
        else
        {
            var name = _name!.Value.Trim();
            var value = _value!.Value.Trim();
            if (name.Length == 0 || value.Length == 0)
            {
                ShowFooterError(_editKey == null ? "请填写分组名称和 Base URL" : "请填写密钥名称和密钥");
                return false;
            }

            if (_editKey != null)
            {
                _dirty |= _adding || _editKey.Name != name || _editKey.Secret != value;
                _editKey.Name = name;
                _editKey.Secret = value;
            }
            else
            {
                _dirty |= _adding || _editGroup.Name != name || _editGroup.BaseUrl != value;
                _editGroup.Name = name;
                _editGroup.BaseUrl = value;
            }
        }

        _changedRow = (object?)_editKey ?? _editGroup;
        _editGroup = null;
        ShowFooterError(null);
        return true;
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        if (!_saved && (_dirty || _editGroup != null) && args.CloseReason == CloseReason.UserClosing &&
            MessageBox.Show(this, "放弃尚未保存的修改？", "设置", MessageBoxButtons.YesNo, MessageBoxIcon.Question) !=
            DialogResult.Yes)
            args.Cancel = true;
        base.OnFormClosing(args);
    }

    private void BuildFooter()
    {
        _footHint.FontSize = 13f;
        const int saveW = 88;
        const int cancelW = 88;
        const int btnGap = 8;
        var cancelX = WinW - BodyPadX - saveW - btnGap - cancelW;
        _footHint.SetBounds(BodyPadX, FooterTop + (FooterH - 24) / 2, cancelX - btnGap - BodyPadX, 24);
        _btnCancel.SetBounds(cancelX, FooterTop + (FooterH - RowH) / 2, cancelW, RowH);
        _btnSave.SetBounds(WinW - BodyPadX - saveW, FooterTop + (FooterH - RowH) / 2, saveW, RowH);
        _btnCancel.Click += (_, __) => Close();
        _btnSave.Click += (_, __) => Save();

        Controls.AddRange(new Control[] { _footHint, _btnCancel, _btnSave });
    }

    private static UiLabel MakeLabel(string text, float fontSize = 14f)
    {
        return new UiLabel { Text = text, FontSize = fontSize };
    }

    /// <summary>等宽字体（对齐原型 .mono：Consolas）</summary>
    private static Font MonoFont(float sizePx, FontStyle style = FontStyle.Regular) =>
        new("Consolas", sizePx, style, GraphicsUnit.Pixel);

    // ---------- 主题 ----------
    private void ApplyPaletteTree(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is ThemedControl scaled) scaled.UiScale = _scale;
            if (child is IThemed themed) themed.ApplyPalette(_pal);
            ApplyPaletteTree(child);
        }
    }

    private void DrawTitleBar(Graphics g)
    {
        const float ringLeft = 16f;
        const float ringSize = 20f;
        UiIcons.DrawBrand(g, ringLeft, (TitleH - ringSize) / 2, ringSize);
        using var font = DrawUtil.Font(18f, FontStyle.Bold);
        using var brush = new SolidBrush(_pal.Text);
        using var sf = DrawUtil.Typo();
        sf.LineAlignment = StringAlignment.Center;
        // 圆环宽 20 + 间距 9；+2 补偿字形左留白，使标题墨迹与原型对齐
        g.DrawString(WindowTitle, font, brush, new RectangleF(ringLeft + ringSize + 11f, 0, 320, TitleH), sf);
    }

    private void RefreshFooterHint()
    {
        var hasError = !string.IsNullOrEmpty(_errorText);
        var hasToast = !string.IsNullOrEmpty(_toastText);
        if (hasError)
        {
            _footHint.Text = _errorText!;
            _footHint.Kind = UiLabel.Tone.Red;
        }
        else if (hasToast)
        {
            _footHint.Text = _toastText!;
            _footHint.Kind = UiLabel.Tone.Green;
        }
        else
        {
            _footHint.Text = FooterHintText;
            _footHint.Kind = UiLabel.Tone.Muted;
        }

        _footHint.ApplyPalette(_pal);
        _tip.SetToolTip(_footHint, hasError ? _errorText : "");
    }

    private void ShowFooterError(string? error)
    {
        _errorText = error;
        if (!string.IsNullOrEmpty(error))
        {
            _toastText = null;
            _toastTimer.Stop();
        }

        RefreshFooterHint();
    }

    private void ShowFooterToast(string message)
    {
        _errorText = null;
        _toastText = message;
        _toastTimer.Stop();
        _toastTimer.Start();
        RefreshFooterHint();
    }

    private void UpdateRoundRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        var old = Region;
        Region = WindowCorners.BuildCornerRegion(Width, Height, 12f, _scale);
        old?.Dispose();
    }

    private static int ThemeIndex(string? theme)
    {
        var normalized = Palette.NormalizeTheme(theme);
        if (normalized == Palette.ThemeLight) return 1;
        if (normalized == Palette.ThemeDark) return 2;
        return 0;
    }

    /// <summary>托盘图标分段按钮的 16px 预览图标：应用图标取嵌入资源，环形百分比复用托盘同款画法</summary>
    private static Bitmap?[] BuildTrayIconSegIcons()
    {
        var sample = new ActionState(IconKind.Ok, "63", 63, 63, 315.6, "ok");
        return new[] { IconPainter.GetAppIconBitmap(16), IconPainter.DrawRingBitmap(sample, 16) };
    }

    private List<string> ValidateDraft()
    {
        var errors = new List<string>();
        foreach (var g in _draft.Groups)
        {
            var gname = g.Name.Trim();
            if (gname.Length == 0) errors.Add("分组名不能为空");
            var url = g.BaseUrl.Trim();
            var label = gname.Length > 0 ? gname : "未命名";
            if (!Regex.IsMatch(url, "^https?://", RegexOptions.IgnoreCase))
                errors.Add("分组「" + label + "」的 Base URL 需以 http:// 或 https:// 开头");
            else if (!Uri.TryCreate(url, UriKind.Absolute, out _))
                errors.Add("分组「" + label + "」的 Base URL 不合法");
            foreach (var k in g.Keys)
            {
                if (string.IsNullOrWhiteSpace(k.Name)) errors.Add("分组「" + label + "」下有密钥缺少名称");
                if (string.IsNullOrWhiteSpace(k.Secret))
                    errors.Add("分组「" + label + "」的密钥「" + (string.IsNullOrWhiteSpace(k.Name) ? "未命名" : k.Name.Trim()) +
                               "」缺少 secret");
            }
        }

        return errors;
    }

    private void Save()
    {
        if (!FinishEdit()) return;
        RebuildRows();
        var errors = ValidateDraft();
        if (errors.Count > 0)
        {
            ShowFooterError(string.Join("；", errors));
            return;
        }

        ShowFooterError(null);

        var ivIdx = _intervalSelect.SelectedIndex;
        if (ivIdx >= 0 && ivIdx < Storage.Intervals.Length) _draft.Settings.IntervalMin = Storage.Intervals[ivIdx];
        _draft.Settings.WidgetPct = _widgetPct.Checked;
        _draft.Settings.WidgetToday = _widgetToday.Checked;
        _draft.Settings.WidgetCurve = _widgetCurve.Checked;

        foreach (var g in _draft.Groups)
        {
            g.Name = g.Name.Trim();
            g.BaseUrl = g.BaseUrl.Trim();
            foreach (var k in g.Keys)
            {
                k.Name = k.Name.Trim();
                k.Secret = k.Secret.Trim();
            }
        }

        var allKeys = _draft.Groups.SelectMany(g => g.Keys).ToList();
        var ids = allKeys.Select(k => k.Id).ToHashSet();
        if (string.IsNullOrEmpty(_draft.Settings.IconKeyId) || !ids.Contains(_draft.Settings.IconKeyId!))
            _draft.Settings.IconKeyId = allKeys.Count > 0 ? allKeys[0].Id : null;

        var changeStartup = _initialAutoStart != _autoStartToggle.Checked;
        if (changeStartup && !Startup.SetEnabled(_autoStartToggle.Checked, out var error))
        {
            ShowFooterError(error ?? "开机自启设置失败");
            return;
        }

        AppState saved;
        try
        {
            saved = Storage.Update(latest =>
            {
                latest.Groups = _draft.Groups;
                latest.Settings = _draft.Settings;
                Storage.PruneOrphans(latest);
            });
        }
        catch (Exception ex)
        {
            var message = "保存失败：" + ex.Message;
            if (changeStartup && !Startup.SetEnabled(_initialAutoStart, out var rollbackError))
                message += "，恢复开机自启失败：" + rollbackError;
            ShowFooterError(message);
            return;
        }

        _saved = true;
        _onSaved(saved);
        Close();
    }

    // ---------- 自绘控件通用工具 ----------
    private static Color ParentBg(Control control, Color fallback)
    {
        var bg = control.Parent?.BackColor ?? fallback;
        return bg.A == 255 ? bg : fallback;
    }

    // ---------- 嵌套控件 / 类型 ----------
    /// <summary>跟随主题配色刷新的自绘控件约定</summary>
    private interface IThemed
    {
        void ApplyPalette(Palette pal);
    }

    /// <summary>自绘控件基类：统一双缓冲、透明背景支持与主题字段</summary>
    private abstract class ThemedControl : Control, IThemed
    {
        protected Palette Pal = Palette.Dark;
        internal float UiScale = 1f;
        protected float LogicalWidth => Width / UiScale;
        protected float LogicalHeight => Height / UiScale;
        protected int Pixels(int value) => (int)Math.Round(value * UiScale);

        protected void BeginPaint(Graphics graphics)
        {
            DrawUtil.InitGraphics(graphics);
            graphics.ScaleTransform(UiScale, UiScale);
        }

        protected ThemedControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                                             | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                                             | ControlStyles.SupportsTransparentBackColor, true);
            DoubleBuffered = true;
            TabStop = false;
            BackColor = Color.Transparent;
        }

        public virtual void ApplyPalette(Palette pal)
        {
            Pal = pal;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // 背景统一在 OnPaint 中按父容器底色清空，避免透明 BackColor 产生黑块
        }
    }

    private sealed class FoldStrip : ThemedControl
    {
        internal readonly Bitmap Image;
        internal float Progress;

        internal FoldStrip(int width, int height)
        {
            Image = new Bitmap(width, height);
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            args.Graphics.DrawImageUnscaled(Image, 0, 0);
            using var veil = new SolidBrush(Color.FromArgb((int)(255 * (1 - Progress)), Pal.Panel));
            args.Graphics.FillRectangle(veil, ClientRectangle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Image.Dispose();
            base.Dispose(disposing);
        }
    }

    private static float RowText(Graphics graphics, string text, float x, float y, float width, float height,
        float size, Color color, bool bold = false, StringAlignment alignment = StringAlignment.Near)
    {
        using var font = DrawUtil.Font(size, bold ? FontStyle.Bold : FontStyle.Regular);
        using var brush = new SolidBrush(color);
        using var format = DrawUtil.Typo(alignment);
        format.LineAlignment = StringAlignment.Center;
        format.Trimming = StringTrimming.EllipsisCharacter;
        graphics.DrawString(text, font, brush, new RectangleF(x, y, width, height), format);
        return Math.Min(width, graphics.MeasureString(text, font, PointF.Empty, format).Width);
    }

    private static void DrawChevron(Graphics graphics, float left, float top, float angle, Color color)
    {
        var state = graphics.Save();
        graphics.TranslateTransform(left, top);
        graphics.RotateTransform(angle);
        using var pen = new Pen(color, 1.6f)
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        graphics.DrawLines(pen, new[] { new PointF(-5, -2.5f), new PointF(0, 2.5f), new PointF(5, -2.5f) });
        graphics.Restore(state);
    }

    /// <summary>自绘静态文本（标签 / 提示 / 底栏提示）</summary>
    private sealed class UiLabel : ThemedControl
    {
        public enum Tone
        {
            Muted,
            Text,
            Red,
            Green,
            Orange
        }

        public Tone Kind = Tone.Muted;
        public float FontSize = 14f;
        public bool Bold;
        public bool Ellipsis = true;
        public StringAlignment Align = StringAlignment.Near;
        public bool ShowPlus, ShowBell, Hoverable;
        internal Action<Graphics>? PaintText;
        internal bool EditIcon, DeleteIcon;
        private bool _hovered;

        protected override void OnMouseEnter(EventArgs args)
        {
            base.OnMouseEnter(args);
            if (!Hoverable) return;
            _hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs args)
        {
            base.OnMouseLeave(args);
            _hovered = false;
            if (Hoverable) Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            BeginPaint(g);
            g.Clear(ParentBg(this, Pal.Panel));
            if (_hovered)
                DrawUtil.FillRound(g, new RectangleF(1, 1, LogicalWidth - 2, LogicalHeight - 2), 6, Pal.PanelActive);
            if (PaintText != null)
            {
                PaintText(g);
                return;
            }

            if (EditIcon || DeleteIcon)
            {
                using var pen = new Pen(DeleteIcon ? Pal.Red : Pal.Muted, 1.5f)
                    { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                if (EditIcon)
                {
                    g.DrawPolygon(pen, new[]
                    {
                        new Point(10, 23), new Point(11, 19), new Point(21, 9),
                        new Point(24, 12), new Point(14, 22)
                    });
                    g.DrawLine(pen, 19, 11, 22, 14);
                }
                else
                {
                    g.DrawLine(pen, 10, 11, 24, 11);
                    g.DrawLine(pen, 15, 9, 19, 9);
                    g.DrawLines(pen,
                        new[] { new Point(12, 11), new Point(13, 23), new Point(21, 23), new Point(22, 11) });
                    g.DrawLine(pen, 16, 14, 16, 20);
                    g.DrawLine(pen, 18, 14, 18, 20);
                }

                return;
            }

            using var font = DrawUtil.Font(FontSize, Bold ? FontStyle.Bold : FontStyle.Regular);
            var fore = Kind switch
            {
                Tone.Text => Pal.Text,
                Tone.Red => Pal.Red,
                Tone.Green => Pal.Green,
                Tone.Orange => Pal.Orange,
                _ => Pal.Muted,
            };
            using var brush = new SolidBrush(fore);
            using var sf = DrawUtil.Typo(Align);
            sf.LineAlignment = StringAlignment.Center;
            if (Ellipsis)
            {
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
            }

            if (ShowPlus) UiIcons.DrawPlus(g, 13, LogicalHeight / 2f, fore);
            if (ShowBell)
            {
                var center = LogicalWidth / 2;
                if (Text.Length > 0)
                    center = Align == StringAlignment.Center
                        ? Math.Max(10, center - g.MeasureString(Text, font, PointF.Empty, sf).Width / 2 - 2)
                        : 10;
                UiIcons.DrawBell(g, center, LogicalHeight / 2f, fore);
            }

            var inset = ShowPlus ? 20 : ShowBell ? 23 : 0;
            g.DrawString(Text, font, brush, new RectangleF(inset, 0, LogicalWidth - inset, LogicalHeight), sf);
        }
    }

    /// <summary>自绘按钮（普通 / 主按钮 / 危险 / 关闭）</summary>
    private sealed class FlatButton : ThemedControl
    {
        public enum ButtonKind
        {
            Normal,
            Primary,
            Danger,
            Close,
            Copy
        }

        public ButtonKind Kind = ButtonKind.Normal;

        /// <summary>小号按钮（原型 .set-btn.sm：高 28 / 圆角 5 / 12.5px 文字）</summary>
        private bool _hover;

        public FlatButton()
        {
            Cursor = Cursors.Hand;
        }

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

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            BeginPaint(g);
            g.Clear(ParentBg(this, Pal.Panel));

            var back = Color.Transparent;
            var border = Color.Transparent;
            var fore = Pal.Text;
            var bold = false;
            var fontSize = 15f;
            switch (Kind)
            {
                case ButtonKind.Primary:
                    back = Pal.Green;
                    border = Pal.Green;
                    fore = Color.FromArgb(10, 37, 29);
                    bold = true;
                    break;
                case ButtonKind.Danger:
                    back = _hover ? Color.FromArgb(31, Pal.Red) : Pal.Panel2;
                    border = Pal.Line;
                    fore = Pal.Red;
                    break;
                case ButtonKind.Close:
                    back = _hover ? Color.FromArgb(61, Pal.Red) : Color.Transparent;
                    border = Color.Transparent;
                    fore = _hover ? Color.White : Pal.Muted;
                    fontSize = 15f;
                    break;
                case ButtonKind.Copy:
                    back = _hover ? Color.FromArgb(28, Pal.Green) : Pal.Panel2;
                    border = Pal.Green;
                    fore = Pal.Green;
                    break;
                default:
                    back = _hover ? Pal.PanelActive : Pal.Panel2;
                    border = Pal.Line;
                    fore = Pal.Text;
                    break;
            }

            if (!Enabled) fore = Color.FromArgb(110, fore);
            const float radius = 6f;

            var rect = new RectangleF(0.5f, 0.5f, LogicalWidth - 1, LogicalHeight - 1);
            if (back.A > 0) DrawUtil.FillRound(g, rect, radius, back);
            if (Kind == ButtonKind.Primary && _hover && Enabled)
                DrawUtil.FillRound(g, rect, radius, Color.FromArgb(24, Color.White));
            if (border.A > 0) DrawUtil.DrawRound(g, rect, radius, border, 1f);

            if (Kind == ButtonKind.Close)
            {
                UiIcons.DrawClose(g, LogicalWidth / 2f, LogicalHeight / 2f, 18, fore);
                return;
            }

            using var font = DrawUtil.Font(fontSize, bold ? FontStyle.Bold : FontStyle.Regular);
            using var brush = new SolidBrush(fore);
            using var sf = new StringFormat
                { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(Text, font, brush, new RectangleF(0, 0, LogicalWidth, LogicalHeight), sf);
        }
    }

    private sealed class SelectBox : ThemedControl
    {
        public event Action<int>? SelectedIndexChanged;
        public string Placeholder = "";

        private readonly ToolStripDropDown _menu = new()
        {
            AutoSize = false, Padding = new Padding(5), LayoutStyle = ToolStripLayoutStyle.Flow,
            CanOverflow = false, DropShadowEnabled = true,
        };

        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
        private readonly Stopwatch _clock = new();
        private float _angle;
        private float _startAngle;
        private bool _hover;
        private bool _closingOnClick;
        public int SelectedIndex { get; private set; } = -1;

        public SelectBox()
        {
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleName = "采样间隔";
            var layout = (FlowLayoutSettings)_menu.LayoutSettings;
            layout.FlowDirection = FlowDirection.TopDown;
            layout.WrapContents = false;
            _menu.Renderer = new IntervalRenderer(this);
            _menu.Opened += (_, __) => AnimateArrow();
            _menu.Closing += (_, args) => _closingOnClick =
                args.CloseReason == ToolStripDropDownCloseReason.AppClicked &&
                ClientRectangle.Contains(PointToClient(MousePosition));
            _menu.Closed += (_, __) => AnimateArrow();
            _timer.Tick += (_, __) =>
            {
                var elapsed = Math.Min(1, (float)_clock.Elapsed.TotalMilliseconds / 150);
                _angle = _startAngle + ((_menu.Visible ? 180 : 0) - _startAngle) * elapsed * (2 - elapsed);
                if (_menu.Visible) _menu.Opacity = 1 - .55 * (1 - elapsed) * (1 - elapsed);
                Invalidate();
                if (elapsed >= 1) _timer.Stop();
            };
        }

        private void AnimateArrow()
        {
            if (!SystemInformation.IsMenuAnimationEnabled)
            {
                _angle = _menu.Visible ? 180 : 0;
                Invalidate();
                return;
            }

            _startAngle = _angle;
            _clock.Restart();
            _timer.Start();
            Invalidate();
        }

        public void SetItems(IReadOnlyList<string> items, int selected)
        {
            SelectedIndex = selected;
            for (var index = 0; index < items.Count; index++)
            {
                var value = index;
                var item = new ToolStripButton(items[index])
                {
                    DisplayStyle = ToolStripItemDisplayStyle.Text, AutoSize = false,
                    Size = new Size(Width - Pixels(10), Pixels(32)),
                    Margin = Padding.Empty, AutoToolTip = false,
                };
                item.Click += (_, __) =>
                {
                    _menu.Close();
                    if (SelectedIndex == value) return;
                    SelectedIndex = value;
                    Invalidate();
                    SelectedIndexChanged?.Invoke(value);
                };
                _menu.Items.Add(item);
            }

            LayoutMenu();
        }

        internal void LayoutMenu()
        {
            if (_menu.Items.Count == 0) return;
            var pad = Pixels(5);
            _menu.Padding = new Padding(pad);
            _menu.Size = new Size(Width, _menu.Items.Count * Pixels(32) + pad * 2);
            foreach (ToolStripItem item in _menu.Items) item.Size = new Size(Width - pad * 2, Pixels(32));
            using var path = DrawUtil.RoundRect(new RectangleF(0, 0, Width, _menu.Height), Pixels(10));
            var old = _menu.Region;
            _menu.Region = new Region(path);
            old?.Dispose();
        }

        protected override void OnMouseEnter(EventArgs args)
        {
            base.OnMouseEnter(args);
            _hover = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs args)
        {
            base.OnMouseLeave(args);
            _hover = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs args)
        {
            base.OnMouseDown(args);
            if (args.Button != MouseButtons.Left) return;
            if (!_closingOnClick) ShowMenu();
            _closingOnClick = false;
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData is not (Keys.Down or Keys.Enter or Keys.Space or Keys.F4))
                return base.ProcessCmdKey(ref message, keyData);
            ShowMenu();
            _menu.Items[SelectedIndex].Select();
            return true;
        }

        internal bool CloseMenu()
        {
            if (!_menu.Visible) return false;
            _menu.Close(ToolStripDropDownCloseReason.Keyboard);
            return true;
        }

        private void ShowMenu()
        {
            _menu.BackColor = Pal.Panel;
            _menu.Opacity = SystemInformation.IsMenuAnimationEnabled ? .45 : 1;
            LayoutMenu();
            var work = Screen.FromControl(this).WorkingArea;
            var point = PointToScreen(new Point(0, Height + Pixels(5)));
            if (point.Y + _menu.Height > work.Bottom)
                point.Y = Math.Max(work.Top, point.Y - Height - Pixels(10) - _menu.Height);
            _menu.Show(point);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _menu.Dispose();
                _timer.Dispose();
            }

            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            var graphics = args.Graphics;
            BeginPaint(graphics);
            graphics.Clear(ParentBg(this, Pal.Panel));
            var bounds = new RectangleF(.5f, .5f, LogicalWidth - 1, LogicalHeight - 1);
            DrawUtil.FillRound(graphics, bounds, 7, _hover ? Pal.Panel2 : Pal.Bg);
            DrawUtil.DrawRound(graphics, bounds, 7, _menu.Visible ? Pal.Green : _hover ? Pal.LineStrong : Pal.Line);
            var label = SelectedIndex < 0 ? Placeholder : _menu.Items[SelectedIndex].Text;
            DrawLabel(graphics, label, Pal.Text, 12, false);
            DrawChevron(graphics, LogicalWidth - 17, LogicalHeight / 2f, _angle, _menu.Visible ? Pal.Green : Pal.Muted);
        }

        private static void DrawLabel(Graphics graphics, string text, Color color, int inset, bool selected)
        {
            using var font = DrawUtil.Font(13f, selected ? FontStyle.Bold : FontStyle.Regular);
            using var brush = new SolidBrush(color);
            using var format = DrawUtil.Typo();
            format.LineAlignment = StringAlignment.Center;
            graphics.DrawString(text, font, brush, new RectangleF(inset, 0, 82, 32), format);
        }

        private sealed class IntervalRenderer : ToolStripRenderer
        {
            private readonly SelectBox _owner;

            internal IntervalRenderer(SelectBox owner) => _owner = owner;

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs args)
            {
                DrawUtil.InitGraphics(args.Graphics);
                var menu = args.ToolStrip;
                DrawUtil.DrawRound(args.Graphics, new RectangleF(.5f, .5f, menu.Width - 1, menu.Height - 1),
                    _owner.Pixels(10),
                    _owner.Pal.LineStrong);
            }

            protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs args)
            {
                var item = args.Item;
                var palette = _owner.Pal;
                var selected = _owner._menu.Items.IndexOf(item) == _owner.SelectedIndex;
                var graphics = args.Graphics;
                var state = graphics.Save();
                _owner.BeginPaint(graphics);
                var bounds = new RectangleF(0, 0, item.Width / _owner.UiScale, item.Height / _owner.UiScale);
                if (selected || item.Selected)
                    DrawUtil.FillRound(graphics, bounds, 6,
                        selected ? Color.FromArgb(32, palette.Green) : palette.PanelActive);
                if (selected) UiIcons.DrawCheck(graphics, bounds.Width - 14, 16, 21, palette.Green);
                DrawLabel(graphics, item.Text, selected ? palette.Green : palette.Text, 8, selected);
                graphics.Restore(state);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs args)
            {
            }
        }
    }

    /// <summary>自绘分段控件（主题：跟随系统 / 浅色 / 深色）</summary>
    private sealed class SegmentedControl : ThemedControl
    {
        public event Action<int>? SelectionChanged;
        public string[] Items = Array.Empty<string>();

        /// <summary>与 Items 对应的可选图标（16px，分段按钮内文字左侧）</summary>
        public Bitmap?[]? Icons;

        private const int Pad = 4; // 1px 边框 + 原型 3px 内边距
        private const int Gap = 2;

        private int _selected = -1;
        private int _hover = -1;

        public SegmentedControl()
        {
            Cursor = Cursors.Hand;
        }

        public int SelectedIndex => _selected;

        public void SetSelected(int index)
        {
            _selected = index >= 0 && index < Items.Length ? index : -1;
            Invalidate();
        }

        private float SegmentWidth =>
            (LogicalWidth - Pad * 2 - Gap * (Items.Length - 1)) / (float)Math.Max(1, Items.Length);

        private int HitTest(Point p)
        {
            if (Items.Length == 0) return -1;
            var point = new PointF(p.X / UiScale, p.Y / UiScale);
            if (point.X < Pad || point.X > LogicalWidth - Pad || point.Y < Pad ||
                point.Y > LogicalHeight - Pad) return -1;
            var segW = SegmentWidth;
            var offset = point.X - Pad;
            var idx = (int)(offset / (segW + Gap));
            if (idx < 0 || idx >= Items.Length) return -1;
            var local = offset - idx * (segW + Gap);
            return local > segW ? -1 : idx;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var idx = HitTest(e.Location);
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

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var idx = HitTest(e.Location);
            if (idx < 0 || idx == _selected) return;
            _selected = idx;
            Invalidate();
            SelectionChanged?.Invoke(idx);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Icons != null)
            {
                foreach (var icon in Icons) icon?.Dispose();
                Icons = null;
            }

            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            BeginPaint(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var outer = new RectangleF(0.5f, 0.5f, LogicalWidth - 1, LogicalHeight - 1);
            // 原型 .set-seg 底色为卡片色（card），不是窗口底色
            DrawUtil.FillRound(g, outer, 8, Pal.Bg);
            DrawUtil.DrawRound(g, outer, 8, Pal.Line, 1f);
            if (Items.Length == 0) return;

            var segW = SegmentWidth;
            for (var i = 0; i < Items.Length; i++)
            {
                var x = Pad + i * (segW + Gap);
                var r = new RectangleF(x, Pad, segW, LogicalHeight - Pad * 2);
                if (i == _selected) DrawUtil.FillRound(g, r, 6, Pal.PanelActive);
                else if (i == _hover) DrawUtil.FillRound(g, r, 6, Color.FromArgb(16, Pal.Text));
                var selected = i == _selected;
                using var font = DrawUtil.Font(14f, selected ? FontStyle.Bold : FontStyle.Regular);
                using var brush = new SolidBrush(selected ? Pal.Text : Pal.Muted);
                var icon = Icons != null && i < Icons.Length ? Icons[i] : null;
                if (icon == null)
                {
                    using var sf = new StringFormat
                        { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(Items[i], font, brush, r, sf);
                    continue;
                }

                // 图标 16px + 间距 5px 与文字整体居中（对应原型 .set-seg button gap 5px）
                const float iconSize = 16f;
                const float iconGap = 5f;
                using var typo = DrawUtil.Typo();
                var textW = g.MeasureString(Items[i], font, new PointF(0, 0), typo).Width;
                var contentW = iconSize + iconGap + textW;
                var startX = r.X + Math.Max(0f, (r.Width - contentW) / 2f);
                var iconRect = new RectangleF(startX, r.Y + (r.Height - iconSize) / 2f, iconSize, iconSize);
                using (var clip = DrawUtil.RoundRect(iconRect, 3f))
                {
                    var state = g.Save();
                    g.SetClip(clip, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(icon, iconRect);
                    g.Restore(state);
                }

                typo.LineAlignment = StringAlignment.Center;
                var textRect = new RectangleF(startX + iconSize + iconGap, r.Y,
                    Math.Max(1f, r.Right - (startX + iconSize + iconGap)), r.Height);
                g.DrawString(Items[i], font, brush, textRect, typo);
            }
        }
    }

    private sealed class CheckChip : ThemedControl
    {
        public event EventHandler? CheckedChanged;
        public bool Checked;

        private bool _hover;

        public CheckChip()
        {
            Cursor = Cursors.Hand;
        }

        public void SetChecked(bool value)
        {
            Checked = value;
            Invalidate();
        }

        public void Toggle()
        {
            Checked = !Checked;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }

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

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            Toggle();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            BeginPaint(g);
            g.Clear(ParentBg(this, Pal.Panel));
            using var font = DrawUtil.Font(14f);
            var box = new RectangleF(.5f, (LogicalHeight - 16f) / 2f, 16f, 16f);
            if (Checked)
            {
                DrawUtil.FillRound(g, box, 4f, Pal.Green);
                var ink = Pal == Palette.Light ? Color.White : Color.FromArgb(16, 45, 35);
                UiIcons.DrawCheck(g, 8.5f, LogicalHeight / 2, 18, ink);
            }
            else
            {
                DrawUtil.DrawRound(g, box, 4f, Pal.LineStrong, 1f);
            }

            using var brush = new SolidBrush(_hover ? Pal.Green : Pal.Text);
            using var sf = DrawUtil.Typo();
            sf.LineAlignment = StringAlignment.Center;
            g.DrawString(Text, font, brush, new RectangleF(23, 0, LogicalWidth - 23, LogicalHeight), sf);
        }
    }

    /// <summary>自绘开关（开机自启）</summary>
    private sealed class ToggleSwitch : ThemedControl
    {
        public event EventHandler? CheckedChanged;
        public bool Checked;

        private bool _hover;

        public ToggleSwitch()
        {
            Cursor = Cursors.Hand;
        }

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

        public void Toggle()
        {
            if (!Enabled) return;
            Checked = !Checked;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            Toggle();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            BeginPaint(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var track = new RectangleF(0.5f, 0.5f, LogicalWidth - 1, LogicalHeight - 1);
            DrawUtil.FillRound(g, track, LogicalHeight / 2f, Checked ? Pal.Green : Pal.LineStrong);
            if (_hover) DrawUtil.FillRound(g, track, LogicalHeight / 2f, Color.FromArgb(20, Color.White));
            const float knobSize = 15f;
            var knobX = Checked ? LogicalWidth - 2.5f - knobSize : 2.5f;
            var knobY = (LogicalHeight - knobSize) / 2f;
            using var knob = new SolidBrush(Color.White);
            g.FillEllipse(knob, knobX, knobY, knobSize, knobSize);
        }
    }

    /// <summary>
    /// 圆角自绘输入框容器：内嵌原生 TextBox（BorderStyle=None），
    /// 负责圆角背景 / 焦点边框 / 主题配色同步。
    /// </summary>
    private sealed class InputBox : ThemedControl
    {
        public event EventHandler? ValueChanged;

        /// <summary>点击内嵌眼睛按钮（明文 / 掩码切换）</summary>
        public event EventHandler? EyeClicked;

        private readonly TextBox _box = new();
        private readonly EyeButton _eye = new() { Visible = false };
        private Color _boxBack = Color.White;
        private bool _mono;
        private bool _maskPreview;
        private bool _previewShown;
        private bool _eyeShown;

        public InputBox()
        {
            Cursor = Cursors.IBeam;
            TabStop = false;
            _box.BorderStyle = BorderStyle.None;
            _box.AutoSize = false;
            _box.Multiline = false;
            _box.Font = DrawUtil.Font(13f);
            _box.TextChanged += (_, __) =>
            {
                UpdateMaskOverlay();
                ValueChanged?.Invoke(this, EventArgs.Empty);
            };
            _box.GotFocus += (_, __) =>
            {
                // 清除 TextBox 获得焦点时的默认全选，避免与原型静态态不一致
                _box.Select(_box.TextLength, 0);
                UpdateMaskOverlay();
                Invalidate();
            };
            _box.LostFocus += (_, __) =>
            {
                UpdateMaskOverlay();
                Invalidate();
            };
            _eye.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && _eye.Enabled) EyeClicked?.Invoke(this, EventArgs.Empty);
            };
            Controls.Add(_box);
            Controls.Add(_eye);
            ApplyPalette(Palette.Dark);
        }

        /// <summary>是否在输入框内右侧显示眼睛按钮（原型 .set-eye：28×28，距右 4px 垂直居中）</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool EyeVisible
        {
            get => _eyeShown;
            set
            {
                if (_eyeShown == value) return;
                _eyeShown = value;
                _eye.Visible = value;
                if (value) _eye.BringToFront();
                LayoutBox();
                UpdateMaskOverlay();
                Invalidate();
            }
        }

        /// <summary>眼睛按钮当前是否处于明文状态（显示斜杠 + 高亮色）</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool EyeRevealed
        {
            get => _eye.Revealed;
            set
            {
                if (_eye.Revealed == value) return;
                _eye.Revealed = value;
                _eye.Invalidate();
            }
        }

        /// <summary>使用等宽字体（Base URL / Secret）</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Mono
        {
            get => _mono;
            set
            {
                _mono = value;
                _box.Font = _mono ? MonoFont(13f) : DrawUtil.Font(13f);
                LayoutBox();
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Value
        {
            get => _box.Text;
            set
            {
                if (_box.Text == value) return;
                _box.Text = value;
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public char PasswordChar
        {
            get => _box.PasswordChar;
            set => _box.PasswordChar = value;
        }

        public void FocusInput()
        {
            // 失焦掩码预览会隐藏原生 TextBox，先恢复可见再聚焦，否则 Focus() 无效
            if (!_box.Visible) _box.Visible = true;
            _box.Focus();
            _box.SelectAll();
            UpdateMaskOverlay();
        }

        /// <summary>
        /// 开启/关闭失焦掩码预览：未聚焦且未显示明文时，
        /// 以「前 6 位 + 圆点 + 后 4 位」显示（对齐原型静态态），聚焦后回到可编辑输入框。
        /// </summary>
        public void SetMaskPreview(bool enabled)
        {
            _maskPreview = enabled;
            UpdateMaskOverlay();
        }

        private void UpdateMaskOverlay()
        {
            // 未聚焦且未显示明文时：隐藏原生 TextBox，由 InputBox 自绘「前 6 位 + 圆点 + 后 4 位」掩码文本
            var show = _maskPreview && Enabled && !_box.Focused;
            _previewShown = show;
            if (_box.Visible == show)
            {
                _box.Visible = !show;
                if (!show && _eyeShown) _eye.BringToFront();
            }

            if (show && _eyeShown) _eye.BringToFront();
            Invalidate();
        }

        public override void ApplyPalette(Palette pal)
        {
            base.ApplyPalette(pal);
            _boxBack = pal.Panel2;
            _box.BackColor = _boxBack;
            _box.ForeColor = Enabled ? pal.Text : pal.Muted;
            _eye.ApplyPalette(pal);
            LayoutBox();
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            // 用 ReadOnly 代替禁用原生 TextBox，避免系统禁用底色破坏深色主题
            _box.ReadOnly = !Enabled;
            _box.TabStop = Enabled;
            _eye.Enabled = Enabled;
            ApplyPalette(Pal);
            UpdateMaskOverlay();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            LayoutBox();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            // 父容器由不可见变为可见时重新应用掩码预览层显隐
            if (Visible) UpdateMaskOverlay();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutBox();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled) return;
            if (!_box.Visible) _box.Visible = true;
            _box.Focus();
            UpdateMaskOverlay();
        }

        private void LayoutBox()
        {
            var size = (Width <= Pixels(64) ? 12 : 13) * UiScale;
            if (Math.Abs(_box.Font.Size - size) > .05f)
                _box.Font = _mono ? MonoFont(size) : DrawUtil.Font(size);
            var h = _box.PreferredHeight;
            // 原型 input 文字垂直居中；TextBox 的 PreferredHeight 含底部余量，上移 2px 对齐
            var y = Math.Max(1, (Height - h) / 2 - 2);
            var rightReserve = _eyeShown ? 30 : 0;
            _box.SetBounds(Pixels(6), y, Math.Max(10, Width - Pixels(12 + rightReserve)), h);
            _eye.SetBounds(Width - Pixels(32), (Height - Pixels(28)) / 2, Pixels(28), Pixels(28));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            BeginPaint(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var rect = new RectangleF(0.5f, 0.5f, LogicalWidth - 1, LogicalHeight - 1);
            DrawUtil.FillRound(g, rect, 6, _boxBack);
            var border = Enabled && _box.Focused ? Pal.Blue : Pal.Line;
            DrawUtil.DrawRound(g, rect, 6, border, 1f);
            if (!_previewShown) return;
            // 失焦掩码预览：前 6 位 + 圆点 + 后 4 位（长度不足 10 全圆点）
            var masked = Storage.MaskSecret(_box.Text);
            var rightReserve = _eyeShown ? 30 : 0;
            using var font = _mono ? MonoFont(13f) : DrawUtil.Font(13f);
            using var brush = new SolidBrush(masked.Length == 0 ? Pal.Muted : Pal.Text);
            using var sf = DrawUtil.Typo();
            sf.LineAlignment = StringAlignment.Center;
            g.DrawString(masked, font, brush,
                new RectangleF(6, 0, Math.Max(1, LogicalWidth - 12 - rightReserve), LogicalHeight),
                sf);
        }

        /// <summary>输入框内嵌眼睛按钮：透明底 + 悬停浅底，点击切换明文 / 掩码</summary>
        private sealed class EyeButton : ThemedControl
        {
            public bool Revealed;
            private bool _hover;

            public EyeButton()
            {
                Cursor = Cursors.Hand;
            }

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

            protected override void OnEnabledChanged(EventArgs e)
            {
                base.OnEnabledChanged(e);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                BeginPaint(g);
                // 眼睛位于输入框内部，清屏用输入框底色（Panel2），避免露出窗口底色方块
                g.Clear(Pal.Panel2);
                if (_hover && Enabled)
                    DrawUtil.FillRound(g, new RectangleF(0, 0, LogicalWidth, LogicalHeight), 5,
                        Color.FromArgb(16, Pal.Text));
                var fore = !Enabled
                    ? Color.FromArgb(110, Pal.Muted)
                    : _hover || Revealed
                        ? Pal.Text
                        : Pal.Muted;
                var box = new RectangleF((LogicalWidth - 16) / 2f, (LogicalHeight - 16) / 2f, 16, 16);
                DrawEye(g, box, fore, Revealed);
            }

            /// <summary>按原型 24×24 SVG 坐标绘制眼睛轮廓 + 瞳孔，明文状态叠加斜杠</summary>
            private static void DrawEye(Graphics g, RectangleF box, Color color, bool slashed)
            {
                var s = box.Width / 24f;
                float X(float x) => box.X + x * s;
                float Y(float y) => box.Y + y * s;
                using var pen = new Pen(color, 1.9f * s)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                // 眼轮廓：M2.5 12s3.5-6.5 9.5-6.5S21.5 12 21.5 12s-3.5 6.5-9.5 6.5S2.5 12 2.5 12z
                using var eye = new GraphicsPath();
                eye.AddBezier(X(2.5f), Y(12f), X(2.5f), Y(12f), X(6f), Y(5.5f), X(12f), Y(5.5f));
                eye.AddBezier(X(12f), Y(5.5f), X(18f), Y(5.5f), X(21.5f), Y(12f), X(21.5f), Y(12f));
                eye.AddBezier(X(21.5f), Y(12f), X(21.5f), Y(12f), X(18f), Y(18.5f), X(12f), Y(18.5f));
                eye.AddBezier(X(12f), Y(18.5f), X(6f), Y(18.5f), X(2.5f), Y(12f), X(2.5f), Y(12f));
                eye.CloseFigure();
                g.DrawPath(pen, eye);
                // 瞳孔（原型 circle r=2.7）
                var r = 2.7f * s;
                g.DrawEllipse(pen, X(12f) - r, Y(12f) - r, r * 2, r * 2);
                if (slashed) g.DrawLine(pen, X(4f), Y(4f), X(20f), Y(20f));
            }
        }
    }
}
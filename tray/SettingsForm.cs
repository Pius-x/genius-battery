using System.ComponentModel;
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
    // ---------- 布局常量（对照原型 tray-v3.html 设置页 CSS 数值） ----------
    private const int WinW = 800;
    private const int TitleH = 52;
    private const int FooterH = 60;
    private const int BodyPadX = 19;      // 1px 窗口边框 + 18px 内边距
    private const int BodyTopPad = 14;
    private const int BodyBottomPad = 10;
    private const int CardGap = 12;
    private const int CardPadX = 17;      // 1px 卡片边框 + 16px 内边距
    private const int RowH = 36;
    private const int RowGap = 10;
    private const int CardContentTop = 42; // 卡片标题（含 10px 上边距 + 21px 行高 + 10px 行距）之后的内容起点
    private const int KeysContentTop = 40; // 密钥卡片列表起点（.set-keys 的 margin-top 与标题 margin 折叠）
    private const int FieldLabelH = 20;
    private const int FieldLabelGap = 4;
    private const int AdapterRowH = 36;
    private const int CardPadBottom = 12;
    private const int KeyListH = 200;
    private const int CardW = WinW - BodyPadX * 2;
    private const int CardInnerW = CardW - CardPadX * 2;
    // 卡片高度按原型实测（通用 5 行 275 / 分组 207 / 密钥 253），+1 用于容纳 1px 底边框
    private const int CardGeneralH = CardContentTop + RowH * 5 + RowGap * 4 + CardPadBottom + 1;
    private const int CardGroupH = CardContentTop + RowH + RowGap + FieldLabelH + FieldLabelGap + RowH + RowGap + AdapterRowH + CardPadBottom + 1;
    private const int CardKeysH = KeysContentTop + KeyListH + CardPadBottom + 1;
    private const int CardGeneralY = TitleH + 1 + BodyTopPad;
    private const int CardGroupY = CardGeneralY + CardGeneralH + CardGap;
    private const int CardKeysY = CardGroupY + CardGroupH + CardGap;
    private const int FooterTop = CardKeysY + CardKeysH + BodyBottomPad;
    private const int WinH = FooterTop + FooterH + 1;

    private const string WindowTitle = "Genius Battery · 设置";
    private const string FooterHintText = "保存后立即按新配置采样一次";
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
    private readonly Action<string>? _onThemeChanged;
    private readonly Action<string>? _onTrayIconChanged;
    private readonly bool _focusSecret;
    private readonly ToolTip _tip = new();
    private readonly WheelRouter _wheelRouter;
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = 2200 };
    private string? _toastText;

    private Palette _pal;
    private WindowCorners? _corners;
    private WindowAnimator? _anim;
    private bool _loading;
    private int _groupIdx = -1;
    private int _keyIdx = -1;
    private string? _errorText;

    // ---------- 标题栏 ----------
    private readonly FlatButton _btnClose = new() { Kind = FlatButton.ButtonKind.Close, Text = "✕" };

    // ---------- 通用 ----------
    private readonly RoundCard _cardGeneral = new() { Title = "通用" };
    private readonly SelectBox _intervalSelect = new() { Placeholder = "每 10 分钟" };
    private readonly UiLabel _intervalHint = new();
    private readonly SegmentedControl _themeSeg = new();
    private readonly UiLabel _themeHint = new();
    private readonly SegmentedControl _trayIconSeg = new();
    private readonly UiLabel _trayIconHint = new();
    private readonly CheckChip _widgetPct = new() { Text = "剩余百分比" };
    private readonly CheckChip _widgetToday = new() { Text = "今日消耗" };
    private readonly CheckChip _widgetCurve = new() { Text = "曲线展示" };
    private readonly UiLabel _widgetHint = new();
    private readonly ToggleSwitch _autoStartToggle = new();
    private readonly UiLabel _autoStartState = new();
    private readonly UiLabel _autoStartHint = new();

    // ---------- 分组 ----------
    private readonly RoundCard _cardGroup = new() { Title = "分组" };
    private readonly SelectBox _groupSelect = new() { Placeholder = "（无分组）" };
    private readonly FlatButton _btnAddGroup = new() { Text = "新增分组" };
    private readonly FlatButton _btnDelGroup = new() { Text = "删除分组", Kind = FlatButton.ButtonKind.Danger };
    private readonly InputBox _gnameInput = new();
    private readonly InputBox _gurlInput = new();
    private readonly ChipLabel _adapterChip = new() { Text = "packy", FontSize = 13f, Radius = 5f };
    private readonly UiLabel _adapterHint = new();

    // ---------- 密钥 ----------
    private readonly RoundCard _cardKeys = new() { Title = "密钥" };
    private readonly KeyListBox _keyList = new();
    private readonly InputBox _knameInput = new();
    private readonly InputBox _ksecretInput = new();
    private readonly FlatButton _btnCopyKey = new() { Text = "复制", Kind = FlatButton.ButtonKind.Copy };
    private readonly FlatButton _btnAddKey = new() { Text = "＋ 添加密钥", Small = true };
    private readonly UiLabel _keyHint = new();
    private bool _showPlain;

    // ---------- 底栏 ----------
    private readonly UiLabel _footHint = new();
    private readonly FlatButton _btnCancel = new() { Text = "取消" };
    private readonly FlatButton _btnSave = new() { Text = "保存", Kind = FlatButton.ButtonKind.Primary };

    private GroupConfig? CurrentGroup =>
        _groupIdx >= 0 && _groupIdx < _draft.Groups.Count ? _draft.Groups[_groupIdx] : null;

    private KeyConfig? CurrentKey =>
        CurrentGroup is { } g && _keyIdx >= 0 && _keyIdx < g.Keys.Count ? g.Keys[_keyIdx] : null;

    public SettingsForm(AppState state, Action<AppState> onSaved, Action<string>? onThemeChanged = null,
        Action<string>? onTrayIconChanged = null, bool focusSecret = false)
    {
        _draft = Storage.Clone(state);
        Storage.Normalize(_draft);
        _onSaved = onSaved;
        _onThemeChanged = onThemeChanged;
        _onTrayIconChanged = onTrayIconChanged;
        _focusSecret = focusSecret;
        _wheelRouter = new WheelRouter(this);
        _pal = Palette.Current();

        Text = WindowTitle;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = true;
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

        // 初始数据绑定
        _themeSeg.SetSelected(ThemeIndex(_draft.Settings.Theme));
        _trayIconSeg.SetSelected(TrayIconStyles.Normalize(_draft.Settings.TrayIconStyle) == TrayIconStyles.Ring ? 1 : 0);
        _widgetPct.SetChecked(_draft.Settings.WidgetPct);
        _widgetToday.SetChecked(_draft.Settings.WidgetToday);
        _widgetCurve.SetChecked(_draft.Settings.WidgetCurve);
        UpdateWidgetUi();
        UpdateAutoStartUi();
        _toastTimer.Tick += (_, __) =>
        {
            _toastTimer.Stop();
            _toastText = null;
            RefreshFooterHint();
        };
        var ivIdx = Array.IndexOf(Storage.Intervals, _draft.Settings.IntervalMin);
        _intervalSelect.SetItems(IntervalLabels(), ivIdx >= 0 ? ivIdx : 1);
        UpdateIntervalHint();
        BindGroups(0);
        ApplyTheme();
    }

    /// <summary>按当前全局主题重读配色并刷新本窗全部控件（供主程序在主题变化时调用）</summary>
    public void ApplyTheme()
    {
        _pal = Palette.Current();
        BackColor = _pal.Panel;
        ForeColor = _pal.Text;
        ApplyPaletteTree(this);

        // ChipLabel 来自 UiControls，未实现 IThemed，单独同步配色
        _adapterChip.Pal = _pal;
        _adapterChip.Back = _pal.Panel2;
        _adapterChip.Border = _pal.Line;
        _adapterChip.Fore = _pal.Muted;
        _adapterChip.Invalidate();

        RefreshFooterHint();
        SyncKeyList();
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
            cp.Style |= 0x00020000; // WS_MINIMIZEBOX：任务栏按钮「再次点击收起 / 再点还原」生效
            return cp;
        }
    }

    private WindowAnimator Anim => _anim ??= new WindowAnimator(this, o => _corners?.SetOpacity(o));

    /// <summary>弹出设置窗：淡入 + 轻微上滑（首次显示由 CenterScreen 居中后再做动画）</summary>
    public void ShowAnimated()
    {
        Anim.ShowCentered(slideY: 12, durationMs: 190);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Application.AddMessageFilter(_wheelRouter);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        Application.RemoveMessageFilter(_wheelRouter);
        base.OnHandleDestroyed(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || e.Y >= TitleH) return;
        // 无边框窗口：标题栏按下时交给系统拖动
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_focusSecret && _ksecretInput.Enabled) _ksecretInput.FocusInput();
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
        DrawUtil.DrawWindowFrame(g, WinW, WinH, 12f, _pal.WinBorder, _pal.Panel, _pal.WinGlow);
        // 四角抗锯齿覆盖层：盖掉窗口 Region 硬裁剪的圆角阶梯（设置窗不随 DPI 缩放，scale=1）
        _corners ??= new WindowCorners(this);
        _corners.SetOpacity(_anim?.Opacity ?? 1f);
        _corners.Apply(_pal.WinBorder, _pal.Panel, _pal.WinGlow, 12f, 1f);
        DrawTitleBar(g);
        using var sep = new Pen(_pal.Line, 1f);
        // 整数坐标的 1px 线会被抗锯齿摊到两行，偏移半像素保证与原型一致的清晰分隔线
        g.DrawLine(sep, 0, TitleH + 0.5f, Width, TitleH + 0.5f);
        g.DrawLine(sep, 0, FooterTop + 0.5f, Width, FooterTop + 0.5f);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _anim?.Dispose();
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
        _btnClose.SetBounds(WinW - 1 - 14 - 32, 11, 32, 32);
        _btnClose.Click += (_, __) => Close();
        Controls.Add(_btnClose);

        BuildGeneralCard();
        BuildGroupCard();
        BuildKeysCard();
        BuildFooter();
    }

    private void BuildGeneralCard()
    {
        _cardGeneral.SetBounds(BodyPadX, CardGeneralY, CardW, CardGeneralH);
        Controls.Add(_cardGeneral);

        const int labelX = CardPadX;
        const int labelW = 78;
        const int controlX = labelX + labelW + 8; // 103
        const int rightEdge = CardPadX + CardInnerW; // 745
        var y1 = CardContentTop;
        var y2 = y1 + RowH + RowGap;
        var y3 = y2 + RowH + RowGap;
        var y4 = y3 + RowH + RowGap;
        var y5 = y4 + RowH + RowGap;

        var lblInterval = MakeLabel("采样周期");
        lblInterval.SetBounds(labelX, y1, labelW, RowH);
        _intervalSelect.SetBounds(controlX, y1, 190, RowH);
        _intervalHint.FontSize = 12.5f;
        _intervalHint.SetBounds(controlX + 190 + 8, y1, rightEdge - (controlX + 190 + 8), RowH);

        var lblTheme = MakeLabel("主题");
        lblTheme.SetBounds(labelX, y2, labelW, RowH);
        _themeSeg.Items = ThemeLabels;
        _themeSeg.SetBounds(controlX, y2, 240, RowH);
        _themeHint.Text = "点选立即生效，同步应用到面板 / 任务栏组件 / 菜单";
        _themeHint.FontSize = 12.5f;
        _themeHint.SetBounds(controlX + 240 + 8, y2, rightEdge - (controlX + 240 + 8), RowH);

        var lblTrayIcon = MakeLabel("托盘图标");
        lblTrayIcon.SetBounds(labelX, y3, labelW, RowH);
        _trayIconSeg.Items = TrayIconLabels;
        _trayIconSeg.Icons = BuildTrayIconSegIcons();
        _trayIconSeg.SetBounds(controlX, y3, 300, RowH);
        _trayIconHint.Text = "应用图标 / 与扩展同款的动态圆环百分比";
        _trayIconHint.FontSize = 12.5f;
        _trayIconHint.SetBounds(controlX + 300 + 8, y3, rightEdge - (controlX + 300 + 8), RowH);

        // 组件样式：剩余百分比 / 今日消耗 / 曲线展示 三项可关；全关 = 关闭任务栏组件
        var lblWidget = MakeLabel("组件样式");
        lblWidget.SetBounds(labelX, y4, labelW, RowH);
        var chipX = controlX;
        var chips = new[] { _widgetPct, _widgetToday, _widgetCurve };
        foreach (var chip in chips)
        {
            var cw = chip.PreferredWidth(13f);
            chip.SetBounds(chipX, y4, cw, RowH);
            chipX += cw + 8;
        }
        _widgetHint.Text = "至少保留一项；全部取消即关闭任务栏组件";
        _widgetHint.FontSize = 12.5f;
        _widgetHint.SetBounds(chipX + 2, y4, Math.Max(1, rightEdge - (chipX + 2)), RowH);

        var lblStartup = MakeLabel("开机自启");
        lblStartup.SetBounds(labelX, y5, labelW, RowH);
        _autoStartToggle.SetBounds(controlX, y5 + (RowH - 24) / 2, 44, 24);
        _autoStartState.FontSize = 13f;
        _autoStartState.Bold = true;
        _autoStartState.SetBounds(controlX + 44 + 8, y5, 54, RowH);
        _autoStartHint.Text = "登录 Windows 后自动启动托盘与任务栏组件";
        _autoStartHint.FontSize = 12.5f;
        _autoStartHint.SetBounds(controlX + 44 + 8 + 54 + 8, y5, rightEdge - (controlX + 44 + 8 + 54 + 8), RowH);
        // 整行（标签 / 状态 / 提示）都可点击切换，避免只点小开关不生效的困惑
        lblStartup.Click += (_, __) => _autoStartToggle.Toggle();
        _autoStartState.Click += (_, __) => _autoStartToggle.Toggle();
        _autoStartHint.Click += (_, __) => _autoStartToggle.Toggle();

        _cardGeneral.Controls.AddRange(new Control[]
        {
            lblInterval, _intervalSelect, _intervalHint,
            lblTheme, _themeSeg, _themeHint,
            lblTrayIcon, _trayIconSeg, _trayIconHint,
            lblWidget, _widgetPct, _widgetToday, _widgetCurve, _widgetHint,
            lblStartup, _autoStartToggle, _autoStartState, _autoStartHint,
        });

        _intervalSelect.SelectedIndexChanged += idx =>
        {
            if (_loading || idx < 0 || idx >= Storage.Intervals.Length) return;
            _draft.Settings.IntervalMin = Storage.Intervals[idx];
            UpdateIntervalHint();
        };

        _themeSeg.SelectionChanged += idx =>
        {
            if (_loading || idx < 0 || idx >= ThemeValues.Length) return;
            var theme = ThemeValues[idx];
            _draft.Settings.Theme = theme;
            if (_onThemeChanged != null) _onThemeChanged(theme);
            else Palette.ThemeSetting = theme; // 两参数调用方兜底，保证本窗立即切换
            ApplyTheme();
        };

        _trayIconSeg.SelectionChanged += idx =>
        {
            if (_loading) return;
            var style = idx == 1 ? TrayIconStyles.Ring : TrayIconStyles.App;
            _draft.Settings.TrayIconStyle = style;
            _onTrayIconChanged?.Invoke(style);
        };

        _widgetPct.CheckedChanged += (_, __) =>
        {
            _draft.Settings.WidgetPct = _widgetPct.Checked;
            UpdateWidgetUi();
        };
        _widgetToday.CheckedChanged += (_, __) =>
        {
            _draft.Settings.WidgetToday = _widgetToday.Checked;
            UpdateWidgetUi();
        };
        _widgetCurve.CheckedChanged += (_, __) =>
        {
            _draft.Settings.WidgetCurve = _widgetCurve.Checked;
            UpdateWidgetUi();
        };

        _autoStartToggle.CheckedChanged += (_, __) =>
        {
            var target = _autoStartToggle.Checked;
            var ok = Startup.SetEnabled(target, out var error);
            var actual = Startup.IsEnabled();
            UpdateAutoStartUi();
            if (!ok || actual != target)
            {
                ShowFooterError("开机自启设置失败：" + (string.IsNullOrEmpty(error) ? "未知原因" : error));
                return;
            }
            ShowFooterToast(actual ? "已开启开机自启" : "已关闭开机自启");
        };
    }

    private void UpdateWidgetUi()
    {
        var any = _draft.Settings.WidgetVisible;
        _widgetPct.SetChecked(_draft.Settings.WidgetPct);
        _widgetToday.SetChecked(_draft.Settings.WidgetToday);
        _widgetCurve.SetChecked(_draft.Settings.WidgetCurve);
        _widgetHint.Text = any ? "至少保留一项；全部取消即关闭任务栏组件" : "三项全部关闭：任务栏组件已隐藏";
        _widgetHint.Kind = any ? UiLabel.Tone.Muted : UiLabel.Tone.Orange;
        _widgetHint.ApplyPalette(_pal);
    }

    private void UpdateAutoStartUi()
    {
        var on = Startup.IsEnabled();
        _autoStartToggle.Checked = on;
        _autoStartToggle.Invalidate();
        _autoStartState.Text = on ? "已开启" : "已关闭";
        _autoStartState.Kind = on ? UiLabel.Tone.Green : UiLabel.Tone.Muted;
        _autoStartState.ApplyPalette(_pal);
    }

    private void BuildGroupCard()
    {
        _cardGroup.SetBounds(BodyPadX, CardGroupY, CardW, CardGroupH);
        Controls.Add(_cardGroup);

        const int labelX = CardPadX;
        const int labelW = 78;
        const int controlX = labelX + labelW + 8; // 103
        const int rightEdge = CardPadX + CardInnerW; // 745
        var rowY = CardContentTop;
        var gridY = rowY + RowH + RowGap;
        var inputY = gridY + FieldLabelH + FieldLabelGap;
        var adapterY = inputY + RowH + RowGap;
        var colW = (CardInnerW - 10) / 2;
        var col2X = CardPadX + colW + 10;

        var lblGroup = MakeLabel("当前分组");
        lblGroup.SetBounds(labelX, rowY, labelW, RowH);
        _groupSelect.SetBounds(controlX, rowY, 220, RowH);
        const int addW = 82;
        var btnAddX = controlX + 220 + 8;
        var btnDelX = btnAddX + addW + 8;
        _btnAddGroup.SetBounds(btnAddX, rowY, addW, RowH);
        _btnDelGroup.SetBounds(btnDelX, rowY, addW, RowH);

        var lblGname = MakeLabel("分组名", 13f);
        lblGname.SetBounds(CardPadX, gridY, colW, FieldLabelH);
        _gnameInput.SetBounds(CardPadX, inputY, colW, RowH);
        var lblGurl = MakeLabel("Base URL", 13f);
        lblGurl.SetBounds(col2X, gridY, colW, FieldLabelH);
        _gurlInput.SetBounds(col2X, inputY, colW, RowH);
        _gurlInput.Mono = true;

        var lblAdapter = MakeLabel("适配器");
        lblAdapter.SetBounds(labelX, adapterY, labelW, AdapterRowH);
        const int chipW = 58;
        const int chipH = 26;
        _adapterChip.SetBounds(controlX, adapterY + (AdapterRowH - chipH) / 2, chipW, chipH);
        _adapterChip.BackColor = Color.Transparent;
        _adapterChip.Cursor = Cursors.Default;
        _adapterHint.Text = "只读（后续可扩展其它适配器）";
        _adapterHint.FontSize = 12.5f;
        _adapterHint.SetBounds(controlX + chipW + 8, adapterY, rightEdge - (controlX + chipW + 8), AdapterRowH);

        _cardGroup.Controls.AddRange(new Control[]
        {
            lblGroup, _groupSelect, _btnAddGroup, _btnDelGroup,
            lblGname, _gnameInput, lblGurl, _gurlInput,
            lblAdapter, _adapterChip, _adapterHint,
        });

        _groupSelect.SelectedIndexChanged += idx =>
        {
            if (_loading || idx < 0) return;
            _groupIdx = idx;
            LoadGroup();
        };

        _gnameInput.ValueChanged += (_, __) =>
        {
            if (_loading) return;
            var g = CurrentGroup;
            if (g == null) return;
            g.Name = _gnameInput.Value;
            _groupSelect.SetItemText(_groupIdx, string.IsNullOrWhiteSpace(_gnameInput.Value) ? "未命名分组" : _gnameInput.Value);
        };

        _gurlInput.ValueChanged += (_, __) =>
        {
            if (_loading) return;
            var g = CurrentGroup;
            if (g != null) g.BaseUrl = _gurlInput.Value;
        };

        _btnAddGroup.Click += (_, __) => AddGroup();
        _btnDelGroup.Click += (_, __) => DeleteGroup();
    }

    private void BuildKeysCard()
    {
        _cardKeys.SetBounds(BodyPadX, CardKeysY, CardW, CardKeysH);
        Controls.Add(_cardKeys);

        const int leftW = 300;
        var rightX = CardPadX + leftW + 14; // 331
        var rightW = CardInnerW - (leftW + 14); // 414
        const int copyW = 54;
        const int secGap = 8; // 原型 .set-sec-row gap 8px
        var secretW = rightW - copyW - secGap; // 352
        var copyX = rightX + secretW + secGap; // 691

        // 右侧表单：密钥名称独占一行，Secret 独占一行（输入框内嵌眼睛按钮，右侧紧邻复制按钮）
        var labelY = KeysContentTop;
        var inputY = labelY + FieldLabelH + FieldLabelGap; // 64
        var secretLabelY = inputY + RowH + RowGap; // 110
        var secretInputY = secretLabelY + FieldLabelH + FieldLabelGap; // 134
        var hintY = secretInputY + RowH + RowGap; // 180

        // 卡片标题行右上角小按钮（原型 .set-btn.sm：高 28 / 圆角 5），与 RoundCard 标题垂直居中对齐
        const int addW = 88;
        const int addH = 28;
        _btnAddKey.SetBounds(CardPadX + CardInnerW - addW, 7, addW, addH);

        _keyList.SetBounds(CardPadX, labelY, leftW, KeyListH);

        var lblKname = MakeLabel("密钥名称", 13f);
        lblKname.SetBounds(rightX, labelY, rightW, FieldLabelH);
        _knameInput.SetBounds(rightX, inputY, rightW / 2, RowH);

        var lblKsecret = MakeLabel("Secret", 13f);
        lblKsecret.SetBounds(rightX, secretLabelY, rightW, FieldLabelH);
        _ksecretInput.SetBounds(rightX, secretInputY, secretW, RowH);
        _ksecretInput.Mono = true;
        _ksecretInput.PasswordChar = '•';
        _ksecretInput.EyeVisible = true;
        _btnCopyKey.SetBounds(copyX, secretInputY, copyW, RowH);

        _keyHint.Text = @"密钥仅保存在本机 %APPDATA%\BloodBarTray\state.json";
        _keyHint.FontSize = 12f;
        _keyHint.SetBounds(rightX, hintY, rightW, 19);

        _cardKeys.Controls.AddRange(new Control[]
        {
            _keyList,
            lblKname, _knameInput, lblKsecret, _ksecretInput, _btnCopyKey,
            _btnAddKey, _keyHint,
        });

        _keyList.SelectedIndexChanged += idx =>
        {
            if (_loading || idx < 0) return;
            _keyIdx = idx;
            LoadKey();
        };
        _keyList.DeleteRequested += DeleteKeyAt;

        _knameInput.ValueChanged += (_, __) =>
        {
            if (_loading) return;
            var k = CurrentKey;
            if (k == null) return;
            k.Name = _knameInput.Value;
            SyncKeyList();
        };

        _ksecretInput.ValueChanged += (_, __) =>
        {
            if (_loading) return;
            var k = CurrentKey;
            if (k == null) return;
            k.Secret = _ksecretInput.Value;
            SyncKeyList();
        };

        _ksecretInput.EyeClicked += (_, __) => ToggleSecretPlain();

        _btnCopyKey.Click += (_, __) => CopyCurrentSecret();
        _btnAddKey.Click += (_, __) => AddKey();
    }

    /// <summary>眼睛按钮切换 Secret 明文 / 掩码（替代原「显示明文」复选框）</summary>
    private void ToggleSecretPlain()
    {
        _showPlain = !_showPlain;
        _ksecretInput.PasswordChar = _showPlain ? '\0' : '•';
        _ksecretInput.SetMaskPreview(!_showPlain);
        _ksecretInput.EyeRevealed = _showPlain;
    }

    private void BuildFooter()
    {
        _footHint.FontSize = 13f;
        const int saveW = 74;
        const int cancelW = 54;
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
            if (child is IThemed themed) themed.ApplyPalette(_pal);
            ApplyPaletteTree(child);
        }
    }

    private void DrawTitleBar(Graphics g)
    {
        // 原型 .mini-ring：20×20 视口，viewBox 22（cx/cy=11, r=7, stroke 2.6）
        const float ringLeft = 16f;
        const float ringSize = 20f;
        const float svgScale = ringSize / 22f;
        var cx = ringLeft + 11f * svgScale;
        var cy = TitleH / 2f;
        var r = 7f * svgScale;
        var stroke = 2.6f * svgScale;
        using (var track = new Pen(_pal.LineStrong, stroke))
            g.DrawEllipse(track, cx - r, cy - r, r * 2, r * 2);
        // 进度 27.7 / 44 ≈ 63%，对应 226.6°
        using (var arc = new Pen(_pal.Green, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(arc, cx - r, cy - r, r * 2, r * 2, -90f, 226.6f);
        using var font = DrawUtil.Font(15.5f, FontStyle.Bold);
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

    private void CopyCurrentSecret()
    {
        var key = CurrentKey;
        if (key == null || string.IsNullOrEmpty(key.Secret))
        {
            ShowFooterError("当前密钥为空，无法复制");
            return;
        }
        try
        {
            Clipboard.SetDataObject(key.Secret, true);
            ShowFooterToast("已复制密钥");
        }
        catch (Exception ex)
        {
            ShowFooterError("复制失败：" + ex.Message);
        }
    }

    private void UpdateRoundRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        var old = Region;
        Region = WindowCorners.BuildCornerRegion(Width, Height, 12f, 1f);
        old?.Dispose();
    }

    private static int ThemeIndex(string? theme)
    {
        var normalized = Palette.NormalizeTheme(theme);
        if (normalized == Palette.ThemeLight) return 1;
        if (normalized == Palette.ThemeDark) return 2;
        return 0;
    }

    private static string IntervalText(int idx)
    {
        var iv = Storage.Intervals[idx];
        if (iv == 60) return "每 1 小时";
        if (iv == 120) return "每 2 小时";
        return "每 " + iv + " 分钟";
    }

    private static string[] IntervalLabels()
    {
        var labels = new string[Storage.Intervals.Length];
        for (var i = 0; i < labels.Length; i++) labels[i] = IntervalText(i);
        return labels;
    }

    /// <summary>托盘图标分段按钮的 16px 预览图标：应用图标取嵌入资源，环形百分比复用托盘同款画法</summary>
    private static Bitmap?[] BuildTrayIconSegIcons()
    {
        var sample = new ActionState(IconKind.Ok, "63", 63, 63, 315.6, "ok");
        return new[] { IconPainter.GetAppIconBitmap(16), IconPainter.DrawRingBitmap(sample, 16) };
    }

    private void UpdateIntervalHint()
    {
        var idx = _intervalSelect.SelectedIndex;
        var text = idx >= 0 && idx < Storage.Intervals.Length ? IntervalText(idx) : "每 10 分钟";
        _intervalHint.Text = text + "自动采样一次 · 可选 5/10/20/30/60/120 分钟";
        _intervalHint.Invalidate();
    }

    private Color KeyDotColor(string keyId)
    {
        if (!_draft.Latest.TryGetValue(keyId, out var rec) || rec == null || !rec.HasData) return _pal.LineStrong;
        if (rec.Exhausted) return _pal.Red;
        return rec.Pct is double pct ? _pal.Tier((int)Math.Round(pct)) : _pal.LineStrong;
    }

    // ---------- 数据绑定 ----------
    private void BindGroups(int select)
    {
        _loading = true;
        var labels = _draft.Groups
            .Select(g => string.IsNullOrWhiteSpace(g.Name) ? "未命名分组" : g.Name)
            .ToList();
        _groupIdx = labels.Count == 0 ? -1 : MathCompat.Clamp(select, 0, labels.Count - 1);
        _groupSelect.SetItems(labels, _groupIdx);
        _loading = false;
        LoadGroup();
    }

    private void LoadGroup()
    {
        _loading = true;
        var g = CurrentGroup;
        var has = g != null;
        _gnameInput.Value = has ? g!.Name : "";
        _gurlInput.Value = has ? g!.BaseUrl : "";
        _gnameInput.Enabled = has;
        _gurlInput.Enabled = has;
        _btnAddKey.Enabled = has;
        _btnDelGroup.Enabled = has;
        _loading = false;
        BindKeys(0);
    }

    private void BindKeys(int select)
    {
        _loading = true;
        var g = CurrentGroup;
        var count = g?.Keys.Count ?? 0;
        _keyIdx = count == 0 ? -1 : MathCompat.Clamp(select, 0, count - 1);
        _loading = false;
        SyncKeyList();
        LoadKey();
    }

    private void LoadKey()
    {
        _loading = true;
        var k = CurrentKey;
        var has = k != null;
        _knameInput.Value = has ? k!.Name : "";
        _ksecretInput.Value = has ? k!.Secret : "";
        _showPlain = false;
        _ksecretInput.PasswordChar = '•';
        _ksecretInput.SetMaskPreview(true);
        _ksecretInput.EyeRevealed = false;
        _knameInput.Enabled = has;
        _ksecretInput.Enabled = has;
        _loading = false;
        _keyList.SetSelected(_keyIdx);
    }

    private void SyncKeyList()
    {
        var g = CurrentGroup;
        if (g == null || g.Keys.Count == 0)
        {
            _keyList.SetItems(Array.Empty<KeyListBox.Item>(), -1, _pal);
            return;
        }
        var items = new List<KeyListBox.Item>(g.Keys.Count);
        foreach (var k in g.Keys)
        {
            var name = string.IsNullOrWhiteSpace(k.Name) ? "未命名" : k.Name;
            var mask = string.IsNullOrEmpty(k.Secret) ? "（未填写）" : Storage.MaskSecret(k.Secret);
            items.Add(new KeyListBox.Item(name, mask, KeyDotColor(k.Id)));
        }
        _keyList.SetItems(items, _keyIdx, _pal);
    }

    // ---------- 增删 ----------
    private void AddGroup()
    {
        _draft.Groups.Add(new GroupConfig
        {
            Id = Storage.NewId(),
            Name = "新分组",
            BaseUrl = "",
            Adapter = "packy",
            Keys = new List<KeyConfig>(),
        });
        BindGroups(_draft.Groups.Count - 1);
        _gnameInput.FocusInput();
    }

    private void DeleteGroup()
    {
        var idx = _groupIdx;
        if (idx < 0 || idx >= _draft.Groups.Count) return;
        var g = _draft.Groups[idx];
        var label = string.IsNullOrWhiteSpace(g.Name) ? "未命名分组" : g.Name;
        if (MessageBox.Show(this, "确定删除分组「" + label + "」吗？", "Genius Battery",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        _draft.Groups.RemoveAt(idx);
        BindGroups(Math.Min(idx, _draft.Groups.Count - 1));
    }

    private void AddKey()
    {
        var g = CurrentGroup;
        if (g == null) return;
        g.Keys.Add(new KeyConfig { Id = Storage.NewId(), Name = "新密钥", Secret = "" });
        BindKeys(g.Keys.Count - 1);
        _knameInput.FocusInput();
    }

    private void DeleteKeyAt(int index)
    {
        var g = CurrentGroup;
        if (g == null || index < 0 || index >= g.Keys.Count) return;
        var k = g.Keys[index];
        var label = string.IsNullOrWhiteSpace(k.Name) ? "未命名" : k.Name;
        if (MessageBox.Show(this, "确定删除密钥「" + label + "」吗？", "Genius Battery",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        g.Keys.RemoveAt(index);
        // 删除选中项之前的密钥时保持原选中项不跳变；删除当前项则选中同位置的后继（或前驱）
        var select = _keyIdx;
        if (index < _keyIdx) select = _keyIdx - 1;
        else if (index == _keyIdx) select = Math.Min(index, g.Keys.Count - 1);
        BindKeys(select);
    }

    // ---------- 保存 ----------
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
                    errors.Add("分组「" + label + "」的密钥「" + (string.IsNullOrWhiteSpace(k.Name) ? "未命名" : k.Name.Trim()) + "」缺少 secret");
            }
        }
        return errors;
    }

    private void Save()
    {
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

        Storage.PruneOrphans(_draft);
        try
        {
            Storage.Save(_draft);
        }
        catch (Exception ex)
        {
            ShowFooterError("保存失败：" + ex.Message);
            return;
        }
        _onSaved(_draft);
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

    /// <summary>自绘静态文本（标签 / 提示 / 底栏提示）</summary>
    private sealed class UiLabel : ThemedControl
    {
        public enum Tone { Muted, Text, Red, Green, Orange }

        public Tone Kind = Tone.Muted;
        public float FontSize = 14f;
        public bool Bold;
        public bool Ellipsis = true;
        public StringAlignment Align = StringAlignment.Near;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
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
            g.DrawString(Text, font, brush, new RectangleF(0, 0, Width, Height), sf);
        }
    }

    /// <summary>圆角卡片容器（背景略沉 + 1px 边框 + 左上角标题）</summary>
    private sealed class RoundCard : ThemedControl
    {
        public string Title = "";

        public RoundCard()
        {
            BackColor = Palette.Dark.Bg;
        }

        public override void ApplyPalette(Palette pal)
        {
            base.ApplyPalette(pal);
            BackColor = pal.Bg; // 供子控件清背景时读取
            Invalidate(true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            DrawUtil.FillRound(g, rect, 10, Pal.Bg);
            DrawUtil.DrawRound(g, rect, 10, Pal.Line, 1f);
            if (Title.Length == 0) return;
            using var font = DrawUtil.Font(13.5f, FontStyle.Bold);
            using var brush = new SolidBrush(Pal.Muted);
            using var sf = DrawUtil.Typo();
            sf.LineAlignment = StringAlignment.Center;
            g.DrawString(Title, font, brush, new RectangleF(CardPadX + 1, 10, Width - (CardPadX + 1) * 2, 21), sf);
        }
    }

    /// <summary>自绘按钮（普通 / 主按钮 / 危险 / 关闭）</summary>
    private sealed class FlatButton : ThemedControl
    {
        public enum ButtonKind { Normal, Primary, Danger, Close, Copy }

        public ButtonKind Kind = ButtonKind.Normal;
        /// <summary>小号按钮（原型 .set-btn.sm：高 28 / 圆角 5 / 12.5px 文字）</summary>
        public bool Small;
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
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));

            var back = Color.Transparent;
            var border = Color.Transparent;
            var fore = Pal.Text;
            var bold = false;
            var fontSize = 14f;
            switch (Kind)
            {
                case ButtonKind.Primary:
                    back = Pal.Blue;
                    border = Pal.Blue;
                    fore = Color.White;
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
            if (Small) fontSize = 12.5f;
            var radius = Small ? 5f : 6f;

            var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            if (back.A > 0) DrawUtil.FillRound(g, rect, radius, back);
            if (Kind == ButtonKind.Primary && _hover && Enabled)
                DrawUtil.FillRound(g, rect, radius, Color.FromArgb(24, Color.White));
            if (border.A > 0) DrawUtil.DrawRound(g, rect, radius, border, 1f);

            using var font = DrawUtil.Font(fontSize, bold ? FontStyle.Bold : FontStyle.Regular);
            using var brush = new SolidBrush(fore);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(Text, font, brush, new RectangleF(0, 0, Width, Height), sf);
        }
    }

    /// <summary>自绘下拉选择（点击弹出 MenuPaletteRenderer 配色的 ContextMenuStrip）</summary>
    private sealed class SelectBox : ThemedControl
    {
        public event Action<int>? SelectedIndexChanged;
        public string Placeholder = "";

        private readonly List<string> _items = new();
        private ContextMenuStrip? _menu;
        private int _selected = -1;
        private bool _hover;

        public SelectBox()
        {
            Cursor = Cursors.Hand;
        }

        public int SelectedIndex => _selected;

        public void SetItems(IReadOnlyList<string> items, int selected)
        {
            _items.Clear();
            _items.AddRange(items);
            _selected = selected >= 0 && selected < _items.Count ? selected : -1;
            Invalidate();
        }

        public void SetItemText(int index, string text)
        {
            if (index < 0 || index >= _items.Count) return;
            _items[index] = text;
            Invalidate();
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

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            ShowMenu();
        }

        private void ShowMenu()
        {
            if (_items.Count == 0) return;
            // 复用同一个菜单实例：不在 Closed 回调里 Dispose，否则菜单项点击后续处理会访问已释放句柄而崩溃
            if (_menu == null)
            {
                _menu = new ContextMenuStrip
                {
                    ShowImageMargin = false,
                    ShowCheckMargin = false,
                    Font = DrawUtil.Font(13.5f),
                };
            }
            var menu = _menu;
            menu.Renderer = new MenuPaletteRenderer(Pal);
            menu.BackColor = Pal.Panel2;
            menu.ForeColor = Pal.Text;
            menu.Items.Clear();
            for (var i = 0; i < _items.Count; i++)
            {
                var index = i;
                var item = new ToolStripMenuItem((i == _selected ? "✓ " : "   ") + _items[i])
                {
                    ForeColor = Pal.Text,
                    BackColor = Pal.Panel2,
                };
                item.Click += (_, __) => Select(index);
                menu.Items.Add(item);
            }
            menu.Show(this, new Point(0, Height + 2));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _menu?.Dispose();
                _menu = null;
            }
            base.Dispose(disposing);
        }

        private void Select(int index)
        {
            if (index < 0 || index >= _items.Count) return;
            var changed = index != _selected;
            _selected = index;
            Invalidate();
            if (changed) SelectedIndexChanged?.Invoke(index);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            DrawUtil.FillRound(g, rect, 6, Pal.Panel2);
            DrawUtil.DrawRound(g, rect, 6, _hover ? Pal.LineStrong : Pal.Line, 1f);

            var hasValue = _selected >= 0 && _selected < _items.Count;
            var text = hasValue ? _items[_selected] : Placeholder;
            using var font = DrawUtil.Font(14f);
            using var brush = new SolidBrush(hasValue ? Pal.Text : Pal.Muted);
            using var sf = DrawUtil.Typo();
            sf.LineAlignment = StringAlignment.Center;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            sf.FormatFlags = StringFormatFlags.NoWrap;
            // 左边距 12px：对齐原型 1px 边框 + 10px 内边距 + 字形左留白
            g.DrawString(text, font, brush, new RectangleF(12, 0, Width - 34, Height), sf);

            using var caretFont = DrawUtil.Font(11f);
            using var caretBrush = new SolidBrush(Pal.Muted);
            using var caretSf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("▾", caretFont, caretBrush, new RectangleF(Width - 24, 0, 16, Height), caretSf);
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
            (Width - Pad * 2 - Gap * (Items.Length - 1)) / (float)Math.Max(1, Items.Length);

        private int HitTest(Point p)
        {
            if (Items.Length == 0) return -1;
            if (p.X < Pad || p.X > Width - Pad || p.Y < Pad || p.Y > Height - Pad) return -1;
            var segW = SegmentWidth;
            var offset = p.X - Pad;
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
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var outer = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            // 原型 .set-seg 底色为卡片色（card），不是窗口底色
            DrawUtil.FillRound(g, outer, 8, Pal.Bg);
            DrawUtil.DrawRound(g, outer, 8, Pal.Line, 1f);
            if (Items.Length == 0) return;

            var segW = SegmentWidth;
            for (var i = 0; i < Items.Length; i++)
            {
                var x = Pad + i * (segW + Gap);
                var r = new RectangleF(x, Pad, segW, Height - Pad * 2);
                if (i == _selected) DrawUtil.FillRound(g, r, 6, Pal.PanelActive);
                else if (i == _hover) DrawUtil.FillRound(g, r, 6, Color.FromArgb(16, Pal.Text));
                var selected = i == _selected;
                using var font = DrawUtil.Font(13.5f, selected ? FontStyle.Bold : FontStyle.Regular);
                using var brush = new SolidBrush(selected ? Pal.Text : Pal.Muted);
                var icon = Icons != null && i < Icons.Length ? Icons[i] : null;
                if (icon == null)
                {
                    using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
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

    /// <summary>自绘复选方块（设置页「组件样式」：剩余百分比 / 今日消耗 / 曲线展示）</summary>
    private sealed class CheckChip : ThemedControl
    {
        public event EventHandler? CheckedChanged;
        public bool Checked;

        private bool _hover;

        public CheckChip()
        {
            Cursor = Cursors.Hand;
        }

        /// <summary>按当前文字与字号算需要的宽度（12 左 + 15 方框 + 7 间距 + 文字 + 12 右）</summary>
        public int PreferredWidth(float fontSize)
        {
            using var font = DrawUtil.Font(fontSize);
            var tw = TextCompat.MeasureWidthNoPadding(Text, font);
            return Math.Max(56, (int)Math.Ceiling((double)(12 + 15 + 7 + tw + 12)));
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
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            using var font = DrawUtil.Font(13f, Checked ? FontStyle.Bold : FontStyle.Regular);
            var w = Math.Min(Width, PreferredWidth(13f));
            const float h = 30f;
            var chip = new RectangleF(0.5f, (Height - h) / 2f + 0.5f, w - 1f, h - 1f);
            DrawUtil.FillRound(g, chip, 7f, Pal.Panel2);
            if (_hover) DrawUtil.FillRound(g, chip, 7f, Color.FromArgb(14, Pal.Text));
            DrawUtil.DrawRound(g, chip, 7f, Checked ? Pal.Green : Pal.LineStrong, 1f);

            var box = new RectangleF(12f, (Height - 15f) / 2f, 15f, 15f);
            if (Checked)
            {
                DrawUtil.FillRound(g, box, 4f, Pal.Green);
                using var pen = new Pen(Color.FromArgb(235, 16, 36, 26), 1.8f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                g.DrawLines(pen, new[]
                {
                    new PointF(box.X + 3.2f, box.Y + 7.6f),
                    new PointF(box.X + 6.2f, box.Y + 10.6f),
                    new PointF(box.X + 11.8f, box.Y + 4.2f),
                });
            }
            else
            {
                DrawUtil.DrawRound(g, box, 4f, Pal.LineStrong, 1f);
            }

            using var brush = new SolidBrush(Checked ? Pal.Text : Pal.Muted);
            using var sf = DrawUtil.Typo();
            sf.LineAlignment = StringAlignment.Center;
            g.DrawString(Text, font, brush, new RectangleF(41f, 0, Math.Max(1f, w - 41f - 6f), Height), sf);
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
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var track = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            DrawUtil.FillRound(g, track, Height / 2f, Checked ? Pal.Green : Pal.LineStrong);
            if (_hover) DrawUtil.FillRound(g, track, Height / 2f, Color.FromArgb(20, Color.White));
            const float knobSize = 18f;
            var knobX = Checked ? Width - 3 - knobSize : 3;
            var knobY = (Height - knobSize) / 2f;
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
            _box.Font = DrawUtil.Font(14f);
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
                _box.Font = _mono ? MonoFont(14f) : DrawUtil.Font(14f);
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
            var h = _box.PreferredHeight;
            // 原型 input 文字垂直居中；TextBox 的 PreferredHeight 含底部余量，上移 2px 对齐
            var y = Math.Max(1, (Height - h) / 2 - 2);
            // 左右各 11px：对齐原型 1px 边框 + 10px 内边距；内嵌眼睛按钮时右侧再预留 30px
            var rightReserve = _eyeShown ? 30 : 0;
            _box.SetBounds(11, y, Math.Max(10, Width - 22 - rightReserve), h);
            _eye.SetBounds(Width - 4 - 28, (Height - 28) / 2, 28, 28);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            DrawUtil.FillRound(g, rect, 6, _boxBack);
            var border = Enabled && _box.Focused ? Pal.Blue : Pal.Line;
            DrawUtil.DrawRound(g, rect, 6, border, 1f);
            if (!_previewShown) return;
            // 失焦掩码预览：前 6 位 + 圆点 + 后 4 位（长度不足 10 全圆点）
            var masked = Storage.MaskSecret(_box.Text);
            var rightReserve = _eyeShown ? 30 : 0;
            using var font = _mono ? MonoFont(14f) : DrawUtil.Font(14f);
            using var brush = new SolidBrush(masked.Length == 0 ? Pal.Muted : Pal.Text);
            using var sf = DrawUtil.Typo();
            sf.LineAlignment = StringAlignment.Center;
            g.DrawString(masked, font, brush, new RectangleF(11, 0, Math.Max(1, Width - 22 - rightReserve), Height), sf);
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
                DrawUtil.InitGraphics(g);
                // 眼睛位于输入框内部，清屏用输入框底色（Panel2），避免露出窗口底色方块
                g.Clear(Pal.Panel2);
                if (_hover && Enabled)
                    DrawUtil.FillRound(g, new RectangleF(0, 0, Width, Height), 5, Color.FromArgb(16, Pal.Text));
                var fore = !Enabled
                    ? Color.FromArgb(110, Pal.Muted)
                    : _hover || Revealed ? Pal.Text : Pal.Muted;
                var box = new RectangleF((Width - 16) / 2f, (Height - 16) / 2f, 16, 16);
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

    /// <summary>自绘密钥列表：圆点 + 名称 + 掩码 + 行尾回收站删除图标，支持点击选中与滚轮滚动</summary>
    private sealed class KeyListBox : ThemedControl
    {
        public sealed record Item(string Name, string Mask, Color Dot);
        public event Action<int>? SelectedIndexChanged;
        /// <summary>点击某行回收站图标请求删除（不改变当前选中项）</summary>
        public event Action<int>? DeleteRequested;

        private const int ItemH = 46; // 原型 .set-kitem 46px
        private const int Pad = 5;    // 1px 边框 + 原型 .set-klist 4px 内边距
        private const int ItemPadX = 9; // 原型 .set-kitem 左右内边距 9px
        private const int DelSize = 24; // 原型 .set-kitem .kdel 24×24
        private const int DelGap = 9;   // 原型 .set-kitem gap 9px

        private List<Item> _items = new();
        private int _selected = -1;
        private int _hover = -1;
        private int _delHover = -1;
        private int _pressedDel = -1;
        private int _scroll;

        public KeyListBox()
        {
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = false;
        }

        public void SetItems(IReadOnlyList<Item> items, int selected, Palette pal)
        {
            Pal = pal;
            _items = items.ToList();
            _selected = selected >= 0 && selected < _items.Count ? selected : -1;
            if (_hover >= _items.Count) _hover = -1;
            if (_delHover >= _items.Count) _delHover = -1;
            _pressedDel = -1;
            EnsureVisible();
            Invalidate();
        }

        public void SetSelected(int index)
        {
            _selected = index >= 0 && index < _items.Count ? index : -1;
            EnsureVisible();
            Invalidate();
        }

        private int MaxScroll => Math.Max(0, Pad * 2 + _items.Count * ItemH - Height);

        public bool CanScroll => MaxScroll > 0;

        public void ScrollByWheel(int delta)
        {
            if (delta == 0) return;
            var step = delta > 0 ? -ItemH : ItemH;
            _scroll = MathCompat.Clamp(_scroll + step, 0, MaxScroll);
            Invalidate();
        }

        private void ClampScroll()
        {
            _scroll = MathCompat.Clamp(_scroll, 0, MaxScroll);
        }

        private void EnsureVisible()
        {
            if (_selected >= 0 && _selected < _items.Count)
            {
                var top = Pad + _selected * ItemH;
                var bottom = top + ItemH;
                if (top < _scroll) _scroll = top;
                else if (bottom > _scroll + Height) _scroll = bottom - Height;
            }
            ClampScroll();
        }

        private bool HasScroll => Pad * 2 + _items.Count * ItemH > Height;

        private RectangleF ItemRect(int index)
        {
            var rightReserve = HasScroll ? 8f : 0f;
            var y = Pad + index * ItemH - _scroll;
            return new RectangleF(Pad, y, Width - Pad * 2 - rightReserve, ItemH);
        }

        private RectangleF DelRect(RectangleF itemRect) =>
            new(itemRect.Right - ItemPadX - DelSize, itemRect.Y + (ItemH - DelSize) / 2f, DelSize, DelSize);

        private int HitTest(int y)
        {
            if (_items.Count == 0) return -1;
            var local = y + _scroll - Pad;
            if (local < 0) return -1;
            var idx = local / ItemH;
            return idx >= 0 && idx < _items.Count ? idx : -1;
        }

        private int DelHitTest(Point p)
        {
            var idx = HitTest(p.Y);
            if (idx < 0) return -1;
            return DelRect(ItemRect(idx)).Contains(p) ? idx : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var idx = HitTest(e.Y);
            var del = DelHitTest(e.Location);
            if (idx == _hover && del == _delHover) return;
            _hover = idx;
            _delHover = del;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _pressedDel = -1;
            if (_hover == -1 && _delHover == -1) return;
            _hover = -1;
            _delHover = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            // 回收站图标独立响应删除，不触发该行的选中切换
            var del = DelHitTest(e.Location);
            if (del >= 0)
            {
                _pressedDel = del;
                return;
            }
            var idx = HitTest(e.Y);
            if (idx < 0 || idx == _selected) return;
            _selected = idx;
            Invalidate();
            SelectedIndexChanged?.Invoke(idx);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || _pressedDel < 0) return;
            var pressed = _pressedDel;
            _pressedDel = -1;
            if (DelHitTest(e.Location) == pressed) DeleteRequested?.Invoke(pressed);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollByWheel(e.Delta);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            DrawUtil.FillRound(g, rect, 8, Pal.Panel2);
            ClampScroll();

            using (var clip = DrawUtil.RoundRect(new RectangleF(1, 1, Width - 2, Height - 2), 7))
            {
                var state = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
                if (_items.Count == 0)
                {
                    using var emptyFont = DrawUtil.Font(13.5f);
                    using var emptyBrush = new SolidBrush(Pal.Muted);
                    using var emptySf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString("暂无密钥", emptyFont, emptyBrush, rect, emptySf);
                }
                else
                {
                    DrawItems(g);
                }
                g.Restore(state);
            }
            DrawUtil.DrawRound(g, rect, 8, Pal.Line, 1f);
        }

        private void DrawItems(Graphics g)
        {
            var contentH = Pad * 2 + _items.Count * ItemH;
            var hasScroll = contentH > Height;
            using var nameFont = DrawUtil.Font(14.5f, FontStyle.Bold);
            using var maskFont = MonoFont(12f);
            using var textBrush = new SolidBrush(Pal.Text);
            using var mutedBrush = new SolidBrush(Pal.Muted);
            using var sf = DrawUtil.Typo();
            sf.Trimming = StringTrimming.EllipsisCharacter;
            sf.FormatFlags = StringFormatFlags.NoWrap;

            for (var i = 0; i < _items.Count; i++)
            {
                var itemRect = ItemRect(i);
                if (itemRect.Bottom < 0 || itemRect.Y > Height) continue;
                var item = _items[i];
                if (i == _selected) DrawUtil.FillRound(g, itemRect, 6, Pal.PanelActive);
                else if (i == _hover) DrawUtil.FillRound(g, itemRect, 6, Color.FromArgb(16, Pal.Text));

                // 圆点 9px：item 内左侧 9px，垂直居中
                using (var dot = new SolidBrush(item.Dot))
                    g.FillEllipse(dot, itemRect.X + ItemPadX, itemRect.Y + (ItemH - 9) / 2f, 9, 9);

                // 圆点 9 + 间距 9 后开始文字；右侧为回收站按钮留出空间
                var textX = itemRect.X + ItemPadX + 9 + 9;
                var delRect = DelRect(itemRect);
                var textW = Math.Max(0, delRect.X - DelGap - textX);
                sf.LineAlignment = StringAlignment.Near;
                g.DrawString(item.Name, nameFont, textBrush, new RectangleF(textX, itemRect.Y + 4, textW, 18), sf);
                g.DrawString(item.Mask, maskFont, mutedBrush, new RectangleF(textX, itemRect.Y + 23, textW, 16), sf);

                // 回收站：悬停 24×24 浅红圆角底 + 图标完全不透明（默认 75% 不透明）
                if (i == _delHover) DrawUtil.FillRound(g, delRect, 5, Color.FromArgb(36, Pal.Red));
                var iconColor = Color.FromArgb(i == _delHover ? 255 : 191, Pal.Red);
                const float iconSize = 15f;
                var iconRect = new RectangleF(
                    delRect.X + (DelSize - iconSize) / 2f,
                    delRect.Y + (DelSize - iconSize) / 2f,
                    iconSize,
                    iconSize);
                DrawTrash(g, iconRect, iconColor);
            }

            if (!hasScroll) return;
            var trackY = Pad + 1f;
            var trackH = Height - Pad * 2 - 2f;
            var thumbH = Math.Max(24f, trackH * Height / (float)contentH);
            var maxScroll = Math.Max(1, MaxScroll);
            var thumbY = trackY + (trackH - thumbH) * (_scroll / (float)maxScroll);
            DrawUtil.FillRound(g, new RectangleF(Width - 7, thumbY, 3, thumbH), 1.5f, Pal.LineStrong);
        }

        /// <summary>按原型 24×24 SVG 坐标绘制垃圾桶轮廓（顶部横线 + 盖、桶身、两条竖线）</summary>
        private static void DrawTrash(Graphics g, RectangleF box, Color color)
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
            // 顶部横线 + 盖子：M4 7h16 / M9 7V4h6v3
            g.DrawLine(pen, X(4f), Y(7f), X(20f), Y(7f));
            g.DrawLines(pen, new[]
            {
                new PointF(X(9f), Y(7f)),
                new PointF(X(9f), Y(4f)),
                new PointF(X(15f), Y(4f)),
                new PointF(X(15f), Y(7f)),
            });
            // 桶身：M6.5 7l.8 12.2A1.5 1.5 0 0 0 8.8 20.5h6.4a1.5 1.5 0 0 0 1.5-1.3L17.5 7
            g.DrawLines(pen, new[]
            {
                new PointF(X(6.5f), Y(7f)),
                new PointF(X(7.3f), Y(19.2f)),
                new PointF(X(8.8f), Y(20.5f)),
                new PointF(X(15.2f), Y(20.5f)),
                new PointF(X(16.7f), Y(19.2f)),
                new PointF(X(17.5f), Y(7f)),
            });
            // 两条竖线：M10 11v5 / M14 11v5
            g.DrawLine(pen, X(10f), Y(11f), X(10f), Y(16f));
            g.DrawLine(pen, X(14f), Y(11f), X(14f), Y(16f));
        }
    }

    /// <summary>
    /// 滚轮路由：WinForms 的 WM_MOUSEWHEEL 只发给焦点控件，
    /// 光标位于密钥列表上时由消息过滤器兜底转交列表滚动。
    /// </summary>
    private sealed class WheelRouter : IMessageFilter
    {
        private const int WM_MOUSEWHEEL = 0x020A;
        private readonly SettingsForm _form;

        public WheelRouter(SettingsForm form)
        {
            _form = form;
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL) return false;
            if (_form.IsDisposed || !_form.Visible || Form.ActiveForm != _form) return false;
            var list = _form._keyList;
            if (!list.Visible || !list.CanScroll) return false;
            if (!list.RectangleToScreen(list.ClientRectangle).Contains(Cursor.Position)) return false;
            var delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            list.ScrollByWheel(delta);
            return true;
        }
    }
}

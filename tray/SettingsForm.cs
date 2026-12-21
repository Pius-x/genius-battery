using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace BloodBarTray;

/// <summary>
/// 设置窗口（自绘无边框圆角 Window + 卡片分区）：采样周期 / 主题 / 开机自启 / 分组 / 多密钥。
/// 编辑草稿副本，保存时校验后写回；取消不改原状态。
/// </summary>
public sealed class SettingsForm : Form
{
    // ---------- 布局常量 ----------
    private const int WinW = 800;
    private const int TitleH = 52;
    private const int FooterH = 60;
    private const int BodyPadX = 18;
    private const int BodyTopPad = 14;
    private const int BodyBottomPad = 10;
    private const int CardGap = 12;
    private const int CardPadX = 16;
    private const int RowH = 36;
    private const int RowGap = 10;
    private const int CardContentTop = 40;
    private const int FieldLabelH = 18;
    private const int FieldLabelGap = 6;
    private const int AdapterRowH = 32;
    private const int CardPadBottom = 12;
    private const int KeyListH = 200;
    private const int CardW = WinW - BodyPadX * 2;
    private const int CardInnerW = CardW - CardPadX * 2;
    private const int CardGeneralH = CardContentTop + RowH * 3 + RowGap * 2 + CardPadBottom;
    private const int CardGroupH = CardContentTop + RowH + RowGap + FieldLabelH + FieldLabelGap + RowH + RowGap + AdapterRowH + CardPadBottom;
    private const int CardKeysH = CardContentTop + KeyListH + CardPadBottom;
    private const int CardGeneralY = TitleH + BodyTopPad;
    private const int CardGroupY = CardGeneralY + CardGeneralH + CardGap;
    private const int CardKeysY = CardGroupY + CardGroupH + CardGap;
    private const int FooterTop = CardKeysY + CardKeysH + BodyBottomPad;
    private const int WinH = FooterTop + FooterH;

    private const string WindowTitle = "血条余额 · 设置";
    private const string FooterHintText = "保存后立即按新配置采样一次";
    private static readonly string[] ThemeValues = { Palette.ThemeSystem, Palette.ThemeLight, Palette.ThemeDark };
    private static readonly string[] ThemeLabels = { "跟随系统", "浅色", "深色" };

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
    private readonly ToolTip _tip = new();
    private readonly WheelRouter _wheelRouter;

    private Palette _pal;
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
    private readonly ToggleSwitch _autoStartToggle = new();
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
    private readonly CheckSquare _showSecretCheck = new() { Text = "显示明文" };
    private readonly FlatButton _btnAddKey = new() { Text = "添加密钥" };
    private readonly FlatButton _btnDelKey = new() { Text = "删除密钥", Kind = FlatButton.ButtonKind.Danger };
    private readonly UiLabel _keyHint = new();

    // ---------- 底栏 ----------
    private readonly UiLabel _footHint = new();
    private readonly FlatButton _btnCancel = new() { Text = "取消" };
    private readonly FlatButton _btnSave = new() { Text = "保存", Kind = FlatButton.ButtonKind.Primary };

    private GroupConfig? CurrentGroup =>
        _groupIdx >= 0 && _groupIdx < _draft.Groups.Count ? _draft.Groups[_groupIdx] : null;

    private KeyConfig? CurrentKey =>
        CurrentGroup is { } g && _keyIdx >= 0 && _keyIdx < g.Keys.Count ? g.Keys[_keyIdx] : null;

    public SettingsForm(AppState state, Action<AppState> onSaved, Action<string>? onThemeChanged = null)
    {
        _draft = Storage.Clone(state);
        Storage.Normalize(_draft);
        _onSaved = onSaved;
        _onThemeChanged = onThemeChanged;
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
        Icon = IconPainter.Create(new ActionState(IconKind.Ok, "63", 63, 63, 315.6, "ok"));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        BuildUi();

        // 初始数据绑定
        _themeSeg.SetSelected(ThemeIndex(_draft.Settings.Theme));
        _autoStartToggle.Checked = Startup.IsEnabled();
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

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
            return cp;
        }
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

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateRoundRegion();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        DrawUtil.InitGraphics(g);
        g.Clear(_pal.Panel);
        DrawTitleBar(g);
        using var sep = new Pen(_pal.Line, 1f);
        g.DrawLine(sep, 0, TitleH, Width, TitleH);
        g.DrawLine(sep, 0, Height - FooterH, Width, Height - FooterH);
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
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }

    // ---------- 构建界面 ----------
    private void BuildUi()
    {
        _btnClose.SetBounds(WinW - 14 - 32, 10, 32, 32);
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
        const int controlX = labelX + labelW + 8; // 102
        const int rightEdge = CardPadX + CardInnerW; // 748
        var y1 = CardContentTop;
        var y2 = y1 + RowH + RowGap;
        var y3 = y2 + RowH + RowGap;

        var lblInterval = MakeLabel("采样周期");
        lblInterval.SetBounds(labelX, y1, labelW, RowH);
        _intervalSelect.SetBounds(controlX, y1, 190, RowH);
        _intervalHint.FontSize = 12.5f;
        _intervalHint.SetBounds(controlX + 190 + 10, y1, rightEdge - (controlX + 190 + 10), RowH);

        var lblTheme = MakeLabel("主题");
        lblTheme.SetBounds(labelX, y2, labelW, RowH);
        _themeSeg.Items = ThemeLabels;
        _themeSeg.SetBounds(controlX, y2, 240, RowH);
        _themeHint.Text = "点选立即生效，同步应用到面板 / 任务栏组件 / 菜单";
        _themeHint.FontSize = 12.5f;
        _themeHint.SetBounds(controlX + 240 + 10, y2, rightEdge - (controlX + 240 + 10), RowH);

        var lblStartup = MakeLabel("开机自启");
        lblStartup.SetBounds(labelX, y3, labelW, RowH);
        _autoStartToggle.SetBounds(controlX, y3 + (RowH - 24) / 2, 44, 24);
        _autoStartHint.Text = "登录 Windows 后自动启动托盘与任务栏组件";
        _autoStartHint.FontSize = 12.5f;
        _autoStartHint.SetBounds(controlX + 44 + 10, y3, rightEdge - (controlX + 44 + 10), RowH);

        _cardGeneral.Controls.AddRange(new Control[]
        {
            lblInterval, _intervalSelect, _intervalHint,
            lblTheme, _themeSeg, _themeHint,
            lblStartup, _autoStartToggle, _autoStartHint,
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

        _autoStartToggle.CheckedChanged += (_, __) =>
        {
            Startup.SetEnabled(_autoStartToggle.Checked);
            var actual = Startup.IsEnabled();
            if (actual == _autoStartToggle.Checked) return;
            _autoStartToggle.Checked = actual;
            _autoStartToggle.Invalidate();
        };
    }

    private void BuildGroupCard()
    {
        _cardGroup.SetBounds(BodyPadX, CardGroupY, CardW, CardGroupH);
        Controls.Add(_cardGroup);

        const int labelX = CardPadX;
        const int labelW = 78;
        const int controlX = labelX + labelW + 8; // 102
        const int rightEdge = CardPadX + CardInnerW; // 748
        var rowY = CardContentTop;
        var gridY = rowY + RowH + RowGap;
        var inputY = gridY + FieldLabelH + FieldLabelGap;
        var adapterY = inputY + RowH + RowGap;
        var colW = (CardInnerW - 10) / 2;
        var col2X = CardPadX + colW + 10;

        var lblGroup = MakeLabel("当前分组");
        lblGroup.SetBounds(labelX, rowY, labelW, RowH);
        _groupSelect.SetBounds(controlX, rowY, 220, RowH);
        const int addW = 96;
        var btnAddX = controlX + 220 + 10;
        var btnDelX = btnAddX + addW + 8;
        _btnAddGroup.SetBounds(btnAddX, rowY, addW, RowH);
        _btnDelGroup.SetBounds(btnDelX, rowY, addW, RowH);

        var lblGname = MakeLabel("分组名", 13f);
        lblGname.SetBounds(CardPadX, gridY, colW, FieldLabelH);
        _gnameInput.SetBounds(CardPadX, inputY, colW, RowH);
        var lblGurl = MakeLabel("Base URL", 13f);
        lblGurl.SetBounds(col2X, gridY, colW, FieldLabelH);
        _gurlInput.SetBounds(col2X, inputY, colW, RowH);

        var lblAdapter = MakeLabel("适配器");
        lblAdapter.SetBounds(labelX, adapterY, labelW, AdapterRowH);
        const int chipW = 64;
        const int chipH = 26;
        _adapterChip.SetBounds(controlX, adapterY + (AdapterRowH - chipH) / 2, chipW, chipH);
        _adapterChip.BackColor = Color.Transparent;
        _adapterChip.Cursor = Cursors.Default;
        _adapterHint.Text = "只读（后续可扩展其它适配器）";
        _adapterHint.FontSize = 12.5f;
        _adapterHint.SetBounds(controlX + chipW + 10, adapterY, rightEdge - (controlX + chipW + 10), AdapterRowH);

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
        var rightX = CardPadX + leftW + 14; // 330
        var rightW = CardInnerW - (leftW + 14); // 418
        const int nameW = 170;
        var secretX = rightX + nameW + 10; // 510
        var secretW = rightW - (nameW + 10); // 238
        var labelY = CardContentTop;
        var inputY = labelY + FieldLabelH + FieldLabelGap;
        var checkY = inputY + RowH + RowGap;
        var actionsY = checkY + 22 + RowGap;
        var hintY = actionsY + RowH + RowGap;

        _keyList.SetBounds(CardPadX, labelY, leftW, KeyListH);

        var lblKname = MakeLabel("密钥名称", 13f);
        lblKname.SetBounds(rightX, labelY, nameW, FieldLabelH);
        _knameInput.SetBounds(rightX, inputY, nameW, RowH);
        var lblKsecret = MakeLabel("Secret", 13f);
        lblKsecret.SetBounds(secretX, labelY, secretW, FieldLabelH);
        _ksecretInput.SetBounds(secretX, inputY, secretW, RowH);
        _ksecretInput.PasswordChar = '•';

        _showSecretCheck.SetBounds(rightX, checkY, 100, 22);
        const int actionW = 96;
        _btnAddKey.SetBounds(rightX, actionsY, actionW, RowH);
        _btnDelKey.SetBounds(rightX + actionW + 8, actionsY, actionW, RowH);

        _keyHint.Text = @"密钥仅保存在本机 %APPDATA%\BloodBarTray\state.json";
        _keyHint.FontSize = 12f;
        _keyHint.SetBounds(rightX, hintY, rightW, 18);

        _cardKeys.Controls.AddRange(new Control[]
        {
            _keyList,
            lblKname, _knameInput, lblKsecret, _ksecretInput,
            _showSecretCheck, _btnAddKey, _btnDelKey, _keyHint,
        });

        _keyList.SelectedIndexChanged += idx =>
        {
            if (_loading || idx < 0) return;
            _keyIdx = idx;
            LoadKey();
        };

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

        _showSecretCheck.CheckedChanged += (_, __) =>
        {
            _ksecretInput.PasswordChar = _showSecretCheck.Checked ? '\0' : '•';
        };

        _btnAddKey.Click += (_, __) => AddKey();
        _btnDelKey.Click += (_, __) => DeleteKey();
    }

    private void BuildFooter()
    {
        _footHint.FontSize = 13f;
        const int saveW = 96;
        const int cancelW = 80;
        var cancelX = WinW - BodyPadX - saveW - 8 - cancelW;
        _footHint.SetBounds(BodyPadX, FooterTop + (FooterH - 24) / 2, cancelX - 12 - BodyPadX, 24);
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
        const float cx = 22f, r = 6.5f;
        var cy = TitleH / 2f;
        using (var track = new Pen(_pal.LineStrong, 2.4f))
            g.DrawEllipse(track, cx - r, cy - r, r * 2, r * 2);
        using (var arc = new Pen(_pal.Green, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(arc, cx - r, cy - r, r * 2, r * 2, -90f, 226.8f);
        using var font = DrawUtil.Font(15.5f, FontStyle.Bold);
        using var brush = new SolidBrush(_pal.Text);
        using var sf = DrawUtil.Typo();
        sf.LineAlignment = StringAlignment.Center;
        g.DrawString(WindowTitle, font, brush, new RectangleF(36, 0, 300, TitleH), sf);
    }

    private void RefreshFooterHint()
    {
        var hasError = !string.IsNullOrEmpty(_errorText);
        _footHint.Text = hasError ? _errorText! : FooterHintText;
        _footHint.Kind = hasError ? UiLabel.Tone.Red : UiLabel.Tone.Muted;
        _footHint.ApplyPalette(_pal);
        _tip.SetToolTip(_footHint, hasError ? _errorText : "");
    }

    private void ShowFooterError(string? error)
    {
        _errorText = error;
        RefreshFooterHint();
    }

    private void UpdateRoundRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using var path = DrawUtil.RoundRect(new RectangleF(0, 0, Width, Height), 12f);
        var old = Region;
        Region = new Region(path);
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

    private void UpdateIntervalHint()
    {
        var idx = _intervalSelect.SelectedIndex;
        var text = idx >= 0 && idx < Storage.Intervals.Length ? IntervalText(idx) : "每 10 分钟";
        _intervalHint.Text = text + "自动采样一次 · 可选 5/10/20/30/60/120 分钟";
        _intervalHint.Invalidate();
    }

    private Color KeyDotColor(string keyId)
    {
        if (!_draft.Latest.TryGetValue(keyId, out var rec) || rec == null || !rec.Ok) return _pal.LineStrong;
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
        _groupIdx = labels.Count == 0 ? -1 : Math.Clamp(select, 0, labels.Count - 1);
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
        _keyIdx = count == 0 ? -1 : Math.Clamp(select, 0, count - 1);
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
        _showSecretCheck.Checked = false;
        _ksecretInput.PasswordChar = '•';
        _knameInput.Enabled = has;
        _ksecretInput.Enabled = has;
        _showSecretCheck.Enabled = has;
        _btnDelKey.Enabled = has;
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
        if (MessageBox.Show(this, "确定删除分组「" + label + "」吗？", "血条余额",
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

    private void DeleteKey()
    {
        var g = CurrentGroup;
        var k = CurrentKey;
        if (g == null || k == null) return;
        var label = string.IsNullOrWhiteSpace(k.Name) ? "未命名" : k.Name;
        if (MessageBox.Show(this, "确定删除密钥「" + label + "」吗？", "血条余额",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        var idx = _keyIdx;
        g.Keys.RemoveAt(idx);
        BindKeys(Math.Min(idx, g.Keys.Count - 1));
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
        if (string.IsNullOrEmpty(_draft.Settings.IconKeyId) || !ids.Contains(_draft.Settings.IconKeyId))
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
        public enum Tone { Muted, Text, Red, Green }

        public Tone Kind = Tone.Muted;
        public float FontSize = 14f;
        public bool Ellipsis = true;
        public StringAlignment Align = StringAlignment.Near;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            using var font = DrawUtil.Font(FontSize);
            var fore = Kind switch
            {
                Tone.Text => Pal.Text,
                Tone.Red => Pal.Red,
                Tone.Green => Pal.Green,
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
            g.DrawString(Title, font, brush, new RectangleF(16, 10, Width - 32, 20), sf);
        }
    }

    /// <summary>自绘按钮（普通 / 主按钮 / 危险 / 关闭）</summary>
    private sealed class FlatButton : ThemedControl
    {
        public enum ButtonKind { Normal, Primary, Danger, Close }

        public ButtonKind Kind = ButtonKind.Normal;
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
                    back = _hover ? Pal.ErrBg : Pal.Panel2;
                    border = _hover ? Pal.ErrBorder : Pal.Line;
                    fore = Pal.Red;
                    break;
                case ButtonKind.Close:
                    back = _hover ? Pal.Red : Color.Transparent;
                    border = Color.Transparent;
                    fore = _hover ? Color.White : Pal.Muted;
                    fontSize = 15f;
                    break;
                default:
                    back = _hover ? Pal.PanelActive : Pal.Panel2;
                    border = Pal.Line;
                    fore = Pal.Text;
                    break;
            }
            if (!Enabled) fore = Color.FromArgb(110, fore);

            var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            if (back.A > 0) DrawUtil.FillRound(g, rect, 6, back);
            if (Kind == ButtonKind.Primary && _hover && Enabled)
                DrawUtil.FillRound(g, rect, 6, Color.FromArgb(24, Color.White));
            if (border.A > 0) DrawUtil.DrawRound(g, rect, 6, border, 1f);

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
            g.DrawString(text, font, brush, new RectangleF(10, 0, Width - 30, Height), sf);

            using var caretFont = DrawUtil.Font(12f);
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

        private const int Pad = 3;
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

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            var outer = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            DrawUtil.FillRound(g, outer, 8, Pal.Panel);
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
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(Items[i], font, brush, r, sf);
            }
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

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            Checked = !Checked;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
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

    /// <summary>自绘复选框（显示明文）</summary>
    private sealed class CheckSquare : ThemedControl
    {
        public event EventHandler? CheckedChanged;
        public bool Checked;

        private bool _hover;

        public CheckSquare()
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

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            Checked = !Checked;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            DrawUtil.InitGraphics(g);
            g.Clear(ParentBg(this, Pal.Panel));
            const float boxSize = 16f;
            var box = new RectangleF(0.5f, (Height - boxSize) / 2f, boxSize, boxSize);
            DrawUtil.FillRound(g, box, 3, Checked ? Pal.Blue : Pal.Panel2);
            DrawUtil.DrawRound(g, box, 3, Checked ? Pal.Blue : Pal.LineStrong, 1f);
            if (Checked)
            {
                using var pen = new Pen(Color.White, 1.8f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                var cx = box.X + boxSize / 2f;
                var cy = box.Y + boxSize / 2f;
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 4.2f, cy + 0.2f),
                    new PointF(cx - 1.2f, cy + 3.2f),
                    new PointF(cx + 4.2f, cy - 3.2f),
                });
            }
            using var font = DrawUtil.Font(13.5f);
            var fore = Enabled ? (_hover ? Pal.Text : Pal.Muted) : Color.FromArgb(100, Pal.Muted);
            using var brush = new SolidBrush(fore);
            using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
            g.DrawString(Text, font, brush, new RectangleF(boxSize + 7, 0, Width - boxSize - 7, Height), sf);
        }
    }

    /// <summary>
    /// 圆角自绘输入框容器：内嵌原生 TextBox（BorderStyle=None），
    /// 负责圆角背景 / 焦点边框 / 主题配色同步。
    /// </summary>
    private sealed class InputBox : ThemedControl
    {
        public event EventHandler? ValueChanged;

        private readonly TextBox _box = new();
        private Color _boxBack = Color.White;

        public InputBox()
        {
            Cursor = Cursors.IBeam;
            TabStop = false;
            _box.BorderStyle = BorderStyle.None;
            _box.AutoSize = false;
            _box.Multiline = false;
            _box.Font = DrawUtil.Font(14f);
            _box.TextChanged += (_, __) => ValueChanged?.Invoke(this, EventArgs.Empty);
            _box.GotFocus += (_, __) => Invalidate();
            _box.LostFocus += (_, __) => Invalidate();
            Controls.Add(_box);
            ApplyPalette(Palette.Dark);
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
            _box.Focus();
            _box.SelectAll();
        }

        public override void ApplyPalette(Palette pal)
        {
            base.ApplyPalette(pal);
            _boxBack = pal.Panel2;
            _box.BackColor = _boxBack;
            _box.ForeColor = Enabled ? pal.Text : pal.Muted;
            LayoutBox();
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            // 用 ReadOnly 代替禁用原生 TextBox，避免系统禁用底色破坏深色主题
            _box.ReadOnly = !Enabled;
            _box.TabStop = Enabled;
            ApplyPalette(Pal);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            LayoutBox();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutBox();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Enabled) _box.Focus();
        }

        private void LayoutBox()
        {
            var h = _box.PreferredHeight;
            var y = Math.Max(1, (Height - h) / 2);
            _box.SetBounds(9, y, Math.Max(10, Width - 18), h);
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
        }
    }

    /// <summary>自绘密钥列表：圆点 + 名称 + 掩码，支持点击选中与滚轮滚动</summary>
    private sealed class KeyListBox : ThemedControl
    {
        public sealed record Item(string Name, string Mask, Color Dot);
        public event Action<int>? SelectedIndexChanged;

        private const int ItemH = 54;
        private const int Pad = 4;

        private List<Item> _items = new();
        private int _selected = -1;
        private int _hover = -1;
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
            _scroll = Math.Clamp(_scroll + step, 0, MaxScroll);
            Invalidate();
        }

        private void ClampScroll()
        {
            _scroll = Math.Clamp(_scroll, 0, MaxScroll);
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

        private int HitTest(int y)
        {
            if (_items.Count == 0) return -1;
            var local = y + _scroll - Pad;
            if (local < 0) return -1;
            var idx = local / ItemH;
            return idx >= 0 && idx < _items.Count ? idx : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var idx = HitTest(e.Y);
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
            Focus();
            var idx = HitTest(e.Y);
            if (idx < 0 || idx == _selected) return;
            _selected = idx;
            Invalidate();
            SelectedIndexChanged?.Invoke(idx);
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
            var rightReserve = hasScroll ? 8f : 0f;
            using var nameFont = DrawUtil.Font(14.5f, FontStyle.Bold);
            using var maskFont = DrawUtil.Font(12f);
            using var textBrush = new SolidBrush(Pal.Text);
            using var mutedBrush = new SolidBrush(Pal.Muted);
            using var sf = DrawUtil.Typo();
            sf.Trimming = StringTrimming.EllipsisCharacter;
            sf.FormatFlags = StringFormatFlags.NoWrap;

            for (var i = 0; i < _items.Count; i++)
            {
                var y = Pad + i * ItemH - _scroll;
                if (y + ItemH < 0 || y > Height) continue;
                var item = _items[i];
                var itemRect = new RectangleF(4, y, Width - 8 - rightReserve, ItemH - 2);
                if (i == _selected) DrawUtil.FillRound(g, itemRect, 6, Pal.PanelActive);
                else if (i == _hover) DrawUtil.FillRound(g, itemRect, 6, Color.FromArgb(16, Pal.Text));

                using (var dot = new SolidBrush(item.Dot))
                    g.FillEllipse(dot, 14, y + (ItemH - 9) / 2f, 9, 9);

                var textX = 32f;
                var textW = itemRect.Right - textX - 4;
                sf.LineAlignment = StringAlignment.Near;
                g.DrawString(item.Name, nameFont, textBrush, new RectangleF(textX, y + 7, textW, 20), sf);
                g.DrawString(item.Mask, maskFont, mutedBrush, new RectangleF(textX, y + 29, textW, 17), sf);
            }

            if (!hasScroll) return;
            var trackY = 6f;
            var trackH = Height - 12f;
            var thumbH = Math.Max(24f, trackH * Height / (float)contentH);
            var maxScroll = Math.Max(1, MaxScroll);
            var thumbY = trackY + (trackH - thumbH) * (_scroll / (float)maxScroll);
            DrawUtil.FillRound(g, new RectangleF(Width - 7, thumbY, 3, thumbH), 1.5f, Pal.LineStrong);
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

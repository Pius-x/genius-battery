using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace BloodBarTray;

/// <summary>设置窗口：采样周期 / 分组（名称、Base URL、适配器）/ 多密钥（名称、secret、掩码）</summary>
public sealed class SettingsForm : Form
{
    private readonly AppState _draft;
    private readonly Action<AppState> _onSaved;
    private readonly Palette _pal;

    private readonly ComboBox _interval = new();
    private readonly ComboBox _groupCombo = new();
    private readonly TextBox _gname = new();
    private readonly TextBox _gurl = new();
    private readonly ListBox _keyList = new();
    private readonly TextBox _kname = new();
    private readonly TextBox _ksecret = new();
    private readonly CheckBox _showSecret = new();
    private bool _loading;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (ReferenceEquals(_pal, Palette.Light)) return;
        // 深色主题下把系统标题栏也切成深色，避免白标题栏配深色内容
        var dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    public SettingsForm(AppState state, Action<AppState> onSaved)
    {
        _draft = Storage.Clone(state);
        Storage.Normalize(_draft);
        _onSaved = onSaved;
        _pal = Palette.Current();

        Text = "血条余额 · 设置";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(720, 506);
        BackColor = _pal.Bg;
        ForeColor = _pal.Text;
        Font = DrawUtil.Font(12f);
        Icon = IconPainter.Create(new ActionState(IconKind.Ok, "63", 63, 63, 315.6, "ok"));

        // 标题
        var h1 = new Label
        {
            Text = "血条余额 · 设置",
            Font = DrawUtil.Font(15f, FontStyle.Bold),
            ForeColor = _pal.Text,
            BackColor = _pal.Bg,
            AutoSize = true,
            Location = new Point(20, 12),
        };
        var sub = new Label
        {
            Text = "采样周期 / 分组（Base URL + 适配器）/ 多密钥",
            Font = DrawUtil.Font(11f),
            ForeColor = _pal.Muted,
            BackColor = _pal.Bg,
            AutoSize = true,
            Location = new Point(20, 36),
        };

        // 采样周期
        var lblInterval = MakeLabel("采样周期", 20, 66);
        StyleCombo(_interval);
        _interval.SetBounds(100, 62, 220, 26);
        foreach (var iv in Storage.Intervals)
            _interval.Items.Add(iv == 60 ? "每 1 小时" : iv == 120 ? "每 2 小时" : "每 " + iv + " 分钟");
        var ivIdx = Array.IndexOf(Storage.Intervals, _draft.Settings.IntervalMin);
        _interval.SelectedIndex = ivIdx >= 0 ? ivIdx : 1;

        // 分组
        var lblGroup = MakeLabel("分组", 20, 104, 44);
        StyleCombo(_groupCombo);
        _groupCombo.SetBounds(100, 100, 260, 26);
        _groupCombo.SelectedIndexChanged += (_, __) =>
        {
            if (_loading) return;
            LoadGroup();
        };
        var btnAddGroup = MakeBtn("新增分组", 372, 100, 90, 26);
        btnAddGroup.Click += (_, __) => AddGroup();
        var btnDelGroup = MakeBtn("删除分组", 468, 100, 90, 26);
        btnDelGroup.Click += (_, __) => DeleteGroup();

        var lblGname = MakeLabel("分组名", 20, 140);
        StyleText(_gname);
        _gname.SetBounds(100, 136, 260, 26);
        _gname.TextChanged += (_, __) =>
        {
            if (_loading) return;
            var g = CurrentGroup;
            if (g == null) return;
            g.Name = _gname.Text;
            var idx = _groupCombo.SelectedIndex;
            if (idx >= 0)
            {
                _loading = true;
                _groupCombo.Items[idx] = string.IsNullOrWhiteSpace(_gname.Text) ? "未命名分组" : _gname.Text;
                _groupCombo.SelectedIndex = idx;
                _loading = false;
            }
        };

        var lblGurl = MakeLabel("Base URL", 20, 176);
        StyleText(_gurl);
        _gurl.SetBounds(100, 172, 260, 26);
        _gurl.TextChanged += (_, __) =>
        {
            if (_loading) return;
            var g = CurrentGroup;
            if (g != null) g.BaseUrl = _gurl.Text;
        };
        var lblAdapter = MakeLabel("适配器", 372, 176, 50);
        var lblAdapterVal = new Label
        {
            Text = "packy",
            ForeColor = _pal.Muted,
            BackColor = _pal.Bg,
            Font = DrawUtil.Font(11f),
            AutoSize = true,
            Location = new Point(430, 179),
        };

        var lblKeys = MakeLabel("密钥", 20, 212, 50);
        _keyList.BackColor = _pal.Panel2;
        _keyList.ForeColor = _pal.Text;
        _keyList.BorderStyle = BorderStyle.FixedSingle;
        _keyList.Font = DrawUtil.Font(12f);
        _keyList.DrawMode = DrawMode.OwnerDrawFixed;
        _keyList.ItemHeight = 22;
        _keyList.DrawItem += KeyList_DrawItem;
        _keyList.SetBounds(20, 234, 680, 120);
        _keyList.SelectedIndexChanged += (_, __) =>
        {
            if (_loading) return;
            LoadKey();
        };

        var lblKname = MakeLabel("密钥名称", 20, 370);
        StyleText(_kname);
        _kname.SetBounds(100, 366, 140, 26);
        _kname.TextChanged += (_, __) =>
        {
            if (_loading) return;
            var k = CurrentKey;
            if (k == null) return;
            k.Name = _kname.Text;
            UpdateKeyItem();
        };

        var lblKsecret = MakeLabel("Secret", 252, 370, 52);
        StyleText(_ksecret);
        _ksecret.PasswordChar = '•';
        _ksecret.UseSystemPasswordChar = false;
        _ksecret.SetBounds(306, 366, 280, 26);
        _ksecret.TextChanged += (_, __) =>
        {
            if (_loading) return;
            var k = CurrentKey;
            if (k == null) return;
            k.Secret = _ksecret.Text;
            UpdateKeyItem();
        };

        _showSecret.Text = "显示明文";
        _showSecret.ForeColor = _pal.Text;
        _showSecret.BackColor = _pal.Bg;
        _showSecret.Font = DrawUtil.Font(11f);
        _showSecret.AutoSize = true;
        _showSecret.Location = new Point(596, 369);
        _showSecret.CheckedChanged += (_, __) =>
        {
            _ksecret.PasswordChar = _showSecret.Checked ? '\0' : '•';
        };

        var btnAddKey = MakeBtn("添加密钥", 100, 404, 90, 26);
        btnAddKey.Click += (_, __) => AddKey();
        var btnDelKey = MakeBtn("删除密钥", 196, 404, 90, 26);
        btnDelKey.Click += (_, __) => DeleteKey();

        var btnCancel = MakeBtn("取消", 524, 464, 80, 28);
        btnCancel.Click += (_, __) => Close();
        var btnSave = MakeBtn("保存", 612, 464, 84, 28);
        btnSave.BackColor = _pal.Blue;
        btnSave.ForeColor = Color.White;
        btnSave.FlatAppearance.BorderSize = 0;
        btnSave.Click += (_, __) => Save();

        Controls.AddRange(new Control[]
        {
            h1, sub, lblInterval, _interval,
            lblGroup, _groupCombo, btnAddGroup, btnDelGroup,
            lblGname, _gname, lblGurl, _gurl, lblAdapter, lblAdapterVal,
            lblKeys, _keyList, lblKname, _kname, lblKsecret, _ksecret, _showSecret,
            btnAddKey, btnDelKey, btnCancel, btnSave,
        });

        BindGroups(0);
    }

    // ---------- 样式辅助 ----------
    private Label MakeLabel(string text, int x, int y, int w = 70)
    {
        return new Label
        {
            Text = text,
            ForeColor = _pal.Muted,
            BackColor = _pal.Bg,
            Font = DrawUtil.Font(12f),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(x, y, w, 22),
        };
    }

    private void StyleText(TextBox tb)
    {
        tb.BackColor = _pal.Panel2;
        tb.ForeColor = _pal.Text;
        tb.BorderStyle = BorderStyle.FixedSingle;
        tb.Font = DrawUtil.Font(12f);
    }

    private void StyleCombo(ComboBox cb)
    {
        cb.FlatStyle = FlatStyle.Flat;
        cb.DropDownStyle = ComboBoxStyle.DropDownList;
        cb.DrawMode = DrawMode.OwnerDrawFixed;
        cb.ItemHeight = 20;
        cb.BackColor = _pal.Panel2;
        cb.ForeColor = _pal.Text;
        cb.Font = DrawUtil.Font(12f);
        cb.DrawItem += Combo_DrawItem;
    }

    private void Combo_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || sender is not ComboBox cb) return;
        var isEdit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        var selected = (e.State & DrawItemState.Selected) != 0;
        using var b = new SolidBrush(isEdit ? _pal.Panel2 : selected ? _pal.PanelActive : _pal.Panel);
        e.Graphics.FillRectangle(b, e.Bounds);
        var text = cb.Items[e.Index]?.ToString() ?? "";
        TextRenderer.DrawText(e.Graphics, text, cb.Font, e.Bounds, _pal.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }

    private void KeyList_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var selected = (e.State & DrawItemState.Selected) != 0;
        using var b = new SolidBrush(selected ? _pal.PanelActive : _pal.Panel2);
        e.Graphics.FillRectangle(b, e.Bounds);
        var text = _keyList.Items[e.Index]?.ToString() ?? "";
        TextRenderer.DrawText(e.Graphics, text, _keyList.Font,
            new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height),
            _pal.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }

    private Button MakeBtn(string text, int x, int y, int w, int h)
    {
        var b = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            BackColor = _pal.Panel2,
            ForeColor = _pal.Text,
            Font = DrawUtil.Font(12f),
            Bounds = new Rectangle(x, y, w, h),
        };
        b.FlatAppearance.BorderColor = _pal.Line;
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = _pal.PanelActive;
        return b;
    }

    // ---------- 数据绑定 ----------
    private GroupConfig? CurrentGroup =>
        _groupCombo.SelectedIndex >= 0 && _groupCombo.SelectedIndex < _draft.Groups.Count
            ? _draft.Groups[_groupCombo.SelectedIndex]
            : null;

    private KeyConfig? CurrentKey =>
        CurrentGroup is { } g && _keyList.SelectedIndex >= 0 && _keyList.SelectedIndex < g.Keys.Count
            ? g.Keys[_keyList.SelectedIndex]
            : null;

    private static string KeyItemText(KeyConfig k)
    {
        var name = string.IsNullOrWhiteSpace(k.Name) ? "未命名" : k.Name;
        var sec = string.IsNullOrEmpty(k.Secret) ? "（未填写）" : Storage.MaskSecret(k.Secret);
        return name + "  ·  " + sec;
    }

    private void BindGroups(int select)
    {
        _loading = true;
        _groupCombo.Items.Clear();
        foreach (var g in _draft.Groups)
            _groupCombo.Items.Add(string.IsNullOrWhiteSpace(g.Name) ? "未命名分组" : g.Name);
        if (_groupCombo.Items.Count == 0) _groupCombo.SelectedIndex = -1;
        else _groupCombo.SelectedIndex = Math.Clamp(select, 0, _groupCombo.Items.Count - 1);
        _loading = false;
        LoadGroup();
    }

    private void LoadGroup()
    {
        _loading = true;
        var g = CurrentGroup;
        var has = g != null;
        _gname.Enabled = has;
        _gurl.Enabled = has;
        _gname.Text = has ? g!.Name : "";
        _gurl.Text = has ? g!.BaseUrl : "";
        _loading = false;
        BindKeys(0);
    }

    private void BindKeys(int select)
    {
        _loading = true;
        _keyList.Items.Clear();
        var g = CurrentGroup;
        if (g != null)
            foreach (var k in g.Keys) _keyList.Items.Add(KeyItemText(k));
        if (g != null && g.Keys.Count > 0)
            _keyList.SelectedIndex = Math.Clamp(select, 0, g.Keys.Count - 1);
        else
            _keyList.SelectedIndex = -1;
        _loading = false;
        LoadKey();
    }

    private void LoadKey()
    {
        _loading = true;
        var k = CurrentKey;
        var has = k != null;
        _kname.Enabled = has;
        _ksecret.Enabled = has;
        _showSecret.Enabled = has;
        _kname.Text = has ? k!.Name : "";
        _ksecret.Text = has ? k!.Secret : "";
        _showSecret.Checked = false;
        _ksecret.PasswordChar = '•';
        _loading = false;
    }

    private void UpdateKeyItem()
    {
        var idx = _keyList.SelectedIndex;
        var k = CurrentKey;
        if (idx < 0 || k == null) return;
        _loading = true;
        _keyList.Items[idx] = KeyItemText(k);
        _keyList.SelectedIndex = idx;
        _loading = false;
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
        _gname.Focus();
        _gname.SelectAll();
    }

    private void DeleteGroup()
    {
        var g = CurrentGroup;
        if (g == null) return;
        var label = string.IsNullOrWhiteSpace(g.Name) ? "未命名分组" : g.Name;
        if (MessageBox.Show(this, "确定删除分组「" + label + "」吗？", "血条余额",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        var idx = _groupCombo.SelectedIndex;
        _draft.Groups.RemoveAt(idx);
        BindGroups(Math.Min(idx, _draft.Groups.Count - 1));
    }

    private void AddKey()
    {
        var g = CurrentGroup;
        if (g == null) return;
        g.Keys.Add(new KeyConfig { Id = Storage.NewId(), Name = "新密钥", Secret = "" });
        BindKeys(g.Keys.Count - 1);
        _kname.Focus();
        _kname.SelectAll();
    }

    private void DeleteKey()
    {
        var g = CurrentGroup;
        var k = CurrentKey;
        if (g == null || k == null) return;
        var label = string.IsNullOrWhiteSpace(k.Name) ? "未命名" : k.Name;
        if (MessageBox.Show(this, "确定删除密钥「" + label + "」吗？", "血条余额",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        var idx = _keyList.SelectedIndex;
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
            MessageBox.Show(this, string.Join("；", errors), "血条余额", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var ivIdx = _interval.SelectedIndex;
        if (ivIdx >= 0) _draft.Settings.IntervalMin = Storage.Intervals[ivIdx];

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
        Storage.Save(_draft);
        _onSaved(_draft);
        Close();
    }
}

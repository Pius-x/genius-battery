using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BloodBarTray;

/// <summary>托盘图标 + 任务栏组件 + 菜单 + 定时采样 + 面板/设置窗的生命周期</summary>
public sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _notify;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _autoStart;
    private readonly ToolStripMenuItem _themeSystem;
    private readonly ToolStripMenuItem _themeLight;
    private readonly ToolStripMenuItem _themeDark;
    private readonly System.Windows.Forms.Timer _timer;

    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 100 };

    // 自动检查更新：启动 5 秒后首次检查，之后每 60 分钟一次
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 5000 };
    private readonly Control _ui;
    private readonly MessageWindow _msgWindow;

    private PopupForm? _popup;
    private DashboardForm? _dashboard;
    private SettingsForm? _settings;
    private TaskbarWidget? _widget;
    private Task? _sampling;
    private bool _resampleRequested;
    private Icon? _icon;
    private bool _widgetVisible = true;
    private bool _exiting;

    // 更新检查状态
    private UpdateInfo? _update;
    private bool _updateChecking;
    private bool _updateDownloading;
    private double _updateProgress;
    internal bool UpdateChecking => _updateChecking;
    private bool _manualCheck;
    private HashSet<string> _activeAlerts = new();
    private string? _updateInstallerPath;

    // 任务栏组件悬停状态
    private long _hoverEnterAt;
    private bool _hoverInWidget;
    private bool _popupHoverOpen;
    private int _hoverOutsideTicks;

    public AppState CurrentState { get; private set; }

    /// <summary>发现的新版本（null = 暂无更新或未检查到）</summary>
    public UpdateInfo? UpdateAvailable => _update;

    public bool UpdateDownloading => _updateDownloading;

    /// <summary>安装包已下载到本地（路径见 _updateInstallerPath）</summary>
    public bool UpdateDownloaded => !string.IsNullOrEmpty(_updateInstallerPath) && File.Exists(_updateInstallerPath);

    /// <summary>下载进度 0..1</summary>
    public double UpdateProgress => _updateProgress;

    /// <summary>更新状态 / 下载进度变化（UI 线程触发，面板刷新更新按钮）</summary>
    public event Action? UpdateChanged;

    public TrayContext()
    {
        CurrentState = Storage.Load();
        Palette.ThemeSetting = CurrentState.Settings.Theme;

        // 用于把后台线程结果安全地转回 UI 线程（构造函数里消息循环尚未启动）
        _ui = new Control();
        _ = _ui.Handle;

        // 接收 Explorer 广播（TaskbarCreated）与第二个实例的「打开设置」消息
        _msgWindow = new MessageWindow();
        _ = _msgWindow.Handle;
        _msgWindow.TaskbarCreated += OnTaskbarCreated;
        _msgWindow.ShowSettingsRequested += () => ShowSettings();

        _notify = new NotifyIcon { Visible = true };
        _menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false };

        var miSettings = new ToolStripMenuItem("设置…");
        miSettings.Click += (_, __) => ShowSettings();
        var miRefresh = new ToolStripMenuItem("立即刷新");
        miRefresh.Click += (_, __) => StartSample();

        _themeSystem = new ToolStripMenuItem("跟随系统");
        _themeLight = new ToolStripMenuItem("浅色");
        _themeDark = new ToolStripMenuItem("深色");
        _themeSystem.Click += (_, __) => SetTheme(Palette.ThemeSystem);
        _themeLight.Click += (_, __) => SetTheme(Palette.ThemeLight);
        _themeDark.Click += (_, __) => SetTheme(Palette.ThemeDark);
        var miTheme = new ToolStripMenuItem("主题");
        miTheme.DropDownItems.AddRange(new ToolStripItem[] { _themeSystem, _themeLight, _themeDark });

        _autoStart = new ToolStripMenuItem("开机自启") { CheckOnClick = false };
        _autoStart.Click += (_, __) =>
        {
            var target = !Startup.IsEnabled();
            var ok = Startup.SetEnabled(target, out var error);
            _autoStart.Checked = Startup.IsEnabled();
            if (!ok)
            {
                MessageBox.Show("开机自启设置失败：" + (string.IsNullOrEmpty(error) ? "未知原因" : error),
                    "Genius Battery", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        var miExit = new ToolStripMenuItem("退出");
        miExit.Click += (_, __) => ExitApp();

        _menu.Items.Add(miTheme);
        _menu.Items.Add(miSettings);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(miRefresh);
        _menu.Items.Add(_autoStart);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(miExit);

        _menu.Opening += (_, __) =>
        {
            _autoStart.Checked = Startup.IsEnabled();
            UpdateThemeChecks();
        };

        ApplyMenuTheme();
        UpdateThemeChecks();

        _notify.ContextMenuStrip = _menu;
        _notify.MouseClick += OnTrayMouseClick;

        _timer = new System.Windows.Forms.Timer();
        _timer.Tick += (_, __) => StartSample();
        _hoverTimer.Tick += HoverTick;

        // 自动检查更新（--preview 截图模式不联网）
        if (!Environment.GetCommandLineArgs().Any(a => a == "--preview"))
        {
            _updateTimer.Tick += (_, __) => OnUpdateTimerTick();
            _updateTimer.Start();
        }

        CreateWidget();

        Apply(CurrentState, bind: false);

        // 首次采样等消息循环启动后在 UI 线程执行（避免构造函数里 await 的续体跑到线程池）
        Application.Idle += OnFirstIdle;
    }

    private void OnFirstIdle(object? sender, EventArgs e)
    {
        Application.Idle -= OnFirstIdle;
        // 启动即显示大面板；没有任何已填 Secret 的密钥时再叠加设置页并聚焦 Secret 输入框
        // （打开设置页不关闭面板：设置页取消 / 保存 / 关闭后仍回到面板）
        ShowDashboard();
        var hasSecret = CurrentState.Groups.Any(g => g.Keys.Any(k => !string.IsNullOrWhiteSpace(k.Secret)));
        if (!hasSecret)
            ShowSettings(focusSecret: true);
        else if (NeedsSample())
            StartSample();
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // ---------- 托盘 / 组件事件 ----------

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        // 托盘左键：与任务栏组件一致，打开大面板
        ShowDashboard();
    }

    private void CreateWidget()
    {
        var w = new TaskbarWidget(() => CurrentState);
        w.HoverStarted += OnWidgetHoverStarted;
        w.HoverEnded += OnWidgetHoverEnded;
        w.Clicked += () => ShowDashboard();
        w.ContextMenuRequested += pt => _menu.Show(pt);
        _widget = w;
        _widgetVisible = CurrentState.Settings.WidgetVisible;
        if (_widgetVisible) w.Attach();
    }

    /// <summary>设置页「组件样式」三项开关：任一项开启即显示组件，三项全关隐藏组件（状态变化时才操作）</summary>
    private void ApplyWidgetVisibility(bool force = false)
    {
        var show = CurrentState.Settings.WidgetVisible;
        if (!force && show == _widgetVisible) return;
        _widgetVisible = show;
        if (show)
        {
            if (_widget == null) CreateWidget();
            else _widget.SetEnabled(true);
            return;
        }

        _widget?.SetEnabled(false);
    }

    private void OnTaskbarCreated()
    {
        try
        {
            // Explorer 重启：托盘图标与嵌入任务栏的组件都会丢，重建
            _notify.Visible = false;
            _notify.Visible = true;
            _popup?.Close();
            _popup = null;
            _widget?.Dispose();
            _widget = null;
            CreateWidget();
            _widget?.UpdateState(CurrentState);
        }
        catch (Exception ex)
        {
            CrashLog.Write("TaskbarCreated", ex);
        }
    }

    private void OnWidgetHoverStarted(Rectangle rect)
    {
        _hoverInWidget = true;
        if (_popupHoverOpen) return;
        _hoverEnterAt = NowMs();
        _hoverOutsideTicks = 0;
        if (!_hoverTimer.Enabled) _hoverTimer.Start();
    }

    private void OnWidgetHoverEnded()
    {
        _hoverInWidget = false;
    }

    private void HoverTick(object? sender, EventArgs e)
    {
        try
        {
            var cursor = Cursor.Position;
            var widgetBounds = _widget != null ? _widget.ScreenBounds : Rectangle.Empty;
            var popupVisible = _popup != null && _popup.Visible;
            var popupBounds = popupVisible ? _popup!.Bounds : Rectangle.Empty;

            if (!_popupHoverOpen)
            {
                if (!_hoverInWidget || !widgetBounds.Contains(cursor))
                {
                    _hoverTimer.Stop();
                    return;
                }

                if (NowMs() - _hoverEnterAt < 150) return;
                ShowHoverPopup(widgetBounds);
                _popupHoverOpen = true;
                _hoverOutsideTicks = 0;
                return;
            }

            // 已展开：光标离开组件与面板超过约 300ms 后收起
            var inside = widgetBounds.Contains(cursor) || popupBounds.Contains(cursor);
            if (inside)
            {
                _hoverOutsideTicks = 0;
                return;
            }

            _hoverOutsideTicks++;
            if (_hoverOutsideTicks < 3) return;
            _hoverTimer.Stop();
            _popupHoverOpen = false;
            if (_popup != null && _popup.Visible) _popup.HideAnimated();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Hover", ex);
        }
    }

    private void ShowHoverPopup(Rectangle widgetBounds)
    {
        var popup = EnsurePopup();
        popup.Bind(CurrentState);
        var screen = Screen.FromRectangle(widgetBounds);
        var size = popup.PrepareForScreen(screen);
        popup.ShowHover(HoverLocation(widgetBounds, screen.Bounds, screen.WorkingArea, size,
            _widget?.IsVertical == true));
    }

    internal static Point HoverLocation(Rectangle widgetBounds, Rectangle bounds, Rectangle wa, Size size,
        bool vertical)
    {
        var w = size.Width;
        var h = size.Height;
        int x, y;
        if (vertical)
        {
            // 竖排任务栏（左/右）：面板出现在任务栏内侧
            var taskbarOnLeft = widgetBounds.Left < bounds.Left + bounds.Width / 2;
            x = taskbarOnLeft ? wa.Left + 8 : wa.Right - w - 8;
            y = MathCompat.Clamp(widgetBounds.Bottom - h, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - h - 8));
        }
        else
        {
            // 横排任务栏（上/下）：面板出现在组件上方（底部任务栏）或下方（顶部任务栏）
            x = MathCompat.Clamp(widgetBounds.Right - w, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - w - 8));
            var taskbarAtTop = widgetBounds.Top < bounds.Top + bounds.Height / 2;
            y = taskbarAtTop ? widgetBounds.Bottom + 8 : widgetBounds.Top - h - 8;
            y = MathCompat.Clamp(y, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - h - 8));
        }

        return new Point(MathCompat.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - w)),
            MathCompat.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - h)));
    }

    // ---------- 主题 ----------

    private void SetTheme(string theme)
    {
        theme = Palette.NormalizeTheme(theme);
        if (CurrentState.Settings.Theme == theme) return;
        CurrentState.Settings.Theme = theme;
        Palette.ThemeSetting = theme;
        try
        {
            Storage.Save(CurrentState);
        }
        catch (Exception ex)
        {
            CrashLog.Write("SaveTheme", ex);
        }

        ApplyThemeToUi(updateSettings: true);
    }

    /// <summary>设置窗内点选主题：立即持久化并刷新其它界面（设置窗自身已刷新）</summary>
    private void OnSettingsThemeChanged(string theme)
    {
        theme = Palette.NormalizeTheme(theme);
        CurrentState.Settings.Theme = theme;
        Palette.ThemeSetting = theme;
        try
        {
            Storage.Save(CurrentState);
        }
        catch (Exception ex)
        {
            CrashLog.Write("SaveTheme", ex);
        }

        ApplyThemeToUi(updateSettings: false);
    }

    private void ApplyThemeToUi(bool updateSettings)
    {
        try
        {
            ApplyMenuTheme();
            UpdateThemeChecks();
            if (_popup != null && _popup.Visible) _popup.Bind(CurrentState);
            if (_dashboard != null && _dashboard.Visible) _dashboard.Bind(CurrentState);
            _widget?.RefreshTheme();
            if (updateSettings) _settings?.SyncTheme(Palette.ThemeSetting);
        }
        catch (Exception ex)
        {
            CrashLog.Write("ApplyTheme", ex);
        }
    }

    private void ApplyMenuTheme()
    {
        var pal = Palette.Current();
        _menu.Renderer = new MenuPaletteRenderer(pal);
        _menu.BackColor = pal.Panel;
        _menu.ForeColor = pal.Text;
    }

    private void UpdateThemeChecks()
    {
        var theme = Palette.ThemeSetting;
        _themeSystem.Checked = theme == Palette.ThemeSystem;
        _themeLight.Checked = theme == Palette.ThemeLight;
        _themeDark.Checked = theme == Palette.ThemeDark;
    }

    // ---------- 状态应用 ----------

    private void Apply(AppState state, bool bind = true)
    {
        // 后台线程（采样续体等）调用时切回 UI 线程
        if (_ui.InvokeRequired)
        {
            try
            {
                _ui.BeginInvoke(new Action(() => Apply(state, bind)));
            }
            catch
            {
            }

            return;
        }

        CurrentState = state;
        CheckAlerts(state);
        var st = Algorithms.ComputeActionState(state);
        var newIcon = IconPainter.Create(st, state.Settings.TrayIconStyle);
        _notify.Icon = newIcon;
        _icon?.Dispose();
        _icon = newIcon;
        var title = st.Title;
        // NotifyIcon.Text 上限 63 字符，超长会抛 ArgumentException
        if (title.Length > 63) title = title.Substring(0, 62) + "…";
        _notify.Text = title;
        _autoStart.Checked = Startup.IsEnabled();
        ScheduleTimer();
        ApplyWidgetVisibility();
        _widget?.UpdateState(state);
        // 面板不可见时不重绘；下次弹出会重新 Bind
        if (bind && _popup != null && _popup.Visible) _popup.Bind(state);
        if (bind && _dashboard != null && _dashboard.Visible) _dashboard.Bind(state);
    }

    private void CheckAlerts(AppState state)
    {
        var active = new HashSet<string>();
        var messages = new List<string>();
        foreach (var alert in Algorithms.Alerts(state))
        {
            var id = alert.Key == null ? "group:" + alert.Group.Id : "key:" + alert.Key.Id;
            active.Add(id);
            if (_activeAlerts.Contains(id)) continue;
            var name = alert.Key?.Name ?? alert.Group.Name;
            messages.Add(name + " 剩余 ¥" + Algorithms.FmtMoney(alert.Usage.Remain));
        }

        _activeAlerts = active;
        if (messages.Count == 0 || !_notify.Visible || Environment.GetCommandLineArgs().Contains("--preview")) return;
        var text = messages[0] + (messages.Count == 1 ? "" : " 等 " + messages.Count + " 项");
        _notify.ShowBalloonTip(5000, "余额不足", text, ToolTipIcon.Warning);
    }

    private void ScheduleTimer()
    {
        _timer.Stop();
        var min = CurrentState.Settings.IntervalMin;
        if (min <= 0) min = 10;
        _timer.Interval = MathCompat.Clamp(min, 1, 120) * 60000;
        _timer.Start();
    }

    private bool NeedsSample()
    {
        var last = CurrentState.LastSampleAt;
        if (last <= 0) return true;
        var intervalMs = (long)Math.Max(1, CurrentState.Settings.IntervalMin) * 60000L;
        return NowMs() - last >= intervalMs;
    }

    // ---------- 采样 ----------

    private void StartSample()
    {
        _ = SafeSampleAsync();
    }

    /// <summary>所有采样入口的统一包装：异常记日志，不让 async void 把进程带崩</summary>
    private async Task SafeSampleAsync()
    {
        try
        {
            await SampleNowAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write("Sample", ex);
        }
    }

    public Task SampleNowAsync()
    {
        if (_sampling != null)
        {
            // 采样在途期间再次触发（如保存设置 / 立即刷新）：本轮结束后按最新状态补采一次
            _resampleRequested = true;
            return _sampling;
        }

        _sampling = RunSampleLoopAsync();
        return _sampling;
    }

    private async Task RunSampleLoopAsync()
    {
        try
        {
            while (true)
            {
                _resampleRequested = false;
                AppState? fresh = null;
                try
                {
                    fresh = await SamplingEngine.SampleAllAsync();
                }
                catch (Exception ex)
                {
                    CrashLog.Write("Sampling", ex);
                }

                if (fresh != null) Apply(fresh);
                if (!_resampleRequested) break;
            }
        }
        finally
        {
            _sampling = null;
        }
    }

    public void SetIconKey(string keyId)
    {
        if (string.IsNullOrEmpty(keyId)) return;
        CurrentState.Settings.IconKeyId = keyId;
        try
        {
            Storage.Save(CurrentState);
        }
        catch (Exception ex)
        {
            CrashLog.Write("SaveIconKey", ex);
        }

        Apply(CurrentState);
    }

    // ---------- 自动检查更新 ----------

    private void OnUpdateTimerTick()
    {
        // 首次 5 秒后检查，之后切到 60 分钟周期
        var period = UpdateChecker.CheckIntervalMinutes * 60000;
        if (_updateTimer.Interval != period) _updateTimer.Interval = period;
        StartUpdateCheck();
    }

    private void StartUpdateCheck(bool manual = false)
    {
        if (_updateDownloading) return;
        _manualCheck |= manual;
        if (_updateChecking) return;
        _updateChecking = true;
        UpdateChanged?.Invoke();
        _ = CheckUpdateAsync();
    }

    private async Task CheckUpdateAsync()
    {
        UpdateInfo? candidate = null;
        var message = "检查更新失败";
        try
        {
            (candidate, message) = await UpdateChecker.CheckResultAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            CrashLog.Write("UpdateCheck", ex);
        }

        PostUi(() =>
        {
            _updateChecking = false;
            if (candidate != null && !_updateDownloading && _updateInstallerPath == null &&
                (_update == null || !IsNotNewer(candidate, _update))) _update = candidate;
            UpdateChanged?.Invoke();
            if (_manualCheck) _dashboard?.ShowFeedback(message);
            _manualCheck = false;
        });
    }

    private static bool IsNotNewer(UpdateInfo candidate, UpdateInfo existing)
    {
        var a = UpdateChecker.ParseVersion(candidate.Version);
        var b = UpdateChecker.ParseVersion(existing.Version);
        if (a == null || b == null) return false;
        return a.CompareTo(b) <= 0;
    }

    /// <summary>点击面板顶栏的更新按钮：未下载则开始下载；已下载则询问是否立即安装</summary>
    public void OnUpdateClicked()
    {
        if (_update == null)
        {
            StartUpdateCheck(true);
            return;
        }

        if (_updateDownloading) return;
        if (UpdateDownloaded)
        {
            ConfirmInstall(_updateInstallerPath!);
            return;
        }

        StartUpdateDownload(_update);
    }

    private void StartUpdateDownload(UpdateInfo info)
    {
        _updateDownloading = true;
        _updateProgress = 0;
        _updateInstallerPath = null;
        UpdateChanged?.Invoke();
        _ = DownloadUpdateAsync(info);
    }

    private async Task DownloadUpdateAsync(UpdateInfo info)
    {
        try
        {
            var path = await UpdateChecker.DownloadAsync(info, p => PostUi(() => SetUpdateProgress(p)))
                .ConfigureAwait(false);
            PostUi(() =>
            {
                _updateDownloading = false;
                _updateProgress = 1;
                _updateInstallerPath = path;
                UpdateChanged?.Invoke();
                ConfirmInstall(path);
            });
        }
        catch (Exception ex)
        {
            CrashLog.Write("UpdateDownload", ex);
            PostUi(() =>
            {
                _updateDownloading = false;
                _updateProgress = 0;
                UpdateChanged?.Invoke();
                ShowMessage("下载更新失败：" + ex.Message + "\n请稍后重试，或到 Release 页面手动下载。", MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            });
        }
    }

    private void SetUpdateProgress(double progress)
    {
        _updateProgress = MathCompat.Clamp(progress, 0.0, 1.0);
        UpdateChanged?.Invoke();
    }

    private void ConfirmInstall(string installerPath)
    {
        var info = _update;
        if (info == null) return;
        var result = ShowMessage("新版本 " + info.Tag + " 已下载完成。\n\n是否立即退出并安装？", MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (result != DialogResult.Yes) return;
        try
        {
            UpdateChecker.LaunchInstaller(installerPath);
        }
        catch (Exception ex)
        {
            CrashLog.Write("UpdateInstall", ex);
            ShowMessage("启动安装程序失败：" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ExitApp();
    }

    private DialogResult ShowMessage(string text, MessageBoxButtons buttons, MessageBoxIcon icon)
    {
        var owner = _dashboard != null && !_dashboard.IsDisposed && _dashboard.Visible
            ? (IWin32Window)_dashboard
            : null;
        return owner != null
            ? MessageBox.Show(owner, text, "Genius Battery", buttons, icon)
            : MessageBox.Show(text, "Genius Battery", buttons, icon);
    }

    /// <summary>后台线程把动作切回 UI 线程（控件可能已随退出销毁）</summary>
    private void PostUi(Action action)
    {
        if (_ui.IsDisposed) return;
        try
        {
            if (_ui.InvokeRequired) _ui.BeginInvoke(action);
            else action();
        }
        catch
        {
            // 退出过程中忽略
        }
    }

    /// <summary>预览截图用：模拟发现新版本（不发网络请求）</summary>
    internal void SetUpdateForPreview(string tag)
    {
        _update = new UpdateInfo(tag, tag.TrimStart('v', 'V'), "", "");
        UpdateChanged?.Invoke();
    }

    // ---------- 面板 / 设置窗 ----------

    private PopupForm EnsurePopup()
    {
        if (_popup == null)
        {
            var popup = new PopupForm(this);
            popup.Hidden += () =>
            {
                _popupHoverOpen = false;
                _hoverTimer.Stop();
            };
            popup.FormClosed += (_, __) =>
            {
                if (ReferenceEquals(_popup, popup)) _popup = null;
            };
            _popup = popup;
        }

        return _popup;
    }

    public void ShowPopup()
    {
        var popup = EnsurePopup();
        popup.Bind(CurrentState);
        var cursor = Cursor.Position;
        var screen = Screen.FromPoint(cursor);
        var wa = screen.WorkingArea;
        var size = popup.PrepareForScreen(screen);
        var w = size.Width;
        var h = size.Height;
        var x = MathCompat.Clamp(cursor.X - w / 2, wa.Left, Math.Max(wa.Left, wa.Right - w));
        var y = MathCompat.Clamp(cursor.Y - h - 12, wa.Top, Math.Max(wa.Top, wa.Bottom - h));
        popup.ShowAnimated(new Point(x, y));
    }

    public PopupForm ShowPopupAt(Point location)
    {
        var popup = EnsurePopup();
        popup.Bind(CurrentState);
        popup.Location = location;
        popup.Show();
        popup.Activate();
        return popup;
    }

    /// <summary>点击任务栏组件打开大面板（紧凑悬停面板先收起）</summary>
    public DashboardForm ShowDashboard()
    {
        if (_ui.InvokeRequired)
        {
            try
            {
                _ui.BeginInvoke(new Action(() => ShowDashboard()));
            }
            catch
            {
            }

            return null!;
        }

        if (_popupHoverOpen || (_popup != null && _popup.Visible))
        {
            _popupHoverOpen = false;
            _hoverTimer.Stop();
            _popup?.HideAnimated();
        }

        if (_dashboard == null)
        {
            var dash = new DashboardForm(this);
            dash.FormClosed += (_, __) =>
            {
                if (ReferenceEquals(_dashboard, dash)) _dashboard = null;
            };
            _dashboard = dash;
        }

        _dashboard.Bind(CurrentState);
        if (!_dashboard.Visible)
        {
            _dashboard.ShowAnimated();
        }
        else
        {
            _dashboard.CancelHideAnimation();
            if (_dashboard.WindowState == FormWindowState.Minimized) _dashboard.WindowState = FormWindowState.Normal;
            _dashboard.Activate();
        }

        return _dashboard;
    }

    public void ShowSettings(bool focusSecret = false, string? groupId = null, string? keyId = null)
    {
        if (_ui.InvokeRequired)
        {
            try
            {
                _ui.BeginInvoke(new Action(() => ShowSettings(focusSecret, groupId, keyId)));
            }
            catch
            {
            }

            return;
        }

        if (_settings != null && !_settings.IsDisposed && _settings.Visible)
        {
            _settings.Activate();
            return;
        }

        var owner = ShowDashboard();
        using var form = new SettingsForm(CurrentState, OnSettingsSaved, OnSettingsThemeChanged,
            OnSettingsTrayIconChanged, focusSecret);
        form.StartPosition = FormStartPosition.CenterParent;
        if (groupId != null) form.Shown += (_, __) => form.EditAlert(groupId, keyId);
        _settings = form;
        try
        {
            form.ShowDialog(owner);
        }
        finally
        {
            _settings = null;
            if (!_exiting) owner.Activate();
        }
    }

    /// <summary>设置页点选托盘图标样式：立即持久化并刷新 NotifyIcon 图标</summary>
    private void OnSettingsTrayIconChanged(string style)
    {
        style = TrayIconStyles.Normalize(style);
        CurrentState.Settings.TrayIconStyle = style;
        try
        {
            Storage.Save(CurrentState);
        }
        catch (Exception ex)
        {
            CrashLog.Write("SaveTrayIcon", ex);
        }

        Apply(CurrentState);
    }

    private void OnSettingsSaved(AppState newState)
    {
        var theme = Palette.NormalizeTheme(newState.Settings.Theme);
        newState.Settings.Theme = theme;
        var themeChanged = Palette.ThemeSetting != theme;
        Palette.ThemeSetting = theme;
        Apply(newState);
        if (themeChanged) ApplyThemeToUi(updateSettings: false);
        StartSample();
    }

    private void ExitApp()
    {
        try
        {
            _exiting = true;
            Application.Idle -= OnFirstIdle;
            _hoverTimer.Stop();
            _timer.Stop();
            _updateTimer.Stop();
            _updateTimer.Dispose();
            _popup?.Close();
            _dashboard?.Close();
            _settings?.Close();
            _widget?.Dispose();
            _msgWindow.Dispose();
            _ui.Dispose();
            _menu.Dispose();
            _notify.Visible = false;
            _notify.Dispose();
            _icon?.Dispose();
        }
        finally
        {
            ExitThread();
        }
    }

    /// <summary>隐藏顶层消息窗：接收 TaskbarCreated 广播与第二实例的唤起消息</summary>
    private sealed class MessageWindow : Form
    {
        private readonly int _taskbarCreatedMsg;
        private readonly int _showSettingsMsg;

        public event Action? TaskbarCreated;
        public event Action? ShowSettingsRequested;

        public MessageWindow()
        {
            _taskbarCreatedMsg = (int)RegisterWindowMessage("TaskbarCreated");
            _showSettingsMsg = (int)RegisterWindowMessage("BloodBarTray_ShowSettings");
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(1, 1);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == _taskbarCreatedMsg)
            {
                TaskbarCreated?.Invoke();
                return;
            }

            if (m.Msg == _showSettingsMsg)
            {
                ShowSettingsRequested?.Invoke();
                return;
            }

            base.WndProc(ref m);
        }
    }
}
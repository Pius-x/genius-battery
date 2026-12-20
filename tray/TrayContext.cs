using System.Windows.Forms;

namespace BloodBarTray;

/// <summary>托盘图标 + 菜单 + 定时采样 + 弹窗/设置的生命周期</summary>
public sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _notify;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _autoStart;
    private readonly System.Windows.Forms.Timer _timer;
    private PopupForm? _popup;
    private SettingsForm? _settings;
    private Task? _sampling;
    private bool _resampleRequested;
    private long _lastPopupHiddenAt;
    private Icon? _icon;

    public AppState CurrentState { get; private set; }

    public TrayContext()
    {
        CurrentState = Storage.Load();

        _notify = new NotifyIcon { Visible = true };
        _menu = new ContextMenuStrip();

        var miOpen = new ToolStripMenuItem("打开面板");
        miOpen.Click += (_, __) => PostToUi(ShowPopup);
        var miSettings = new ToolStripMenuItem("设置…");
        miSettings.Click += (_, __) => PostToUi(ShowSettings);
        var miRefresh = new ToolStripMenuItem("立即刷新");
        miRefresh.Click += async (_, __) => await SampleNowAsync();
        _autoStart = new ToolStripMenuItem("开机自启") { CheckOnClick = false };
        _autoStart.Click += (_, __) =>
        {
            Startup.SetEnabled(!Startup.IsEnabled());
            _autoStart.Checked = Startup.IsEnabled();
        };
        var miExit = new ToolStripMenuItem("退出");
        miExit.Click += (_, __) => ExitApp();

        _menu.Items.Add(miOpen);
        _menu.Items.Add(miSettings);
        _menu.Items.Add(miRefresh);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autoStart);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(miExit);

        var pal = Palette.Current();
        _menu.Renderer = new MenuPaletteRenderer(pal);
        _menu.BackColor = pal.Panel;
        _menu.ForeColor = pal.Text;
        _menu.ShowImageMargin = false;

        _notify.ContextMenuStrip = _menu;
        _notify.MouseClick += OnTrayMouseClick;

        _timer = new System.Windows.Forms.Timer();
        _timer.Tick += async (_, __) => await SampleNowAsync();

        Apply(CurrentState, bind: false);

        if (CurrentState.Groups.Count == 0 || CurrentState.Groups.All(g => g.Keys.Count == 0))
        {
            // 首次运行：引导去设置
            ShowSettings();
        }
        else if (NeedsSample())
        {
            _ = SampleNowAsync();
        }
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static void PostToUi(Action action)
    {
        var ctx = SynchronizationContext.Current;
        if (ctx != null) ctx.Post(_ => action(), null);
        else action();
    }

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        // 点托盘时面板先因失焦隐藏（OnDeactivate → Hide），紧跟着的这次点击不再重新打开
        if (NowMs() - _lastPopupHiddenAt < 350) return;
        ShowPopup();
    }

    // ---------- 状态应用 ----------
    private void Apply(AppState state, bool bind = true)
    {
        CurrentState = state;
        var st = Algorithms.ComputeActionState(state);
        var newIcon = IconPainter.Create(st);
        _notify.Icon = newIcon;
        _icon?.Dispose();
        _icon = newIcon;
        var title = st.Title;
        // NotifyIcon.Text 上限 63 字符，超长会抛 ArgumentException
        if (title.Length > 63) title = title.Substring(0, 62) + "…";
        _notify.Text = title;
        _autoStart.Checked = Startup.IsEnabled();
        ScheduleTimer();
        if (bind) _popup?.Bind(state);
    }

    private void ScheduleTimer()
    {
        _timer.Stop();
        var min = CurrentState.Settings.IntervalMin;
        if (min <= 0) min = 10;
        _timer.Interval = Math.Clamp(min, 1, 120) * 60000;
        _timer.Start();
    }

    private bool NeedsSample()
    {
        var last = CurrentState.LastSampleAt;
        if (last <= 0) return true;
        var intervalMs = (long)Math.Max(1, CurrentState.Settings.IntervalMin) * 60000L;
        return NowMs() - last >= intervalMs;
    }

    // ---------- 操作 ----------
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
                catch
                {
                    // 采样异常不影响托盘存活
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
        try { Storage.Save(CurrentState); } catch { }
        Apply(CurrentState);
    }

    private PopupForm EnsurePopup()
    {
        if (_popup == null)
        {
            var popup = new PopupForm(this);
            popup.Hidden += () => _lastPopupHiddenAt = NowMs();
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
        var wa = Screen.FromPoint(cursor).WorkingArea;
        var w = popup.Width;
        var h = popup.Height;
        var x = Math.Clamp(cursor.X - w / 2, wa.Left, Math.Max(wa.Left, wa.Right - w));
        var y = Math.Clamp(cursor.Y - h - 12, wa.Top, Math.Max(wa.Top, wa.Bottom - h));
        popup.Location = new Point(x, y);
        popup.Show();
        popup.Activate();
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

    public void ShowSettings()
    {
        if (_settings != null && !_settings.IsDisposed && _settings.Visible)
        {
            _settings.Activate();
            return;
        }
        var form = new SettingsForm(CurrentState, OnSettingsSaved);
        _settings = form;
        form.FormClosed += (_, __) =>
        {
            if (ReferenceEquals(_settings, form)) _settings = null;
        };
        form.Show();
        form.Activate();
    }

    private void OnSettingsSaved(AppState newState)
    {
        Apply(newState);
        _ = SampleNowAsync();
    }

    private void ExitApp()
    {
        _timer.Stop();
        _popup?.Close();
        _settings?.Close();
        _menu.Dispose();
        _notify.Visible = false;
        _notify.Dispose();
        _icon?.Dispose();
        ExitThread();
    }
}

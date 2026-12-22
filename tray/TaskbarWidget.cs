using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BloodBarTray;

/// <summary>
/// 任务栏监控组件：贴在 Windows 任务栏上的小指标块（剩余 % + 档位色 + 最近 4 小时累计消耗细线曲线）。
/// 竖向任务栏（148×60）：左列左上「剩余 / %」、左下「今日 / 数值」，右侧曲线区（保持面板图表 300:140 比例并贴底）；
/// 横向任务栏（176×（任务栏高度 - 8））：左侧「剩余」「今日」两列 + 右侧同比例曲线。
/// 曲线按最近 4 小时滑动窗口映射，跨零点合并前一天 + 当天的 history 点，始终铺满曲线区；
/// Y 轴按窗口内 min–max 上下各留 10% 自适应（不从 0 开始），平线 / 单点画在 50% 高度。
/// Win10 直接 SetParent 嵌入 Shell_TrayWnd；Win11 等无法嵌入时退化为贴靠任务栏的 TopMost 悬浮条。
/// </summary>
public sealed class TaskbarWidget : Form
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    private const int GWL_STYLE = -16;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_POPUP = 0x80000000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    // 进程 ID 只读一次：避让其它任务栏组件时每秒都要比对
    private static readonly uint SelfPid = GetSelfPid();

    private static uint GetSelfPid()
    {
        using var p = Process.GetCurrentProcess();
        return (uint)p.Id;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private readonly Func<AppState?> _stateProvider;
    private readonly System.Windows.Forms.Timer _placeTimer = new() { Interval = 1000 };
    private Palette _pal;
    private AppState? _state;
    private bool _vertical;
    private bool _embedded;
    private bool _hover;

    // 上次定位结果（用于避免重复 SetWindowPos 引起闪烁）
    private int _placedX = int.MinValue;
    private int _placedY = int.MinValue;
    private int _placedW;
    private int _placedH;
    private bool _placedEmbedded;
    private bool _taskbarLight;
    private int _lastW;
    private int _lastH;

    /// <summary>供原型截图使用：强制横/竖布局</summary>

    /// <summary>鼠标进入组件（参数为组件的屏幕坐标矩形）</summary>
    public event Action<Rectangle>? HoverStarted;

    /// <summary>鼠标离开组件</summary>
    public event Action? HoverEnded;

    /// <summary>左键点击</summary>
    public event Action? Clicked;

    /// <summary>右键点击（参数为屏幕坐标）</summary>
    public event Action<Point>? ContextMenuRequested;

    public TaskbarWidget(Func<AppState?> stateProvider)
    {
        _stateProvider = stateProvider;
        _taskbarLight = Palette.IsSystemTaskbarLight();
        _pal = Palette.ForTaskbar();
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-10000, -10000);
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        Text = "Genius Battery";
        BackColor = _pal.WidgetBg;
        Cursor = Cursors.Hand;
        _placeTimer.Tick += (_, __) => UpdatePlacement();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateRoundRegion();
    }

    /// <summary>圆角窗口区域：圆角外露出任务栏本身（不再显示方形深色底）</summary>
    private void UpdateRoundRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        var scale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
        using var path = DrawUtil.RoundRect(new RectangleF(0, 0, Width, Height), 5f * scale);
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>显示并贴靠任务栏；重复调用安全</summary>
    public void Attach()
    {
        var state = _stateProvider();
        if (state != null) _state = state;
        if (!Visible) Show();
        _placeTimer.Start();
        UpdatePlacement(force: true);
    }

    /// <summary>设置页「任务栏组件」开关：关闭时停掉定位定时器并隐藏，开启时重新贴靠任务栏</summary>
    public void SetEnabled(bool on)
    {
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => SetEnabled(on))); } catch { }
            return;
        }
        if (on)
        {
            Attach();
            return;
        }
        _placeTimer.Stop();
        _hover = false;
        Visible = false;
    }

    /// <summary>状态变化时刷新显示</summary>
    public void UpdateState(AppState state)
    {
        _state = state;
        if (IsHandleCreated && Visible) Invalidate();
    }

    /// <summary>重新按任务栏主题取色并重绘（组件跟随任务栏深浅，不随应用主题变白）</summary>
    public void RefreshTheme()
    {
        _taskbarLight = Palette.IsSystemTaskbarLight();
        _pal = Palette.ForTaskbar();
        BackColor = _pal.WidgetBg;
        Invalidate();
    }

    /// <summary>组件当前屏幕矩形（嵌入任务栏子窗口后 Form.Bounds 不再是屏幕坐标，统一用 GetWindowRect）</summary>
    public Rectangle ScreenBounds
    {
        get
        {
            if (IsHandleCreated && GetWindowRect(Handle, out var r))
                return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            return Bounds;
        }
    }

    /// <summary>任务栏是否在竖向停靠（左/右）</summary>
    public bool IsVertical => _vertical;

    internal void SetPreviewOrientation(bool vertical)
    {
        _vertical = vertical;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
        HoverStarted?.Invoke(ScreenBounds);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
        HoverEnded?.Invoke();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left) Clicked?.Invoke();
        else if (e.Button == MouseButtons.Right) ContextMenuRequested?.Invoke(Cursor.Position);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        try
        {
            PaintWidget(e.Graphics);
        }
        catch
        {
            // 绘制异常不能连累托盘进程退出
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _placeTimer.Stop();
            _placeTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    // ================= 定位 =================

    private static bool IsWin11 => Environment.OSVersion.Version.Build >= 22000;

    private static Rectangle RectOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return Rectangle.Empty;
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    /// <summary>收集任务栏上其它第三方组件（如 Argus 的 CPU/内存块）的屏幕矩形，放置时避让</summary>
    private static List<Rectangle> OtherComponents(IntPtr hTaskbar)
    {
        var list = new List<Rectangle>();
        GetWindowThreadProcessId(hTaskbar, out var explorerPid);
        EnumChildWindows(hTaskbar, (h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid == explorerPid || pid == SelfPid) return true;
            if (!IsWindowVisible(h)) return true;
            var r = RectOf(h);
            if (r.Width < 24 || r.Height < 24) return true;
            list.Add(r);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private void UpdatePlacement(bool force = false)
    {
        if (!IsHandleCreated) return;
        var hTaskbar = FindWindow("Shell_TrayWnd", null);
        if (hTaskbar == IntPtr.Zero)
        {
            // Explorer 尚未就绪 / 正在重启
            Visible = false;
            return;
        }

        // 任务栏深浅变化（用户切换 Windows 模式）：组件换色
        var taskbarLight = Palette.IsSystemTaskbarLight();
        if (taskbarLight != _taskbarLight)
        {
            _taskbarLight = taskbarLight;
            _pal = Palette.ForTaskbar();
            BackColor = _pal.WidgetBg;
            Invalidate();
        }

        var taskbar = RectOf(hTaskbar);
        var notifyHwnd = FindWindowEx(hTaskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        var notify = RectOf(notifyHwnd);
        if (taskbar.Width <= 0 || taskbar.Height <= 0) return;

        var vertical = taskbar.Height > taskbar.Width;
        var dpi = GetDpiForWindow(hTaskbar);
        if (dpi < 96) dpi = 96;
        var scale = dpi / 96.0;
        int w, h;
        if (vertical)
        {
            // 竖向任务栏：宽度跟随任务栏厚度（当前实测 156-8=148），高度固定 60
            w = Math.Max(36, taskbar.Width - 8);
            h = (int)Math.Round(60 * scale);
        }
        else
        {
            // 横向任务栏：高度跟随任务栏（对齐 Argus 单块），宽度固定 176（随 DPI 缩放）
            w = (int)Math.Round(176 * scale);
            h = Math.Max(32, taskbar.Height - 8);
        }

        // 其他任务栏组件（例如 Argus 的 CPU/内存块）占用的位置：从通知区边缘往远离方向顺延让位
        var obstacles = OtherComponents(hTaskbar);
        int x, y;
        if (vertical)
        {
            x = taskbar.Left + (taskbar.Width - w) / 2;
            y = (notify != Rectangle.Empty ? notify.Top : taskbar.Bottom) - h - 6;
            for (var guard = 0; guard < 16; guard++)
            {
                var rect = new Rectangle(x, y, w, h);
                int? top = null;
                foreach (var ob in obstacles)
                {
                    if (!ob.IntersectsWith(rect)) continue;
                    if (top == null || ob.Top < top) top = ob.Top;
                }
                if (top == null) break;
                y = top.Value - h - 4;
            }
        }
        else
        {
            y = taskbar.Top + (taskbar.Height - h) / 2;
            x = (notify != Rectangle.Empty ? notify.Left : taskbar.Right - 220) - w - 4;
            for (var guard = 0; guard < 16; guard++)
            {
                var rect = new Rectangle(x, y, w, h);
                int? left = null;
                foreach (var ob in obstacles)
                {
                    if (!ob.IntersectsWith(rect)) continue;
                    if (left == null || ob.Left < left) left = ob.Left;
                }
                if (left == null) break;
                x = left.Value - w - 4;
            }
        }
        x = Math.Max(taskbar.Left + 2, Math.Min(taskbar.Right - w - 2, x));
        y = Math.Max(taskbar.Top + 2, Math.Min(taskbar.Bottom - h - 2, y));

        // Win10：嵌入 Shell_TrayWnd（随任务栏显隐，全屏应用不会遮挡）；Win11：贴靠悬浮
        if (!IsWin11 && !_embedded && TryEmbed(hTaskbar))
            _embedded = true;

        var same = !force && _placedEmbedded == _embedded && _placedX == x && _placedY == y && _placedW == w && _placedH == h;
        if (!same)
        {
            if (_embedded)
            {
                var pt = new POINT { X = x, Y = y };
                ScreenToClient(hTaskbar, ref pt);
                SetWindowPos(Handle, IntPtr.Zero, pt.X, pt.Y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                Visible = true;
            }
            else
            {
                SetWindowPos(Handle, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                Visible = true;
            }
            _placedX = x;
            _placedY = y;
            _placedW = w;
            _placedH = h;
            _placedEmbedded = _embedded;
        }

        if (vertical != _vertical || w != _lastW || h != _lastH)
        {
            _vertical = vertical;
            _lastW = w;
            _lastH = h;
            UpdateRoundRegion();
            Invalidate();
        }
    }

    private bool TryEmbed(IntPtr hTaskbar)
    {
        try
        {
            if (!IsHandleCreated) return false;
            var style = GetWindowLongPtr(Handle, GWL_STYLE).ToInt64();
            style = (style & ~(long)WS_POPUP) | WS_CHILD;
            SetWindowLongPtr(Handle, GWL_STYLE, new IntPtr(style));
            SetParent(Handle, hTaskbar);
            return GetParent(Handle) == hTaskbar;
        }
        catch
        {
            return false;
        }
    }

    // ================= 绘制 =================

    /// <summary>曲线长宽比：与面板图表（300×140）保持一致</summary>
    private const float ChartAspect = 300f / 140f;

    private void PaintWidget(Graphics g)
    {
        DrawUtil.InitGraphics(g);
        var pal = _pal;
        var bg = _hover ? pal.WidgetHoverBg : pal.WidgetBg;
        g.Clear(bg);

        // 统一按逻辑像素绘制（96 DPI 基准），随窗口 DPI 缩放，避免高分屏下文字偏小
        var scale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
        var w = Width / scale;
        var h = Height / scale;
        g.ScaleTransform(scale, scale);

        var state = _state;
        string? keyId = state?.Settings.IconKeyId;
        LatestRecord? rec = null;
        if (keyId != null && state != null) state.Latest.TryGetValue(keyId, out rec);

        var text = "—";
        var color = pal.Muted;
        if (keyId != null && rec != null)
        {
            if (!rec.Ok)
            {
                text = "!";
                color = pal.Red;
            }
            else if (rec.Exhausted)
            {
                text = "0%";
                color = pal.Red;
            }
            else if (rec.Pct is double p && rec.Total is double tot && tot > 0)
            {
                var v = MathCompat.Clamp((int)Math.Round(p), 0, 100);
                text = v + "%";
                color = TierColor(v);
            }
        }

        // 今日消耗：成功且有值才显示 +¥xx，失败 / 无数据统一显示 —
        var todayText = "—";
        if (keyId != null && rec != null && rec.Ok && rec.Today is double td)
            todayText = "+¥" + Algorithms.FmtMoney(td);

        // 圆角裁剪，避免绘制超出组件
        var clipState = g.Save();
        using (var clip = DrawUtil.RoundRect(new RectangleF(0, 0, w, h), 5f))
            g.SetClip(clip, CombineMode.Intersect);
        if (_vertical)
            PaintVertical(g, pal, bg, keyId, text, color, todayText, w, h);
        else
            PaintHorizontal(g, pal, bg, keyId, text, color, todayText, w, h);
        g.Restore(clipState);
    }

    /// <summary>竖向任务栏：左上「剩余 / %」、左下「今日 / +¥金额」，右侧曲线区（保持面板比例）</summary>
    private void PaintVertical(Graphics g, Palette pal, Color bg, string? keyId, string text, Color color, string todayText, float w, float h)
    {
        const float padL = 10f, padR = 4f, padT = 4f, padB = 4f;
        using var fLabel = DrawUtil.Font(9.5f);
        using var fBig = DrawUtil.NumFont(15.5f, FontStyle.Bold);
        using var fVal = DrawUtil.NumFont(11.5f, FontStyle.Bold);

        var labelH = HaloHeight(fLabel, "剩余");
        var tValH = HaloHeight(fVal, "+¥00.00");
        var tLabelH = HaloHeight(fLabel, "今日");

        // 左上：剩余 / 百分比
        DrawHaloText(g, "剩余", fLabel, pal.Muted, bg, padL, padT);
        DrawHaloText(g, text, fBig, color, bg, padL, padT + labelH + 1f);

        // 左下：今日 / +¥金额
        var tValY = h - padB - tValH;
        var tLabelY = tValY - 1.5f - tLabelH;
        DrawHaloText(g, "今日", fLabel, pal.Muted, bg, padL, tLabelY);
        DrawHaloText(g, todayText, fVal, pal.Text, bg, padL, tValY);

        // 右侧曲线区：按面板比例尽量放大，贴底（见下方 y 计算）
        var colW = Math.Max(Math.Max(HaloWidth(fLabel, "剩余"), HaloWidth(fBig, text)),
            Math.Max(HaloWidth(fLabel, "今日"), HaloWidth(fVal, todayText)));
        var curveLeft = padL + colW + 6f;
        var availW = w - curveLeft - padR;
        var availH = h - padT - padB;
        var cw = Math.Min(availW, availH * ChartAspect);
        if (cw <= 4f) return;
        var ch = cw / ChartAspect;
        // 曲线区贴底：底边距 3px（顶部留白 18.7px），不再上下居中悬浮
        DrawCurve(g, pal, keyId, color, new RectangleF(curveLeft + (availW - cw) / 2f, h - 3f - ch, cw, ch));
    }

    /// <summary>横向任务栏：左侧两列（剩余、今日，各自上下两行），右侧曲线区（保持面板比例）</summary>
    private void PaintHorizontal(Graphics g, Palette pal, Color bg, string? keyId, string text, Color color, string todayText, float w, float h)
    {
        const float padL = 10f, padR = 4f;
        const float colGap = 10f;
        using var fLabel = DrawUtil.Font(9.5f);
        using var fBig = DrawUtil.NumFont(14.5f, FontStyle.Bold);
        using var fVal = DrawUtil.NumFont(11.5f, FontStyle.Bold);

        var labelH = HaloHeight(fLabel, "剩余");
        var valH = HaloHeight(fBig, "100%");
        var top = (h - (labelH + 1f + valH)) / 2f;

        var col1W = Math.Max(HaloWidth(fLabel, "剩余"), HaloWidth(fBig, text));
        var col2W = Math.Max(HaloWidth(fLabel, "今日"), HaloWidth(fVal, todayText));

        var x = padL;
        DrawHaloText(g, "剩余", fLabel, pal.Muted, bg, x, top);
        DrawHaloText(g, text, fBig, color, bg, x, top + labelH + 1f);
        x += col1W + colGap;
        DrawHaloText(g, "今日", fLabel, pal.Muted, bg, x, top);
        DrawHaloText(g, todayText, fVal, pal.Text, bg, x, top + labelH + 1f);
        x += col2W + 6f;

        var availW = w - x - padR;
        var availH = h - 4f;
        var cw = Math.Min(availW, availH * ChartAspect);
        if (cw <= 4f) return;
        var ch = cw / ChartAspect;
        // 曲线区贴底：底边距 2px（顶部留白 7.2px）
        DrawCurve(g, pal, keyId, color, new RectangleF(w - padR - cw, h - 2f - ch, cw, ch));
    }

    private Color TierColor(int pct) =>
        pct >= 50 ? _pal.Green : pct >= 20 ? _pal.Orange : _pal.Red;

    /// <summary>文字实际字形的宽度（与 DrawHaloText 的路径坐标系一致）</summary>
    private static float HaloWidth(Font font, string text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, PointF.Empty, StringFormat.GenericTypographic);
        return path.GetBounds().Width;
    }

    /// <summary>文字实际字形的高度（与 DrawHaloText 的路径坐标系一致）</summary>
    private static float HaloHeight(Font font, string text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, PointF.Empty, StringFormat.GenericTypographic);
        return path.GetBounds().Height;
    }

    /// <summary>
    /// 文字光晕绘制：先用组件底色描边（2px）再填充，保证背景曲线经过文字背后时仍然清晰；
    /// right &gt; 0 时按右边缘对齐（用于右列）。
    /// </summary>
    private static void DrawHaloText(Graphics g, string text, Font font, Color fore, Color halo, float x, float y, float right = 0f)
    {
        if (string.IsNullOrEmpty(text)) return;

        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, PointF.Empty, StringFormat.GenericTypographic);
        var bounds = path.GetBounds();
        var dx = right > 0f ? right - bounds.Right : x - bounds.Left;
        using (var m = new Matrix())
        {
            m.Translate(dx, y - bounds.Top);
            path.Transform(m);
        }
        using var haloPen = new Pen(halo, 2f) { LineJoin = LineJoin.Round };
        g.DrawPath(haloPen, path);
        using var brush = new SolidBrush(fore);
        g.FillPath(brush, path);
    }

    /// <summary>任务栏组件曲线的时间窗口：最近 4 小时滑窗（只取最近几小时，曲线铺满曲线区）</summary>
    private const double CurveWindowHours = 4.0;

    /// <summary>
    /// 今日累计消耗曲线：2px 线 + 极淡渐变面积；只取最近 4 小时滑动窗口（[现在 − 4h, 现在]）并映射到给定区域宽度，
    /// 窗口跨零点时合并前一天 + 当天的 history 点。
    /// Y 轴自适应（不从 0 开始）：按窗口内 min–max 上下各留 10%，曲线居中占约 83% 高度，不再顶到最上沿；
    /// 窗口内出现更高点时上限自动扩大、曲线整体等比例缩小（不裁剪点）。平线 / 单点画在 50% 高度；无数据只画底部基线。
    /// </summary>
    private void DrawCurve(Graphics g, Palette pal, string? keyId, Color color, RectangleF rect)
    {
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var spanMs = CurveWindowHours * 3600000.0;
        var startMs = nowMs - (long)spanMs;
        var pts = new List<(long T, double V)>();
        if (_state != null && !string.IsNullOrEmpty(keyId) && _state.History.TryGetValue(keyId!, out var byDay))
        {
            var startDay = DateTimeOffset.FromUnixTimeMilliseconds(startMs).LocalDateTime.Date;
            var endDay = DateTimeOffset.FromUnixTimeMilliseconds(nowMs).LocalDateTime.Date;
            for (var d = startDay; d <= endDay; d = d.AddDays(1))
            {
                if (!byDay.TryGetValue(Algorithms.LocalDayKey(d), out var list)) continue;
                foreach (var p in list)
                {
                    if (p.T < startMs || p.T > nowMs) continue;
                    pts.Add((p.T, p.Today));
                }
            }
        }

        var left = rect.Left;
        var right = rect.Right;
        var bottom = rect.Bottom;
        var top = rect.Top;

        using var baseline = new Pen(pal.Line, 1f);
        if (pts.Count == 0)
        {
            g.DrawLine(baseline, left, bottom, right, bottom);
            return;
        }
        pts.Sort((a, b) => a.T.CompareTo(b.T));

        // Y 轴按窗口内 [最小, 最大] 上下各留 10%：曲线始终落在中间约 83%，最高点不贴顶；超界点会把上限拉高 → 等比缩小
        var axis = Algorithms.CurveAxisOf(pts.Select(p => p.V).ToList());
        var single = pts.Count == 1;
        var centerX = (left + right) / 2f;
        var centerY = (top + bottom) / 2f;
        float X(long t) => single
            ? centerX
            : (float)(left + MathCompat.Clamp((t - startMs) / spanMs, 0.0, 1.0) * (right - left));
        float Y(double v) => axis.Flat
            ? centerY
            : (float)(bottom - (v - axis.Lo) / (axis.Hi - axis.Lo) * (bottom - top));

        var poly = pts.Select(p => new PointF(X(p.T), Y(p.V))).ToArray();
        if (poly.Length >= 2)
        {
            using var area = new GraphicsPath();
            area.AddLines(poly);
            area.AddLine(poly[^1], new PointF(poly[^1].X, bottom));
            area.AddLine(new PointF(poly[^1].X, bottom), new PointF(poly[0].X, bottom));
            area.CloseFigure();
            using var grad = new LinearGradientBrush(
                new PointF(0, top), new PointF(0, bottom),
                Color.FromArgb(56, color), Color.FromArgb(8, color));
            g.FillPath(grad, area);
            using var pen = new Pen(Color.FromArgb(210, color), 2f)
            {
                LineJoin = LineJoin.Round,
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };
            g.DrawLines(pen, poly);
        }

        // 端点小圆点
        using var endDot = new SolidBrush(Color.FromArgb(230, color));
        var end = poly[^1];
        g.FillEllipse(endDot, end.X - 2.5f, end.Y - 2.5f, 5f, 5f);
    }
}

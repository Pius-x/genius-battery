using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BloodBarTray;

/// <summary>
/// 任务栏监控组件：贴在 Windows 任务栏上的小指标块（剩余 % + 档位色 + 今日累计消耗 sparkline）。
/// 横向任务栏：宽按内容自适应、高 = 任务栏厚度；竖向任务栏：宽 = 任务栏宽度、竖排布局。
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
        Text = "血条余额";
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
        using var path = DrawUtil.RoundRect(new RectangleF(0, 0, Width, Height), 8f * scale);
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
        var selfPid = (uint)Environment.ProcessId;
        EnumChildWindows(hTaskbar, (h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid == explorerPid || pid == selfPid) return true;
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
            // 竖向任务栏：宽度跟随任务栏厚度（按任务栏实际宽度自适应），竖排内容
            w = Math.Max(36, taskbar.Width - 8);
            h = (int)Math.Round(68 * scale);
        }
        else
        {
            // 横向任务栏：高度跟随任务栏，宽度按内容自适应（随 DPI 缩放）
            w = (int)Math.Round(124 * scale);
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

    private void PaintWidget(Graphics g)
    {
        DrawUtil.InitGraphics(g);
        var pal = _pal;
        g.Clear(pal.WidgetBg);

        // 统一按逻辑像素绘制（96 DPI 基准），随窗口 DPI 缩放，避免高分屏下文字偏小
        var scale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
        var w = Width / scale;
        var h = Height / scale;
        g.ScaleTransform(scale, scale);

        // 圆角底（悬停提亮）：与 Form.Region 圆角一致
        var card = new RectangleF(0f, 0f, w, h);
        DrawUtil.FillRound(g, card, 8f, _hover ? pal.WidgetHoverBg : pal.WidgetBg);

        var state = _state;
        string? keyId = state?.Settings.IconKeyId;
        LatestRecord? rec = null;
        if (keyId != null && state != null) state.Latest.TryGetValue(keyId, out rec);

        int? pct = null;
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
                pct = 0;
                text = "0%";
                color = pal.Red;
            }
            else if (rec.Pct is double p && rec.Total is double tot && tot > 0)
            {
                var v = Math.Clamp((int)Math.Round(p), 0, 100);
                pct = v;
                text = v + "%";
                color = TierColor(v);
            }
        }

        if (_vertical || w < 80)
            PaintVertical(g, pal, keyId, text, color, w, h);
        else
            PaintHorizontal(g, pal, keyId, text, color, w, h);
    }

    private Color TierColor(int pct) =>
        pct >= 50 ? _pal.Green : pct >= 20 ? _pal.Orange : _pal.Red;

    private void PaintHorizontal(Graphics g, Palette pal, string? keyId, string text, Color color, float w, float h)
    {
        var bigSize = h >= 44 ? 16f : 14f;
        using var fLabel = DrawUtil.Font(9.5f);
        using var fBig = DrawUtil.NumFont(bigSize, FontStyle.Bold);
        using var bMuted = new SolidBrush(pal.Muted);
        using var bBig = new SolidBrush(color);
        using var sfLeft = DrawUtil.Typo();

        var labelY = (h - 27) / 2f;
        g.DrawString("剩余", fLabel, bMuted, new RectangleF(9, labelY, 44, 12), sfLeft);
        g.DrawString(text, fBig, bBig, new RectangleF(8, labelY + 10, 58, bigSize + 4), sfLeft);

        var sw = Math.Min(52f, Math.Max(30f, w - 68f));
        var sx = w - sw - 8;
        var sy = 8f;
        var sh = Math.Max(12f, h - 16f);
        DrawSpark(g, pal, keyId, color, new RectangleF(sx, sy, sw, sh));
    }

    private void PaintVertical(Graphics g, Palette pal, string? keyId, string text, Color color, float w, float h)
    {
        using var fLabel = DrawUtil.Font(w < 70 ? 8.5f : 9.5f);
        using var fBig = DrawUtil.NumFont(w < 70 ? 13.5f : 16f, FontStyle.Bold);
        using var bMuted = new SolidBrush(pal.Muted);
        using var bBig = new SolidBrush(color);

        var sparkTop = h - 25f;
        if (w < 70)
        {
            // 窄任务栏：居中竖排（标签 / 大数字 / 迷你曲线）
            using var sfCenter = DrawUtil.Typo(StringAlignment.Center);
            g.DrawString("剩余", fLabel, bMuted, new RectangleF(0, 4, w, 12), sfCenter);
            g.DrawString(text, fBig, bBig, new RectangleF(0, 16, w, 18), sfCenter);
            DrawSpark(g, pal, keyId, color, new RectangleF(5, sparkTop, Math.Max(16f, w - 10f), 19f));
        }
        else
        {
            // 宽任务栏（用户拉宽了竖向任务栏）：左对齐标签 + 大数字，底部放曲线
            using var sfLeft = DrawUtil.Typo();
            g.DrawString("剩余", fLabel, bMuted, new RectangleF(9, 5, w - 18, 12), sfLeft);
            g.DrawString(text, fBig, bBig, new RectangleF(8, 17, w - 16, 22), sfLeft);
            DrawSpark(g, pal, keyId, color, new RectangleF(9, sparkTop, Math.Max(16f, w - 18f), 19f));
        }
    }

    /// <summary>今日累计消耗 sparkline（当天 00:00–24:00 映射到矩形宽度）</summary>
    private void DrawSpark(Graphics g, Palette pal, string? keyId, Color color, RectangleF rect)
    {
        var pts = new List<(double H, double V)>();
        if (_state != null && !string.IsNullOrEmpty(keyId))
        {
            var todayKey = Algorithms.LocalDayKey(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (_state.History.TryGetValue(keyId, out var byDay) && byDay.TryGetValue(todayKey, out var list))
            {
                foreach (var p in list)
                {
                    var d = DateTimeOffset.FromUnixTimeMilliseconds(p.T).LocalDateTime;
                    pts.Add((d.Hour + d.Minute / 60.0, p.Today));
                }
            }
        }

        using var baseline = new Pen(pal.Line, 1f);
        if (pts.Count == 0)
        {
            g.DrawLine(baseline, rect.Left, rect.Bottom - 1, rect.Right, rect.Bottom - 1);
            return;
        }

        var maxV = pts.Max(p => p.V);
        if (maxV <= 0) maxV = 1;
        float X(double h) => (float)(rect.Left + h / 24.0 * rect.Width);
        float Y(double v) => (float)(rect.Bottom - v / maxV * (rect.Height - 2) - 1);

        if (pts.Count == 1)
        {
            using var dot = new SolidBrush(color);
            g.FillEllipse(dot, X(pts[0].H) - 1.8f, Y(pts[0].V) - 1.8f, 3.6f, 3.6f);
            return;
        }

        var poly = pts.Select(p => new PointF(X(p.H), Y(p.V))).ToArray();
        using (var area = new GraphicsPath())
        {
            area.AddLines(poly);
            area.AddLine(poly[^1], new PointF(poly[^1].X, rect.Bottom));
            area.AddLine(new PointF(poly[^1].X, rect.Bottom), new PointF(poly[0].X, rect.Bottom));
            area.CloseFigure();
            using var grad = new LinearGradientBrush(
                new PointF(0, rect.Top), new PointF(0, rect.Bottom),
                Color.FromArgb(56, color), Color.FromArgb(0, color));
            g.FillPath(grad, area);
        }
        using (var pen = new Pen(color, 1.5f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLines(pen, poly);
        using var endDot = new SolidBrush(color);
        g.FillEllipse(endDot, poly[^1].X - 1.8f, poly[^1].Y - 1.8f, 3.6f, 3.6f);
    }
}

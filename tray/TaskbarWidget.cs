using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace BloodBarTray;

/// <summary>
/// 任务栏监控组件：贴在 Windows 任务栏上的小指标块（剩余 % + 档位色 + 最近 4 小时累计消耗细线曲线）。
/// 窗口铺满任务栏厚度（横向任务栏取任务栏高度、竖向任务栏取任务栏宽度），可见底板在窗内四周各留 4 逻辑像素，
/// 内容按任务栏厚度自适应缩放（横向 40 逻辑像素为基准、竖向 120 逻辑像素为基准）；
/// 嵌入任务栏时还会压缩任务按钮区（MSTaskSwWClass）为自己让位，像任务栏自身的一个占位块，而不是浮在任务栏上的卡片。
/// 底板用分层窗口（WS_EX_LAYERED + UpdateLayeredWindow）画半透明浅色块，能和任务栏底色融为一体（与 Argus 一致）。
/// 曲线只取最近 4 小时内的点（跨零点合并前一天 + 当天的 history 点），按数据自身时间范围铺满曲线区（单点居中）；
/// Y 轴按窗口内 min–max 上下各留 10% 自适应（不从 0 开始），平线 / 单点画在 50% 高度。
/// 任务栏太薄 / 太窄放不下曲线时只显示文字、不画曲线。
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

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int Cx, Cy;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint ULW_ALPHA = 0x02;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    // 任务栏组件的几何基准：内容底板在 40 逻辑像素高的横向任务栏 / 120 逻辑像素宽的竖向任务栏下的尺寸
    public const int TileInset = 4; // 底板距窗口四边各 4 逻辑像素
    private const float BaseContentHeightH = 32f; // 40 - 2*4（横向任务栏厚度 40 时底板高）
    private const float BaseContentHeightV = 60f;
    private const float BaseContentWidthH = 176f;
    private const float BaseContentWidthV = 112f; // 120 - 2*4（竖向任务栏厚度 120 时底板宽）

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

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc,
        int crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private readonly Func<AppState?> _stateProvider;
    private readonly System.Windows.Forms.Timer _placeTimer = new() { Interval = 1000 };
    private Palette _pal;
    private AppState? _state;
    private bool _vertical;
    private bool _embedded;
    private bool _hover;
    private bool _preview;          // 预览截图模式：不启用分层窗口，底板用不透明配色画到透明位图上
    private bool _layered;          // 实际使用了分层窗口（逐像素半透明底板）
    private bool _reserved;         // 已压缩任务按钮区为自己让位
    private IntPtr _reservedButtons; // 被压缩的 MSTaskSwWClass 窗口句柄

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
        Render();
    }

    /// <summary>圆角窗口区域：分层窗口由逐像素 alpha 画圆角，不再设 Region；预览模式用不透明底板时保留圆角裁剪</summary>
    private void UpdateRoundRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        if (_layered)
        {
            if (Region != null)
            {
                var old0 = Region;
                Region = null;
                old0.Dispose();
            }
            return;
        }
        var scale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
        using var path = DrawUtil.RoundRect(new RectangleF(0, 0, Width, Height), 5f * scale);
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _layered = !_preview;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 | 0x08000000; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
            if (!_preview) cp.ExStyle |= (int)WS_EX_LAYERED;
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
        ReleaseTaskButtons();
    }

    /// <summary>状态变化时刷新显示</summary>
    public void UpdateState(AppState state)
    {
        _state = state;
        if (IsHandleCreated && Visible) Render();
    }

    /// <summary>重新按任务栏主题取色并重绘（组件跟随任务栏深浅，不随应用主题变白）</summary>
    public void RefreshTheme()
    {
        _taskbarLight = Palette.IsSystemTaskbarLight();
        _pal = Palette.ForTaskbar();
        BackColor = _pal.WidgetBg;
        Render();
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

    /// <summary>预览截图模式：不走分层窗口（DrawToBitmap 直接调用 OnPaint），底板用不透明配色</summary>
    internal void SetPreviewMode()
    {
        _preview = true;
        _layered = false;
    }

    internal void SetPreviewOrientation(bool vertical)
    {
        _preview = true;
        _layered = false;
        _vertical = vertical;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Render();
        HoverStarted?.Invoke(ScreenBounds);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Render();
        HoverEnded?.Invoke();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left) Clicked?.Invoke();
        else if (e.Button == MouseButtons.Right) ContextMenuRequested?.Invoke(Cursor.Position);
    }

    // 分层窗口完全自绘：不擦背景、不在 WM_PAINT 里重画（内容由 Render→UpdateLayeredWindow 提供）
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (_layered) return;
        // 预览模式底板有透明边距：不擦背景，保留透明
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_layered) return;
        try
        {
            PaintWidget(e.Graphics, layered: false);
        }
        catch
        {
            // 绘制异常不能连累托盘进程退出
        }
    }

    /// <summary>刷新显示：分层窗口重绘到 ARGB 位图后 UpdateLayeredWindow；预览/降级模式走 OnPaint</summary>
    private void Render()
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
        if (!_layered)
        {
            Invalidate();
            return;
        }
        try
        {
            using var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                PaintWidget(g, layered: true);
            }
            PresentLayered(bmp);
        }
        catch
        {
            // 分层渲染失败时降级回普通窗口绘制
            _layered = false;
            try
            {
                var ex = GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
                SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(ex & ~(long)WS_EX_LAYERED));
            }
            catch { }
            UpdateRoundRegion();
            Invalidate();
        }
    }

    /// <summary>把 32bpp 预乘 ARGB 位图提交为分层窗口内容（位置/大小已由 SetWindowPos 设定，这里只更新像素）</summary>
    private void PresentLayered(Bitmap bmp)
    {
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) throw new InvalidOperationException("GetDC failed");
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = IntPtr.Zero;
        try
        {
            hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            var old = SelectObject(memDc, hBitmap);
            try
            {
                var size = new SIZE { Cx = bmp.Width, Cy = bmp.Height };
                var src = new POINT();
                var blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = AC_SRC_ALPHA,
                };
                if (!UpdateLayeredWindow(Handle, screenDc, IntPtr.Zero, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA))
                    throw new InvalidOperationException("UpdateLayeredWindow failed");
            }
            finally
            {
                SelectObject(memDc, old);
            }
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _placeTimer.Stop();
            _placeTimer.Dispose();
            ReleaseTaskButtons();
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

    /// <summary>深度优先查找后代窗口（按类名）——任务栏的 MSTaskSwWClass 在 ReBarWindow32 下面，不是 Shell_TrayWnd 的直接子窗口</summary>
    private static IntPtr FindDescendant(IntPtr parent, string className)
    {
        var found = IntPtr.Zero;
        EnumChildWindows(parent, (h, _) =>
        {
            var cls = new System.Text.StringBuilder(64);
            GetClassName(h, cls, cls.Capacity);
            if (cls.ToString() == className)
            {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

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

    /// <summary>
    /// 组件窗口尺寸：铺满任务栏厚度（横向取任务栏高度、竖向取任务栏宽度），内容随厚度缩放。
    /// 横向：厚度基准 40 逻辑 px（底板高 32，宽 176），窗口 = 176·k + 8 × 任务栏高；竖向：厚度基准 120 逻辑 px（底板宽 112，高 60），窗口 = 任务栏宽 × 60·k + 8。
    /// </summary>
    public static Size ComputeWidgetSize(bool vertical, int taskbarWidth, int taskbarHeight, int dpi)
    {
        var scale = (dpi < 96 ? 96 : dpi) / 96.0;
        var inset = 2 * TileInset;
        if (vertical)
        {
            var thick = taskbarWidth / scale;
            var k = MathCompat.Clamp((thick - inset) / BaseContentWidthV, 0.7, 1.4);
            return new Size(taskbarWidth, (int)Math.Round((BaseContentHeightV * k + inset) * scale));
        }
        else
        {
            var thick = taskbarHeight / scale;
            var k = MathCompat.Clamp((thick - inset) / BaseContentHeightH, 0.7, 1.4);
            return new Size((int)Math.Round((BaseContentWidthH * k + inset) * scale), taskbarHeight);
        }
    }

    private void UpdatePlacement(bool force = false)
    {
        if (!IsHandleCreated) return;
        var hTaskbar = FindWindow("Shell_TrayWnd", null);
        if (hTaskbar == IntPtr.Zero)
        {
            // Explorer 尚未就绪 / 正在重启
            Visible = false;
            ReleaseTaskButtons();
            return;
        }

        // 任务栏深浅变化（用户切换 Windows 模式）：组件换色
        var taskbarLight = Palette.IsSystemTaskbarLight();
        if (taskbarLight != _taskbarLight)
        {
            _taskbarLight = taskbarLight;
            _pal = Palette.ForTaskbar();
            BackColor = _pal.WidgetBg;
            Render();
        }

        var taskbar = RectOf(hTaskbar);
        var notifyHwnd = FindWindowEx(hTaskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        var notify = RectOf(notifyHwnd);
        if (taskbar.Width <= 0 || taskbar.Height <= 0) return;

        var vertical = taskbar.Height > taskbar.Width;
        var dpi = (int)GetDpiForWindow(hTaskbar);
        if (dpi < 96) dpi = 96;
        var scale = dpi / 96.0;
        var gap = (int)Math.Round(4 * scale);
        var size = ComputeWidgetSize(vertical, taskbar.Width, taskbar.Height, dpi);
        var w = size.Width;
        var h = size.Height;

        // 其他任务栏组件（例如 Argus 的 CPU/内存块）占用的位置：从通知区边缘往远离方向顺延让位
        var obstacles = OtherComponents(hTaskbar);
        int x, y;
        if (vertical)
        {
            x = taskbar.Left; // 铺满任务栏宽度
            y = (notify != Rectangle.Empty ? notify.Top : taskbar.Bottom) - h - gap;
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
                y = top.Value - h - gap;
            }
        }
        else
        {
            y = taskbar.Top; // 铺满任务栏高度
            x = (notify != Rectangle.Empty ? notify.Left : taskbar.Right - 220) - w - gap;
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
                x = left.Value - w - gap;
            }
        }
        x = Math.Max(taskbar.Left, Math.Min(taskbar.Right - w, x));
        y = Math.Max(taskbar.Top, Math.Min(taskbar.Bottom - h, y));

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
        }

        // 嵌入经典任务栏时压缩任务按钮区为自己让位（与 Argus 一样真正占位，而不是只浮在上面）
        if (_embedded)
            ReserveTaskButtons(hTaskbar, vertical, new Rectangle(x, y, w, h), gap);
        else
            ReleaseTaskButtons();

        if (!same || force) Render();
    }

    /// <summary>
    /// 压缩任务按钮区（MSTaskSwWClass），在通知区与组件之间给自己留出空间；其它第三方组件（如 Argus）的占位保持不变。
    /// </summary>
    private void ReserveTaskButtons(IntPtr hTaskbar, bool vertical, Rectangle widget, int gap)
    {
        var buttons = FindDescendant(hTaskbar, "MSTaskSwWClass");
        if (buttons == IntPtr.Zero) return;
        var bRect = RectOf(buttons);
        if (bRect.Width <= 0 || bRect.Height <= 0) return;

        if (vertical)
        {
            var newH = Math.Max(0, widget.Top - gap - bRect.Top);
            if (newH == bRect.Height) return;
            SetWindowPos(buttons, IntPtr.Zero, 0, 0, bRect.Width, newH, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        else
        {
            var newW = Math.Max(0, widget.Left - gap - bRect.Left);
            if (newW == bRect.Width) return;
            SetWindowPos(buttons, IntPtr.Zero, 0, 0, newW, bRect.Height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        _reserved = true;
        _reservedButtons = buttons;
    }

    /// <summary>恢复任务按钮区（组件关闭/退出/卸载时调用）：恢复到通知区边界，同时保留其它任务栏组件的占位</summary>
    private void ReleaseTaskButtons()
    {
        if (!_reserved) return;
        _reserved = false;
        var buttons = _reservedButtons;
        _reservedButtons = IntPtr.Zero;
        if (buttons == IntPtr.Zero || !IsWindow(buttons)) return;

        var hTaskbar = FindWindow("Shell_TrayWnd", null);
        if (hTaskbar == IntPtr.Zero) return;
        var taskbar = RectOf(hTaskbar);
        var notify = RectOf(FindWindowEx(hTaskbar, IntPtr.Zero, "TrayNotifyWnd", null));
        var bRect = RectOf(buttons);
        if (bRect.Width <= 0 || bRect.Height <= 0) return;
        var vertical = taskbar.Height > taskbar.Width;
        var dpi = (int)GetDpiForWindow(hTaskbar);
        if (dpi < 96) dpi = 96;
        var gap = (int)Math.Round(4 * (dpi / 96.0));
        var obstacles = OtherComponents(hTaskbar);

        if (vertical)
        {
            var edge = notify != Rectangle.Empty ? notify.Top : taskbar.Bottom;
            foreach (var ob in obstacles)
            {
                if (ob.Top > bRect.Top && ob.Top < edge) edge = ob.Top;
            }
            var newH = Math.Max(0, edge - gap - bRect.Top);
            SetWindowPos(buttons, IntPtr.Zero, 0, 0, bRect.Width, newH, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        else
        {
            var edge = notify != Rectangle.Empty ? notify.Left : taskbar.Right;
            foreach (var ob in obstacles)
            {
                if (ob.Left > bRect.Left && ob.Left < edge) edge = ob.Left;
            }
            var newW = Math.Max(0, edge - gap - bRect.Left);
            SetWindowPos(buttons, IntPtr.Zero, 0, 0, newW, bRect.Height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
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

    private void PaintWidget(Graphics g, bool layered)
    {
        DrawUtil.InitGraphics(g);
        // 分层窗口按 alpha 合成：文字用灰度抗锯齿（ClearType 会写死像素 alpha，叠到任务栏上发花）
        if (layered) g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        var pal = _pal;
        // 底板在窗口内四周各留 TileInset 逻辑像素；窗口本身铺满任务栏厚度
        var scale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;
        var w = Width / scale;
        var h = Height / scale;
        g.Clear(Color.Transparent);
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

        var tile = new RectangleF(
            TileInset, TileInset,
            Math.Max(1f, w - 2 * TileInset), Math.Max(1f, h - 2 * TileInset));
        // 内容随任务栏厚度缩放：横向以底板高 32 / 竖向以底板宽 120 为 1 倍基准
        var k = _vertical
            ? MathCompat.Clamp((float)(tile.Width / BaseContentWidthV), 0.7f, 1.4f)
            : MathCompat.Clamp((float)(tile.Height / BaseContentHeightH), 0.7f, 1.4f);
        var radius = 5f * k;

        Color tileFill;
        Color halo;
        if (layered)
        {
            // 半透明底板（与 Argus 同款贴合任务栏）：深色任务栏叠白色、浅色任务栏叠黑色
            tileFill = _taskbarLight
                ? (_hover ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(14, 0, 0, 0))
                : (_hover ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(16, 255, 255, 255));
            halo = Color.Empty; // 分层模式下文字不再描底色光晕（会盖住半透明底板）
        }
        else
        {
            tileFill = _hover ? pal.WidgetHoverBg : pal.WidgetBg;
            halo = tileFill;
        }

        DrawUtil.FillRound(g, tile, radius, tileFill);

        var clipState = g.Save();
        using (var clip = DrawUtil.RoundRect(tile, radius))
            g.SetClip(clip, CombineMode.Intersect);
        g.TranslateTransform(tile.X, tile.Y);
        if (_vertical)
            PaintVertical(g, pal, halo, keyId, text, color, todayText, tile.Width, tile.Height, k);
        else
            PaintHorizontal(g, pal, halo, keyId, text, color, todayText, tile.Width, tile.Height, k);
        g.Restore(clipState);
    }

    /// <summary>竖向任务栏：左上「剩余 / %」、左下「今日 / +¥金额」，右侧曲线区（保持面板比例）</summary>
    private void PaintVertical(Graphics g, Palette pal, Color halo, string? keyId, string text, Color color, string todayText, float w, float h, float k)
    {
        var padL = 10f * k;
        var padR = 4f * k;
        var padT = 4f * k;
        var padB = 4f * k;
        using var fLabel = DrawUtil.Font(9.5f * k);
        using var fBig = DrawUtil.NumFont(15.5f * k, FontStyle.Bold);
        using var fVal = DrawUtil.NumFont(11.5f * k, FontStyle.Bold);

        var labelH = HaloHeight(fLabel, "剩余");
        var tValH = HaloHeight(fVal, "+¥00.00");
        var tLabelH = HaloHeight(fLabel, "今日");

        // 左上：剩余 / 百分比
        DrawHaloText(g, "剩余", fLabel, pal.Muted, halo, padL, padT);
        DrawHaloText(g, text, fBig, color, halo, padL, padT + labelH + 1f * k);

        // 左下：今日 / +¥金额
        var tValY = h - padB - tValH;
        var tLabelY = tValY - 1.5f * k - tLabelH;
        DrawHaloText(g, "今日", fLabel, pal.Muted, halo, padL, tLabelY);
        DrawHaloText(g, todayText, fVal, pal.Text, halo, padL, tValY);

        // 右侧曲线区：按面板比例尽量放大，贴底（见下方 y 计算）；任务栏太窄（组件太小）时不画曲线，只留文字
        var showCurve = w >= 88f;
        if (!showCurve) return;
        var colW = Math.Max(Math.Max(HaloWidth(fLabel, "剩余"), HaloWidth(fBig, text)),
            Math.Max(HaloWidth(fLabel, "今日"), HaloWidth(fVal, todayText)));
        var curveLeft = padL + colW + 6f * k;
        var availW = w - curveLeft - padR;
        var availH = h - padT - padB;
        var cw = Math.Min(availW, availH * ChartAspect);
        if (cw < 28f) return;
        var ch = cw / ChartAspect;
        if (ch < 12f) return;
        // 曲线区贴底：底边距 3px（顶部留白 18.7px），不再上下居中悬浮
        DrawCurve(g, pal, keyId, color, new RectangleF(curveLeft + (availW - cw) / 2f, h - 3f * k - ch, cw, ch));
    }

    /// <summary>横向任务栏：左侧两列（剩余、今日，各自上下两行），右侧曲线区（保持面板比例）</summary>
    private void PaintHorizontal(Graphics g, Palette pal, Color halo, string? keyId, string text, Color color, string todayText, float w, float h, float k)
    {
        var padL = 10f * k;
        var padR = 4f * k;
        var colGap = 10f * k;
        using var fLabel = DrawUtil.Font(9.5f * k);
        using var fBig = DrawUtil.NumFont(14.5f * k, FontStyle.Bold);
        using var fVal = DrawUtil.NumFont(11.5f * k, FontStyle.Bold);

        var labelH = HaloHeight(fLabel, "剩余");
        var valH = HaloHeight(fBig, "100%");
        var top = (h - (labelH + 1f * k + valH)) / 2f;

        var col1W = Math.Max(HaloWidth(fLabel, "剩余"), HaloWidth(fBig, text));
        var col2W = Math.Max(HaloWidth(fLabel, "今日"), HaloWidth(fVal, todayText));

        var x = padL;
        DrawHaloText(g, "剩余", fLabel, pal.Muted, halo, x, top);
        DrawHaloText(g, text, fBig, color, halo, x, top + labelH + 1f * k);
        x += col1W + colGap;
        DrawHaloText(g, "今日", fLabel, pal.Muted, halo, x, top);
        DrawHaloText(g, todayText, fVal, pal.Text, halo, x, top + labelH + 1f * k);
        x += col2W + 6f * k;

        // 任务栏太薄（组件太小）时不画曲线，只留文字
        if (h < 26f) return;
        var availW = w - x - padR;
        var availH = h - 4f * k;
        var cw = Math.Min(availW, availH * ChartAspect);
        if (cw < 28f) return;
        var ch = cw / ChartAspect;
        if (ch < 12f) return;
        // 曲线区贴底：底边距 2px（顶部留白 7.2px）
        DrawCurve(g, pal, keyId, color, new RectangleF(w - padR - cw, h - 2f * k - ch, cw, ch));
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
        if (halo.A > 0)
        {
            using var haloPen = new Pen(halo, 2f) { LineJoin = LineJoin.Round };
            g.DrawPath(haloPen, path);
        }
        using var brush = new SolidBrush(fore);
        g.FillPath(brush, path);
    }

    /// <summary>任务栏组件曲线的时间窗口：最近 4 小时滑窗（只取最近几小时，曲线铺满曲线区）</summary>
    private const double CurveWindowHours = 4.0;

    /// <summary>
    /// 今日累计消耗曲线：2px 线 + 极淡渐变面积；只取最近 4 小时滑动窗口（[现在 − 4h, 现在]）内的点，
    /// 窗口跨零点时合并前一天 + 当天的 history 点。
    /// 有数据的点按自身时间范围铺满曲线区（而不是按 4 小时窗口靠右对齐）：前面没有采样时曲线居中铺开，
    /// 不会挤在最右边成一竖条；只有一个点 / 时间跨度不足 1 秒时画在水平中央。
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
        var dataStart = pts[0].T;
        var dataSpan = pts[^1].T - dataStart;
        var single = pts.Count == 1 || dataSpan <= 0;
        var centerX = (left + right) / 2f;
        var centerY = (top + bottom) / 2f;
        // 点按自身时间范围铺满曲线区（居中）；数据太少时曲线区居中并列
        float X(long t) => single
            ? centerX
            : (float)(left + MathCompat.Clamp((double)(t - dataStart) / dataSpan, 0.0, 1.0) * (right - left));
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

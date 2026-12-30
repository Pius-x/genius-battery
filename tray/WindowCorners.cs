using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace BloodBarTray;

/// <summary>
/// 无边框圆角窗口的四角抗锯齿覆盖层。
/// Win32 窗口 Region 是 1bpp 硬裁剪（Win10 也没有系统级圆角抗锯齿），圆角在屏幕上会露出像素阶梯。
/// 这里在窗口四角各叠一个点击穿透的分层小窗（WS_EX_LAYERED + UpdateLayeredWindow），
/// 按主窗口同一套圆角边框 / 面板 / 高光逐像素 alpha 重绘，把 Region 的阶梯角盖掉。
/// 只覆盖四角（半径 + 1px 的方块）；主窗口 Region 由 BuildCornerRegion 把四角圆弧内缩 1.5px，
/// 保证硬裁剪像素不会露出圆角外侧。覆盖层创建失败时自动退回（主窗口 Region 只略收角，不影响使用）。
/// </summary>
internal sealed class WindowCorners : IDisposable
{
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int SWP_NOACTIVATE = 0x0010;
    private const int SWP_NOZORDER = 0x0004;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const uint ULW_ALPHA = 0x00000002;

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
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private readonly Form _owner;
    private readonly PatchForm[] _patches = new PatchForm[4];
    private readonly Bitmap?[] _bitmaps = new Bitmap?[4];
    private Color _border, _panel, _glow;
    private float _radiusPx;
    private float _scale = 1f;
    private int _patchSize;
    private float _opacity = 1f;
    private bool _rendered;
    private bool _disposed;

    public WindowCorners(Form owner)
    {
        _owner = owner;
        for (var i = 0; i < 4; i++) _patches[i] = new PatchForm(owner, i);
        _owner.LocationChanged += OnOwnerGeometryChanged;
        _owner.SizeChanged += OnOwnerGeometryChanged;
        _owner.VisibleChanged += OnOwnerGeometryChanged;
        _owner.FormClosed += OnOwnerFormClosed;
    }

    /// <summary>
    /// 主窗口圆角 Region：直边贴窗口外缘，四角圆弧半径比理想圆角内缩 inset（约 1.5 逻辑 px）。
    /// 这样 Region 是 1bpp 硬裁剪时，所有被包含的像素都严格落在理想圆角内部（不会被半透明补丁露出硬边），
    /// 缺掉的那圈角由四角分层补丁逐像素 alpha 补齐，得到真正的抗锯齿圆角。
    /// </summary>
    public static Region BuildCornerRegion(int width, int height, float radiusPx, float scale)
    {
        var inset = Math.Max(1.5f, scale * 1.5f);
        var r = Math.Max(0f, radiusPx);
        var ri = Math.Max(0.1f, r - inset);
        if (width <= 0 || height <= 0) return new Region();
        var x = 0f;
        var y = 0f;
        var right = (float)width;
        var bottom = (float)height;
        using var path = new GraphicsPath();
        path.AddLine(x + r, y, right - r, y);
        // 右上角
        path.AddLine(right - r, y, right - r, y + inset);
        path.AddArc(right - r - ri, y + r - ri, ri * 2f, ri * 2f, 270f, 90f);
        path.AddLine(right - inset, y + r, right, y + r);
        // 右下角
        path.AddLine(right, bottom - r, right - inset, bottom - r);
        path.AddArc(right - r - ri, bottom - r - ri, ri * 2f, ri * 2f, 0f, 90f);
        path.AddLine(right - r, bottom - inset, right - r, bottom);
        // 左下角
        path.AddLine(right - r, bottom, x + r, bottom);
        path.AddLine(x + r, bottom, x + r, bottom - inset);
        path.AddArc(x + r - ri, bottom - r - ri, ri * 2f, ri * 2f, 90f, 90f);
        path.AddLine(x + inset, bottom - r, x, bottom - r);
        // 左上角
        path.AddLine(x, y + r, x + inset, y + r);
        path.AddArc(x + r - ri, y + r - ri, ri * 2f, ri * 2f, 180f, 90f);
        path.AddLine(x + r, y + inset, x + r, y);
        path.CloseFigure();
        return new Region(path);
    }

    /// <summary>
    /// 宿主每次 OnPaint 调用：配色 / 圆角变化时重绘四角，并同步位置与显隐。
    /// radiusLogical / scale 与 DrawWindowFrame 的入参同口径（物理圆角 = radiusLogical × scale）。
    /// </summary>
    public void Apply(Color border, Color panel, Color glow, float radiusLogical, float scale)
    {
        if (_disposed) return;
        try
        {
            var radiusPx = radiusLogical * scale;
            var dirty = !_rendered || border != _border || panel != _panel || glow != _glow
                        || Math.Abs(radiusPx - _radiusPx) > 0.01f || Math.Abs(scale - _scale) > 0.001f;
            if (dirty)
            {
                _border = border;
                _panel = panel;
                _glow = glow;
                _radiusPx = radiusPx;
                _scale = scale;
                _patchSize = (int)Math.Ceiling(radiusPx) + 1;
                RenderAll();
                _rendered = true;
            }

            SyncPosition();
        }
        catch
        {
            // 覆盖层失败不影响主窗口（硬裁剪圆角仍可用）
            Dispose();
        }
    }

    /// <summary>同步四角覆盖层透明度（宿主窗口做淡入 / 淡出动画时调用；0..1）</summary>
    public void SetOpacity(float opacity)
    {
        if (_disposed) return;
        opacity = MathCompat.Clamp(opacity, 0f, 1f);
        if (Math.Abs(opacity - _opacity) < 0.004f) return;
        _opacity = opacity;
        if (!_rendered) return;
        for (var i = 0; i < 4; i++)
        {
            var bmp = _bitmaps[i];
            if (bmp != null) Present(_patches[i].Handle, bmp, _opacity);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.LocationChanged -= OnOwnerGeometryChanged;
        _owner.SizeChanged -= OnOwnerGeometryChanged;
        _owner.VisibleChanged -= OnOwnerGeometryChanged;
        _owner.FormClosed -= OnOwnerFormClosed;
        for (var i = 0; i < 4; i++)
        {
            try
            {
                _bitmaps[i]?.Dispose();
                _bitmaps[i] = null;
            }
            catch
            {
                // 退出时忽略
            }
        }

        foreach (var p in _patches)
        {
            try
            {
                p.Hide();
                p.Dispose();
            }
            catch
            {
                // 退出时忽略
            }
        }
    }

    private void OnOwnerGeometryChanged(object? sender, EventArgs e) => SyncPosition();

    private void OnOwnerFormClosed(object? sender, FormClosedEventArgs e) => Dispose();

    /// <summary>渲染四个角的圆角边框补丁（依配色 / 圆角重绘），并更新到各自分层窗口</summary>
    private void RenderAll()
    {
        for (var i = 0; i < 4; i++)
        {
            var p = _patches[i];
            _bitmaps[i]?.Dispose();
            _bitmaps[i] = RenderCorner(i);
            p.ShowInTaskbar = false;
            if (!p.Visible) p.Show();
            Present(p.Handle, _bitmaps[i]!, _opacity);
        }
    }

    /// <summary>渲染单个角的圆角边框位图：透明底 → 外圆角矩形填边框色 → 内缩圆角矩形填面板色 → 高光描边</summary>
    private Bitmap RenderCorner(int corner)
    {
        var s = _patchSize;
        var w = _owner.Width;
        var h = _owner.Height;
        const int samples = 4;
        using var surface = new Bitmap(s * samples, s * samples, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(surface);
        g.ScaleTransform(samples, samples);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);
        // 把整窗圆角矩形平移到本角补丁的坐标系（只画落在补丁范围内的部分）
        var dx = corner == 1 || corner == 3 ? s - w : 0f;
        var dy = corner == 2 || corner == 3 ? s - h : 0f;
        g.TranslateTransform(dx, dy);

        using (var outer = DrawUtil.RoundRect(new RectangleF(0, 0, w, h), _radiusPx))
        using (var b = new SolidBrush(_border))
            g.FillPath(b, outer);

        var bw = _scale;
        using (var inner = DrawUtil.RoundRect(new RectangleF(bw, bw, w - 2f * bw, h - 2f * bw),
                   Math.Max(0f, _radiusPx - bw)))
        using (var b = new SolidBrush(_panel))
            g.FillPath(b, inner);

        if (_glow.A > 0)
        {
            using var glowPath = DrawUtil.RoundRect(new RectangleF(2f * bw, 2f * bw, w - 4f * bw, h - 4f * bw),
                Math.Max(0f, _radiusPx - 2f * bw));
            using var gp = new Pen(_glow, bw);
            g.DrawPath(gp, glowPath);
        }

        var result = new Bitmap(s, s, PixelFormat.Format32bppPArgb);
        using var target = Graphics.FromImage(result);
        target.InterpolationMode = InterpolationMode.HighQualityBicubic;
        target.PixelOffsetMode = PixelOffsetMode.HighQuality;
        target.DrawImage(surface, new Rectangle(0, 0, s, s), 0, 0, surface.Width, surface.Height, GraphicsUnit.Pixel);
        return result;
    }

    /// <summary>把四角补丁移到宿主窗口对应的角上，并随宿主显隐 / 最小化同步</summary>
    private void SyncPosition()
    {
        if (_disposed || !_rendered) return;
        try
        {
            var visible = _owner.IsHandleCreated && _owner.Visible && _owner.WindowState != FormWindowState.Minimized;
            if (!visible)
            {
                foreach (var p in _patches)
                    if (p.Visible)
                        p.Hide();
                return;
            }

            var b = _owner.Bounds;
            var s = _patchSize;
            for (var i = 0; i < 4; i++)
            {
                var p = _patches[i];
                if (!p.Visible)
                {
                    p.Show();
                    Present(p.Handle, _bitmaps[i]!, _opacity);
                }

                var x = i == 1 || i == 3 ? b.Right - s : b.Left;
                var y = i == 2 || i == 3 ? b.Bottom - s : b.Top;
                var topmost = _owner.TopMost;
                var order = topmost ? new IntPtr(-1) : IntPtr.Zero;
                SetWindowPos(p.Handle, order, x, y, s, s,
                    (uint)(topmost ? SWP_NOACTIVATE : SWP_NOACTIVATE | SWP_NOZORDER));
            }
        }
        catch
        {
            // 位置同步失败时不打断宿主绘制
        }
    }

    private static void Present(IntPtr hwnd, Bitmap bmp, float opacity)
    {
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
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
                    SourceConstantAlpha = (byte)Math.Round(255 * MathCompat.Clamp(opacity, 0f, 1f)),
                    AlphaFormat = AC_SRC_ALPHA,
                };
                UpdateLayeredWindow(hwnd, screenDc, IntPtr.Zero, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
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

    /// <summary>角补丁窗口：无边框、点击穿透、不抢焦点、分层内容由 UpdateLayeredWindow 提供</summary>
    private sealed class PatchForm : Form
    {
        public PatchForm(Form owner, int corner)
        {
            Corner = corner;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ControlBox = false;
            MinimizeBox = false;
            MaximizeBox = false;
            Text = "";
            Size = new Size(1, 1);
            BackColor = Color.Black;
            TopMost = owner.TopMost;
            Owner = owner;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        }

        public int Corner { get; }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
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

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // 内容完全由 UpdateLayeredWindow 提供
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // 内容完全由 UpdateLayeredWindow 提供
        }
    }
}
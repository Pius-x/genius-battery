using System.Diagnostics;

namespace BloodBarTray;

/// <summary>
/// 无边框窗口的弹出 / 收起动画：淡入淡出 + 轻微纵向滑动（ease-out cubic）。
/// 由 15ms 定时器驱动，不阻塞消息循环；通过 Opacity 回调把同一透明度同步到 WindowCorners 四角补丁。
/// </summary>
internal sealed class WindowAnimator : IDisposable
{
    private readonly Form _form;
    private readonly Action<float>? _onOpacity;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly Stopwatch _clock = new();
    private Point _fromLoc;
    private Point _toLoc;
    private float _fromOpacity = 1f;
    private float _toOpacity = 1f;
    private int _durationMs = 180;
    private Action? _done;
    private bool _disposed;

    public WindowAnimator(Form form, Action<float>? onOpacity = null)
    {
        _form = form;
        _onOpacity = onOpacity;
        _timer.Tick += (_, __) => Tick();
    }

    /// <summary>当前动画透明度（0..1）</summary>
    public float Opacity { get; private set; } = 1f;

    public bool IsAnimating => _timer.Enabled;

    /// <summary>当前是否正在播放收起动画</summary>
    public bool IsHiding { get; private set; }

    /// <summary>在指定目标位置弹出：从目标下方 slideY 处淡入并滑到目标位置</summary>
    public void ShowAt(Point target, int slideY = 10, int durationMs = 180, Action? done = null, bool activate = true)
    {
        if (_disposed) return;
        _timer.Stop();
        IsHiding = false;
        SetOpacity(0f);
        var from = new Point(target.X, target.Y + slideY);
        _form.Location = from;
        _form.Show();
        if (activate) _form.Activate();
        Start(from, target, 0f, 1f, durationMs, done);
    }

    /// <summary>用于 StartPosition = CenterScreen 的窗口：先以透明度 0 显示（由 WinForms 居中），再按实际位置淡入滑入</summary>
    public void ShowCentered(int slideY = 10, int durationMs = 180, Action? done = null)
    {
        if (_disposed) return;
        _timer.Stop();
        IsHiding = false;
        SetOpacity(0f);
        _form.Show();
        var target = _form.Location;
        var from = new Point(target.X, target.Y + slideY);
        _form.Location = from;
        _form.Activate();
        Start(from, target, 0f, 1f, durationMs, done);
    }

    /// <summary>收起：从当前位置淡出并向下滑动 slideY，结束后隐藏窗口并还原位置与透明度</summary>
    public void PlayOut(int slideY = 8, int durationMs = 130, Action? done = null)
    {
        if (_disposed || !_form.Visible) return;
        _timer.Stop();
        IsHiding = true;
        var from = _form.Location;
        var to = new Point(from.X, from.Y + slideY);
        Start(from, to, Opacity, 0f, durationMs, done);
    }

    /// <summary>取消正在播放的收起动画并恢复窗口（再次点击任务栏按钮 / 托盘时用）</summary>
    public void SnapVisible()
    {
        if (_disposed || !IsHiding) return;
        _timer.Stop();
        _done = null;
        IsHiding = false;
        _form.Location = _fromLoc;
        SetOpacity(1f);
    }

    /// <summary>立即停止动画（不触发完成回调）；用于窗口关闭 / 退出</summary>
    public void Stop()
    {
        _timer.Stop();
        _done = null;
        IsHiding = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
    }

    private void Start(Point from, Point to, float fromOpacity, float toOpacity, int durationMs, Action? done)
    {
        _fromLoc = from;
        _toLoc = to;
        _fromOpacity = fromOpacity;
        _toOpacity = toOpacity;
        _durationMs = Math.Max(1, durationMs);
        _done = done;
        _clock.Restart();
        _timer.Start();
    }

    private void SetOpacity(float opacity)
    {
        opacity = MathCompat.Clamp(opacity, 0f, 1f);
        Opacity = opacity;
        try { _form.Opacity = opacity; } catch { }
        _onOpacity?.Invoke(opacity);
    }

    private void Tick()
    {
        try
        {
            var p = MathCompat.Clamp((float)_clock.ElapsedMilliseconds / _durationMs, 0f, 1f);
            var ease = 1f - (1f - p) * (1f - p) * (1f - p); // ease-out cubic
            SetOpacity(_fromOpacity + (_toOpacity - _fromOpacity) * ease);
            if (p >= 1f)
            {
                _timer.Stop();
                var done = _done;
                _done = null;
                if (_toOpacity <= 0f)
                {
                    // 收起结束：位置复位到隐藏前的位置，避免下次弹出时逐次累计下移
                    _form.Location = _fromLoc;
                    _form.Hide();
                    SetOpacity(1f);
                    IsHiding = false;
                }
                else
                {
                    _form.Location = _toLoc;
                }
                done?.Invoke();
                return;
            }
            var x = (int)Math.Round(_fromLoc.X + (_toLoc.X - _fromLoc.X) * ease);
            var y = (int)Math.Round(_fromLoc.Y + (_toLoc.Y - _fromLoc.Y) * ease);
            _form.Location = new Point(x, y);
        }
        catch
        {
            _timer.Stop();
            var done = _done;
            _done = null;
            done?.Invoke();
        }
    }
}

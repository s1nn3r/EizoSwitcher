using System.Runtime.Versioning;

namespace EizoSwitcher.Services;

/// <summary>
/// Keeps the mouse on the monitor of the game in front. Most "fullscreen" games are borderless windows since
/// Windows 10 and don't clip the cursor themselves, so it wanders onto the other displays, where clicks miss the game.
/// Windows drops the clip now and then (UAC, Ctrl+Alt+Del, focus changes), so it is checked several times a second.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class CursorLock : IDisposable
{
    private readonly System.Threading.Timer timer_;
    private readonly object lock_ = new();
    private Win32.RECT? target_;
    private bool clipped_, disposed_;

    public CursorLock() => timer_ = new(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);

    /// <summary>Confines the cursor to the monitor of this window; <see cref="IntPtr.Zero"/> releases it.</summary>
    public void Set(IntPtr window)
    {
        var target = window == IntPtr.Zero ? null : Win32.MonitorBounds(window);
        lock (lock_)
        {
            if (disposed_) return;
            bool running = target_ != null;
            target_ = target;
            if (target == null)
            {
                if (running) timer_.Change(Timeout.Infinite, Timeout.Infinite);
                Release();
            }
            else if (!running) timer_.Change(0, 250);
        }
    }

    private void Tick()
    {
        lock (lock_)
        {
            if (disposed_ || target_ is not { } t) return;
            // a game that clips the cursor itself (to its window, for mouse look) keeps its own, smaller area
            if (Win32.GetClipCursor(out var c) && c.Left >= t.Left && c.Top >= t.Top && c.Right <= t.Right && c.Bottom <= t.Bottom) return;
            if (Win32.ClipCursor(ref t)) clipped_ = true;
        }
    }

    private void Release()
    {
        if (!clipped_) return;
        clipped_ = false;
        Win32.ReleaseCursor();
    }

    public void Dispose()
    {
        lock (lock_)
        {
            if (disposed_) return;
            disposed_ = true;
            target_ = null;
            Release();
            timer_.Dispose();
        }
    }
}

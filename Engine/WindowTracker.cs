using System.Runtime.InteropServices;
using System.Text;
using Driftfall.Models;
using Driftfall.Native;

namespace Driftfall.Engine;

public readonly record struct LedgeSegment(float Left, float Right);

public sealed class TrackedSurfaceInfo
{
    public long SurfaceId;      // HWND for windows, negative IDs for taskbars/screen bottoms
    public bool IsTaskbarOrFloor;
    public float Y;             // Surface top Y in overlay-local coordinates
    public float Left;          // Full surface left in overlay-local coordinates
    public float Right;         // Full surface right in overlay-local coordinates
    public readonly List<LedgeSegment> VisibleSegments = new(4);
}

public sealed class WindowTracker
{
    private readonly StringBuilder _classNameBuf = new(128);
    private readonly List<Win32.RECT> _occluders = new(64);
    private readonly List<LedgeSegment> _tempSegsA = new(8);
    private readonly List<LedgeSegment> _tempSegsB = new(8);
    private readonly List<Win32.MONITORINFO> _monitors = new(4);

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.Ordinal)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "NotifyIconOverflowWindow",
        "DV2ControlHost",
        "MsgrIMEWindowClass",
        "SysShadow",
        "Button",
        "ForegroundStaging",
        "ApplicationManager_DesktopShellWindow",
        "EdgeUiInputTopWndClass",
        "MultitaskingViewFrame",
        "DriftfallOverlayClass"
    };

    public bool IsFullscreenAppActive(nint overlayHwnd)
    {
        nint fg = Win32.GetForegroundWindow();
        if (fg == 0 || fg == overlayHwnd || !Win32.IsWindowVisible(fg) || Win32.IsIconic(fg))
            return false;

        _classNameBuf.Clear();
        Win32.GetClassName(fg, _classNameBuf, _classNameBuf.Capacity);
        string cls = _classNameBuf.ToString();
        if (IgnoredClasses.Contains(cls))
            return false;

        if (!Win32.GetWindowRect(fg, out var rect))
            return false;

        // Check if the foreground window covers an entire monitor (exclusive or borderless fullscreen)
        for (int i = 0; i < _monitors.Count; i++)
        {
            var mon = _monitors[i].rcMonitor;
            if (rect.Left <= mon.Left + 2 &&
                rect.Top <= mon.Top + 2 &&
                rect.Right >= mon.Right - 2 &&
                rect.Bottom >= mon.Bottom - 2)
            {
                return true;
            }
        }
        return false;
    }

    public void PollSurfaces(
        nint overlayHwnd,
        int virtualLeft,
        int virtualTop,
        TaskbarBehavior taskbarMode,
        bool landOnWindows,
        List<TrackedSurfaceInfo> output)
    {
        output.Clear();
        _occluders.Clear();
        _monitors.Clear();

        // 1. Collect monitors for taskbar / screen-bottom ledges
        Win32.EnumDisplayMonitors(0, 0, (nint hMon, nint hdc, ref Win32.RECT rect, nint data) =>
        {
            var mi = new Win32.MONITORINFO { cbSize = (uint)Marshal.SizeOf<Win32.MONITORINFO>() };
            if (Win32.GetMonitorInfo(hMon, ref mi))
                _monitors.Add(mi);
            return true;
        }, 0);

        if (taskbarMode != TaskbarBehavior.PassThrough)
        {
            for (int i = 0; i < _monitors.Count; i++)
            {
                var mi = _monitors[i];
                float left = mi.rcMonitor.Left - virtualLeft;
                float right = mi.rcMonitor.Right - virtualLeft;
                float y = taskbarMode == TaskbarBehavior.AccumulateOnTaskbar
                    ? mi.rcWork.Bottom - virtualTop
                    : mi.rcMonitor.Bottom - virtualTop;

                // If taskbar is auto-hidden or on top/side, rcWork.Bottom == rcMonitor.Bottom; still works nicely
                var floor = new TrackedSurfaceInfo
                {
                    SurfaceId = -(i + 1),
                    IsTaskbarOrFloor = true,
                    Y = y,
                    Left = left,
                    Right = right
                };
                floor.VisibleSegments.Add(new LedgeSegment(left, right));
                output.Add(floor);
            }
        }

        if (!landOnWindows)
            return;

        // 2. Enumerate top-level windows in Z-order (front to back)
        Win32.EnumWindows((hwnd, _) =>
        {
            if (hwnd == overlayHwnd) return true;
            if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd)) return true;

            // Skip cloaked UWP / virtual desktop windows
            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            long exStyle = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
            if ((exStyle & Win32.WS_EX_TOOLWINDOW) != 0)
                return true;

            _classNameBuf.Clear();
            Win32.GetClassName(hwnd, _classNameBuf, _classNameBuf.Capacity);
            string cls = _classNameBuf.ToString();
            if (IgnoredClasses.Contains(cls))
                return true;

            Win32.RECT rect;
            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<Win32.RECT>()) != 0)
            {
                if (!Win32.GetWindowRect(hwnd, out rect))
                    return true;
            }

            int w = rect.Width;
            int h = rect.Height;
            if (w < 80 || h < 40) return true;

            // Convert to overlay-local coordinates
            float localLeft = rect.Left - virtualLeft;
            float localRight = rect.Right - virtualLeft;
            float localTop = rect.Top - virtualTop;

            // Skip maximized / fullscreen windows whose top edge is off-screen (<= 2px from monitor top)
            bool isTopExposed = true;
            for (int m = 0; m < _monitors.Count; m++)
            {
                var mon = _monitors[m].rcMonitor;
                if (rect.Left < mon.Right && rect.Right > mon.Left &&
                    rect.Top <= mon.Top + 4 && rect.Bottom >= mon.Bottom - 60)
                {
                    // Maximized or fullscreen window: occludes windows behind it, but has no exposed top ledge
                    isTopExposed = false;
                    break;
                }
            }

            if (isTopExposed)
            {
                // Subtract higher Z-order windows that overlap this window's top edge
                _tempSegsA.Clear();
                _tempSegsA.Add(new LedgeSegment(localLeft, localRight));

                for (int i = 0; i < _occluders.Count && _tempSegsA.Count > 0; i++)
                {
                    var occ = _occluders[i];
                    // Does occluder cover the top edge (with a small 6px margin above)?
                    if (occ.Top - virtualTop <= localTop + 4 && occ.Bottom - virtualTop >= localTop - 6)
                    {
                        float oL = occ.Left - virtualLeft;
                        float oR = occ.Right - virtualLeft;
                        _tempSegsB.Clear();
                        for (int s = 0; s < _tempSegsA.Count; s++)
                        {
                            var seg = _tempSegsA[s];
                            if (oR <= seg.Left || oL >= seg.Right)
                            {
                                _tempSegsB.Add(seg);
                            }
                            else
                            {
                                if (oL > seg.Left + 8)
                                    _tempSegsB.Add(new LedgeSegment(seg.Left, oL));
                                if (oR < seg.Right - 8)
                                    _tempSegsB.Add(new LedgeSegment(oR, seg.Right));
                            }
                        }
                        // Swap lists
                        _tempSegsA.Clear();
                        _tempSegsA.AddRange(_tempSegsB);
                    }
                }

                if (_tempSegsA.Count > 0)
                {
                    var info = new TrackedSurfaceInfo
                    {
                        SurfaceId = hwnd,
                        IsTaskbarOrFloor = false,
                        Y = localTop,
                        Left = localLeft,
                        Right = localRight
                    };
                    info.VisibleSegments.AddRange(_tempSegsA);
                    output.Add(info);
                }
            }

            // Record this window as an occluder for windows behind it
            _occluders.Add(rect);
            return true;
        }, 0);
    }
}

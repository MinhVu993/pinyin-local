using System.Runtime.InteropServices;

namespace PinyinIme.App.Native;

public sealed class MouseFocusMonitor : IDisposable
{
    private readonly Win32Native.WinEventDelegate _winEventProc;
    private readonly Win32Native.LowLevelHookProc _mouseHookProc;
    private IntPtr _winEventHook;
    private IntPtr _mouseHook;
    private IntPtr _excludedHwnd;
    private bool _disposed;

    public event Action? FocusOrOutsideClickLost;
    public event Action<IntPtr>? ForegroundWindowChanged;

    public MouseFocusMonitor()
    {
        _winEventProc = OnWinEvent;
        _mouseHookProc = OnMouseHook;
    }

    public void SetExcludedWindowHandle(IntPtr hwnd)
    {
        _excludedHwnd = hwnd;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_winEventHook == IntPtr.Zero)
        {
            _winEventHook = Win32Native.SetWinEventHook(
                Win32Native.EVENT_SYSTEM_FOREGROUND,
                Win32Native.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventProc,
                0,
                0,
                Win32Native.WINEVENT_OUTOFCONTEXT);
        }

        if (_mouseHook == IntPtr.Zero)
        {
            var moduleHandle = Win32Native.GetModuleHandle(null);
            _mouseHook = Win32Native.SetWindowsHookEx(
                Win32Native.WH_MOUSE_LL,
                _mouseHookProc,
                moduleHandle,
                0);
        }
    }

    public void Stop()
    {
        if (_winEventHook != IntPtr.Zero)
        {
            Win32Native.UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }

        if (_mouseHook != IntPtr.Zero)
        {
            Win32Native.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (eventType != Win32Native.EVENT_SYSTEM_FOREGROUND)
        {
            return;
        }

        if (hwnd != IntPtr.Zero)
        {
            try
            {
                ForegroundWindowChanged?.Invoke(hwnd);
            }
            catch
            {
                // Fail open so WinEvent callbacks never crash the app.
            }
        }

        if (hwnd != IntPtr.Zero && hwnd != _excludedHwnd)
        {
            try
            {
                FocusOrOutsideClickLost?.Invoke();
            }
            catch
            {
                // Fail open so WinEvent callbacks never crash the app.
            }
        }
    }

    private IntPtr OnMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            if (msg is Win32Native.WM_LBUTTONDOWN or Win32Native.WM_RBUTTONDOWN)
            {
                var ms = Marshal.PtrToStructure<Win32Native.MSLLHOOKSTRUCT>(lParam);
                if (!IsPointInsideExcludedWindow(ms.pt))
                {
                    try
                    {
                        FocusOrOutsideClickLost?.Invoke();
                    }
                    catch
                    {
                        // Fail open so low-level mouse hook never stalls or unhooks.
                    }
                }
            }
        }

        return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private bool IsPointInsideExcludedWindow(Win32Native.POINT pt)
    {
        var excluded = _excludedHwnd;
        if (excluded == IntPtr.Zero)
        {
            return false;
        }

        if (!Win32Native.GetWindowRect(excluded, out var rect))
        {
            return false;
        }

        return pt.X >= rect.Left &&
               pt.X <= rect.Right &&
               pt.Y >= rect.Top &&
               pt.Y <= rect.Bottom;
    }
}

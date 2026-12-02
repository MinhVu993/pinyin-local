using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using PinyinIme.Core.Services;

namespace PinyinIme.App.Native;

public sealed class CaretLocator
{
    private const int UiaTimeoutMs = 30;
    private int _uiaProbeInFlight;

    public (RectDip CaretDip, RectDip MonitorWorkAreaDip) GetCaretScreenDip(PointDip? manualAnchor = null)
    {
        // Tier 1: UI Automation with strict 30ms timeout.
        if (TryGetCaretViaUiAutomation(out var uiaPixelRect))
        {
            return ConvertPhysicalRectToDip(uiaPixelRect);
        }

        // Tier 2: Win32 GetGUIThreadInfo caret rectangle.
        if (TryGetCaretViaGuiThreadInfo(out var guiPixelRect))
        {
            return ConvertPhysicalRectToDip(guiPixelRect);
        }

        // Tier 3a: Manual anchor in DIP coordinates.
        if (manualAnchor.HasValue)
        {
            var anchor = manualAnchor.Value;
            var workArea = GetWorkAreaDipForDipPoint(anchor);
            return (new RectDip(anchor.X, anchor.Y, 1, 1), workArea);
        }

        // Tier 3b: Fallback to mouse cursor position (+16px height).
        if (Win32Native.GetCursorPos(out var cursorPt))
        {
            return ConvertPhysicalRectToDip(new Rect(cursorPt.X, cursorPt.Y, 1, 16));
        }

        var fallbackWorkArea = GetFallbackWorkAreaDip();
        return (new RectDip(fallbackWorkArea.Left + 100, fallbackWorkArea.Top + 100, 1, 16), fallbackWorkArea);
    }

    private bool TryGetCaretViaUiAutomation(out Rect physicalRect)
    {
        physicalRect = Rect.Empty;

        // Avoid spawning unbounded tasks if a previous target app hung UIA.
        if (Interlocked.CompareExchange(ref _uiaProbeInFlight, 1, 0) != 0)
        {
            return false;
        }

        try
        {
            var task = Task.Run(() =>
            {
                try
                {
                    return QueryFocusedCaretRect();
                }
                catch
                {
                    return Rect.Empty;
                }
                finally
                {
                    Interlocked.Exchange(ref _uiaProbeInFlight, 0);
                }
            });

            if (task.Wait(UiaTimeoutMs) && IsValidRect(task.Result))
            {
                physicalRect = task.Result;
                return true;
            }
        }
        catch
        {
            Interlocked.Exchange(ref _uiaProbeInFlight, 0);
        }

        return false;
    }

    private static Rect QueryFocusedCaretRect()
    {
        var focused = AutomationElement.FocusedElement;
        if (focused is null)
        {
            return Rect.Empty;
        }

        if (focused.TryGetCurrentPattern(TextPattern.Pattern, out var patternObj) &&
            patternObj is TextPattern textPattern)
        {
            var ranges = textPattern.GetSelection();
            if (ranges is { Length: > 0 })
            {
                var rects = ranges[0].GetBoundingRectangles();
                if (rects is { Length: > 0 } && IsValidRect(rects[0]))
                {
                    return rects[0];
                }
            }
        }

        return Rect.Empty;
    }

    private static bool TryGetCaretViaGuiThreadInfo(out Rect physicalRect)
    {
        physicalRect = Rect.Empty;

        var info = new Win32Native.GUITHREADINFO
        {
            cbSize = Marshal.SizeOf<Win32Native.GUITHREADINFO>()
        };

        if (!Win32Native.GetGUIThreadInfo(0, ref info) || info.hwndCaret == IntPtr.Zero)
        {
            return false;
        }

        if (info.rcCaret.Width <= 0 && info.rcCaret.Height <= 0)
        {
            return false;
        }

        var topLeft = new Win32Native.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Top };
        var bottomRight = new Win32Native.POINT { X = info.rcCaret.Right, Y = info.rcCaret.Bottom };

        if (!Win32Native.ClientToScreen(info.hwndCaret, ref topLeft) ||
            !Win32Native.ClientToScreen(info.hwndCaret, ref bottomRight))
        {
            return false;
        }

        var width = Math.Max(1, bottomRight.X - topLeft.X);
        var height = Math.Max(16, bottomRight.Y - topLeft.Y);
        physicalRect = new Rect(topLeft.X, topLeft.Y, width, height);
        return true;
    }

    private static (RectDip CaretDip, RectDip MonitorWorkAreaDip) ConvertPhysicalRectToDip(Rect physicalCaret)
    {
        var probePt = new Win32Native.POINT
        {
            X = (int)Math.Round(physicalCaret.X),
            Y = (int)Math.Round(physicalCaret.Y)
        };

        var hMonitor = Win32Native.MonitorFromPoint(probePt, Win32Native.MONITOR_DEFAULTTONEAREST);
        var dpi = Win32Native.GetDpiForMonitorSafe(hMonitor);
        var scale = dpi / 96.0;

        var caretDip = new RectDip(
            physicalCaret.X / scale,
            physicalCaret.Y / scale,
            Math.Max(1.0, physicalCaret.Width / scale),
            Math.Max(1.0, physicalCaret.Height / scale));

        var workAreaDip = GetMonitorWorkAreaDip(hMonitor, scale);
        return (caretDip, workAreaDip);
    }

    private static RectDip GetWorkAreaDipForDipPoint(PointDip pointDip)
    {
        var approxPt = new Win32Native.POINT
        {
            X = (int)Math.Round(pointDip.X),
            Y = (int)Math.Round(pointDip.Y)
        };

        var hMonitor = Win32Native.MonitorFromPoint(approxPt, Win32Native.MONITOR_DEFAULTTONEAREST);
        var dpi = Win32Native.GetDpiForMonitorSafe(hMonitor);
        var scale = dpi / 96.0;

        var refinedPt = new Win32Native.POINT
        {
            X = (int)Math.Round(pointDip.X * scale),
            Y = (int)Math.Round(pointDip.Y * scale)
        };

        hMonitor = Win32Native.MonitorFromPoint(refinedPt, Win32Native.MONITOR_DEFAULTTONEAREST);
        dpi = Win32Native.GetDpiForMonitorSafe(hMonitor);
        scale = dpi / 96.0;

        return GetMonitorWorkAreaDip(hMonitor, scale);
    }

    private static RectDip GetMonitorWorkAreaDip(IntPtr hMonitor, double scale)
    {
        if (hMonitor != IntPtr.Zero)
        {
            var mi = new Win32Native.MONITORINFO
            {
                cbSize = Marshal.SizeOf<Win32Native.MONITORINFO>()
            };

            if (Win32Native.GetMonitorInfo(hMonitor, ref mi))
            {
                return new RectDip(
                    mi.rcWork.Left / scale,
                    mi.rcWork.Top / scale,
                    mi.rcWork.Width / scale,
                    mi.rcWork.Height / scale);
            }
        }

        return GetFallbackWorkAreaDip();
    }

    private static RectDip GetFallbackWorkAreaDip()
    {
        var wa = SystemParameters.WorkArea;
        return new RectDip(wa.Left, wa.Top, wa.Width, wa.Height);
    }

    private static bool IsValidRect(Rect rect) =>
        !rect.IsEmpty &&
        double.IsFinite(rect.X) &&
        double.IsFinite(rect.Y) &&
        double.IsFinite(rect.Width) &&
        double.IsFinite(rect.Height) &&
        (rect.Width > 0 || rect.Height > 0);
}

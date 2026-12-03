using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PinyinIme.App.Localization;
using PinyinIme.App.Native;
using PinyinIme.App.Views;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.App.Services;

/// <summary>
/// Coordinates 100% offline Hover Translate: polls modifier key + mouse cursor on a lightweight
/// 110ms timer, dispatches UIA text extraction + Hanzi lookup off the UI thread with sequence-based
/// stale cancellation, and displays a non-activating, click-through popup near the cursor.
/// </summary>
public sealed class HoverTranslateService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly HanziLookupService _lookupService;
    private readonly ScreenTextHoverReader _screenReader;
    private readonly OnlineSentenceTranslator _translator;
    private readonly Func<(bool Enabled, HoverTranslateModifier Modifier)> _getSettings;
    private readonly DispatcherTimer _timer;

    private HoverTranslateWindow? _window;
    private bool _wasModifierHeld;
    private int _lastX = int.MinValue;
    private int _lastY = int.MinValue;
    private long _lookupSequence;
    private bool _disposed;

    public HoverTranslateService(
        Dispatcher dispatcher,
        HanziLookupService lookupService,
        Func<(bool Enabled, HoverTranslateModifier Modifier)> getSettings,
        ScreenTextHoverReader? screenReader = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _lookupService = lookupService ?? throw new ArgumentNullException(nameof(lookupService));
        _getSettings = getSettings ?? throw new ArgumentNullException(nameof(getSettings));
        _screenReader = screenReader ?? new ScreenTextHoverReader();
        _translator = new OnlineSentenceTranslator();

        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(110)
        };
        _timer.Tick += OnTimerTick;
        _timer.Start();
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var (enabled, modifier) = _getSettings();
        if (!enabled)
        {
            HidePopupAndReset();
            return;
        }

        var vk = modifier switch
        {
            HoverTranslateModifier.Ctrl => Win32Native.VK_CONTROL,
            HoverTranslateModifier.Shift => Win32Native.VK_SHIFT,
            _ => Win32Native.VK_MENU
        };

        var isModifierHeld = (Win32Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        if (!isModifierHeld)
        {
            if (_wasModifierHeld || (_window is not null && _window.IsVisible))
            {
                HidePopupAndReset();
            }

            return;
        }

        if (!Win32Native.GetCursorPos(out var pt))
        {
            return;
        }

        var justPressed = !_wasModifierHeld;
        _wasModifierHeld = true;

        var dx = _lastX == int.MinValue ? int.MaxValue : Math.Abs(pt.X - _lastX);
        var dy = _lastY == int.MinValue ? int.MaxValue : Math.Abs(pt.Y - _lastY);
        if (!justPressed && dx < 3 && dy < 3)
        {
            return;
        }

        _lastX = pt.X;
        _lastY = pt.Y;

        var seq = Interlocked.Increment(ref _lookupSequence);
        var excludeHwnd = _window?.Handle ?? IntPtr.Zero;
        var screenX = pt.X;
        var screenY = pt.Y;

        _ = Task.Run(async () =>
        {
            var read = _screenReader.TryReadTextAtScreenPoint(screenX, screenY, excludeHwnd);
            HoverLookupResult? lookup = null;
            if (read.HasValue)
            {
                var (text, anchor, isSelection) = read.Value;
                lookup = isSelection || JsonTypingStatsStore.CountHanziChars(text) > 4
                    ? _lookupService.LookupSentence(text)
                    : _lookupService.LookupAt(text, anchor);
            }

            if (Volatile.Read(ref _lookupSequence) != seq || _disposed)
            {
                return;
            }

            _ = _dispatcher.BeginInvoke(() =>
            {
                if (_disposed || Volatile.Read(ref _lookupSequence) != seq || !_wasModifierHeld)
                {
                    return;
                }

                if (lookup is null)
                {
                    _window?.Hide();
                    return;
                }

                _window ??= new HoverTranslateWindow();
                var (cursorDip, workAreaDip) = ConvertScreenPointToDip(screenX, screenY);
                _window.ShowResult(lookup, cursorDip, workAreaDip);
            });

            if (lookup is not null && lookup.IsSentenceMode)
            {
                var targetLang = LocalizationManager.CurrentLanguage == UiLanguage.English ? "en" : "vi";
                var translated = await _translator.TranslateAsync(lookup.OriginalText, targetLang).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(translated)
                    && Volatile.Read(ref _lookupSequence) == seq
                    && !_disposed)
                {
                    var updated = lookup with { MeaningVi = translated };
                    _ = _dispatcher.BeginInvoke(() =>
                    {
                        if (_disposed || Volatile.Read(ref _lookupSequence) != seq || !_wasModifierHeld)
                        {
                            return;
                        }

                        _window ??= new HoverTranslateWindow();
                        var (cursorDip, workAreaDip) = ConvertScreenPointToDip(screenX, screenY);
                        _window.ShowResult(updated, cursorDip, workAreaDip);
                    });
                }
            }
        });
    }

    private void HidePopupAndReset()
    {
        _wasModifierHeld = false;
        _lastX = int.MinValue;
        _lastY = int.MinValue;
        Interlocked.Increment(ref _lookupSequence);
        if (_window is not null && _window.IsVisible)
        {
            _window.Hide();
        }
    }

    private static (PointDip CursorDip, RectDip WorkAreaDip) ConvertScreenPointToDip(int screenX, int screenY)
    {
        var pt = new Win32Native.POINT { X = screenX, Y = screenY };
        var monitor = Win32Native.MonitorFromPoint(pt, Win32Native.MONITOR_DEFAULTTONEAREST);
        var dpi = monitor != IntPtr.Zero ? Win32Native.GetDpiForMonitorSafe(monitor) : 96u;
        var scale = dpi / 96.0;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        var cursorDip = new PointDip(screenX / scale, screenY / scale);

        if (monitor != IntPtr.Zero)
        {
            var info = new Win32Native.MONITORINFO { cbSize = Marshal.SizeOf<Win32Native.MONITORINFO>() };
            if (Win32Native.GetMonitorInfo(monitor, ref info))
            {
                var wa = info.rcWork;
                var workAreaDip = new RectDip(
                    wa.Left / scale,
                    wa.Top / scale,
                    wa.Width / scale,
                    wa.Height / scale);
                return (cursorDip, workAreaDip);
            }
        }

        var fallback = SystemParameters.WorkArea;
        return (cursorDip, new RectDip(fallback.Left, fallback.Top, fallback.Width, fallback.Height));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Interlocked.Increment(ref _lookupSequence);
        _timer.Stop();
        _timer.Tick -= OnTimerTick;

        if (_window is not null)
        {
            var windowToClose = _window;
            _window = null;
            if (_dispatcher.CheckAccess())
            {
                windowToClose.Close();
            }
            else
            {
                _dispatcher.BeginInvoke(windowToClose.Close);
            }
        }
    }
}

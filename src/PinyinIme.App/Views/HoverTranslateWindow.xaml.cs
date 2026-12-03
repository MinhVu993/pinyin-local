using System.Windows;
using System.Windows.Interop;
using PinyinIme.App.Native;
using PinyinIme.Core.Services;
using PinyinIme.Core.Text;

namespace PinyinIme.App.Views;

public partial class HoverTranslateWindow : Window
{
    public HoverTranslateWindow()
    {
        InitializeComponent();
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_TRANSPARENT;
        Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public void ShowResult(HoverLookupResult result, PointDip cursorDip, RectDip workAreaDip)
    {
        ArgumentNullException.ThrowIfNull(result);

        HanziText.Text = result.OriginalText;
        PinyinText.Text = result.PinyinTone;
        PinyinText.Visibility = string.IsNullOrWhiteSpace(result.PinyinTone)
            ? Visibility.Collapsed
            : Visibility.Visible;

        HanVietText.Text = result.HanViet;
        HanVietPill.Visibility = string.IsNullOrWhiteSpace(result.HanViet)
            ? Visibility.Collapsed
            : Visibility.Visible;

        var hasMeaning = !string.IsNullOrWhiteSpace(result.MeaningVi);
        MeaningText.Text = result.MeaningVi;
        MeaningSection.Visibility = hasMeaning ? Visibility.Visible : Visibility.Collapsed;

        var showBreakdown = result.CharBreakdown.Count > 1 || (!hasMeaning && result.CharBreakdown.Count > 0);
        BreakdownList.ItemsSource = showBreakdown ? result.CharBreakdown : null;
        BreakdownSection.Visibility = showBreakdown ? Visibility.Visible : Visibility.Collapsed;

        BodyDivider.Visibility = (hasMeaning || showBreakdown) ? Visibility.Visible : Visibility.Collapsed;

        // Anchor slightly below the mouse cursor (18 DIP vertical height so popup sits cleanly below cursor).
        var anchorRect = new RectDip(cursorDip.X, cursorDip.Y, 1, 18);

        if (Content is UIElement root)
        {
            root.Measure(new System.Windows.Size(MaxWidth, double.PositiveInfinity));
            var desired = root.DesiredSize;
            if (desired.Width > 0 && desired.Height > 0)
            {
                var pos = PopupPositionCalculator.ComputeWindowTopLeft(
                    anchorRect,
                    new SizeDip(desired.Width, desired.Height),
                    workAreaDip);
                Left = pos.X;
                Top = pos.Y;
            }
        }

        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        if (ActualWidth > 0 && ActualHeight > 0)
        {
            var finalPos = PopupPositionCalculator.ComputeWindowTopLeft(
                anchorRect,
                new SizeDip(ActualWidth, ActualHeight),
                workAreaDip);
            Left = finalPos.X;
            Top = finalPos.Y;
        }
    }
}

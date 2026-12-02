using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using PinyinIme.App.Native;
using PinyinIme.App.ViewModels;
using PinyinIme.Core.Services;

namespace PinyinIme.App.Views;

public partial class CandidateWindow : Window
{
    private HwndSource? _hwndSource;
    private bool _isDragging;
    private System.Windows.Point _dragStartScreenDip;
    private double _dragStartWindowLeft;
    private double _dragStartWindowTop;

    public CandidateWindow(CandidateViewModel? viewModel = null)
    {
        InitializeComponent();
        ViewModel = viewModel ?? new CandidateViewModel();
        DataContext = ViewModel;
    }

    public CandidateViewModel ViewModel { get; }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public event Action<int>? CandidateClicked;
    public event Action<int>? PageChanged;
    public event Action<double, double>? AnchorDragged;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TOOLWINDOW;
        Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(exStyle));

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Native.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Win32Native.MA_NOACTIVATE);
        }

        return IntPtr.Zero;
    }

    public void ShowAt(RectDip caretDip, RectDip workAreaDip)
    {
        if (!IsVisible)
        {
            // Measure before showing so initial position avoids any flicker.
            if (Content is UIElement root)
            {
                root.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                var desired = root.DesiredSize;
                if (desired.Width > 0 && desired.Height > 0)
                {
                    var initialPos = PopupPositionCalculator.ComputeWindowTopLeft(
                        caretDip,
                        new SizeDip(desired.Width, desired.Height),
                        workAreaDip);
                    Left = initialPos.X;
                    Top = initialPos.Y;
                }
            }

            Show();
        }

        UpdateLayout();

        var width = ActualWidth > 0 ? ActualWidth : DesiredSize.Width;
        var height = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
        var pos = PopupPositionCalculator.ComputeWindowTopLeft(
            caretDip,
            new SizeDip(width, height),
            workAreaDip);

        Left = pos.X;
        Top = pos.Y;
    }

    public void HidePopup()
    {
        if (_isDragging)
        {
            _isDragging = false;
            HeaderBar.ReleaseMouseCapture();
        }

        if (IsVisible)
        {
            Hide();
        }
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta > 0)
        {
            PageChanged?.Invoke(-1);
        }
        else if (e.Delta < 0)
        {
            PageChanged?.Invoke(1);
        }

        e.Handled = true;
    }

    private void PrevPageButton_Click(object sender, RoutedEventArgs e)
    {
        PageChanged?.Invoke(-1);
        e.Handled = true;
    }

    private void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        PageChanged?.Invoke(1);
        e.Handled = true;
    }

    private void CandidateItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CandidateItemViewModel item })
        {
            CandidateClicked?.Invoke(item.IndexOnPage);
            e.Handled = true;
        }
    }

    private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        _isDragging = true;
        _dragStartScreenDip = GetCursorPositionDip();
        _dragStartWindowLeft = Left;
        _dragStartWindowTop = Top;
        HeaderBar.CaptureMouse();
        e.Handled = true;
    }

    private void HeaderBar_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var currentScreenDip = GetCursorPositionDip();
        Left = _dragStartWindowLeft + (currentScreenDip.X - _dragStartScreenDip.X);
        Top = _dragStartWindowTop + (currentScreenDip.Y - _dragStartScreenDip.Y);
        e.Handled = true;
    }

    private void HeaderBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        HeaderBar.ReleaseMouseCapture();
        AnchorDragged?.Invoke(Left, Top);
        e.Handled = true;
    }

    private void HeaderBar_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            AnchorDragged?.Invoke(Left, Top);
        }
    }

    private System.Windows.Point GetCursorPositionDip()
    {
        if (Win32Native.GetCursorPos(out var pt))
        {
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget is not null)
            {
                return source.CompositionTarget.TransformFromDevice.Transform(new System.Windows.Point(pt.X, pt.Y));
            }

            return new System.Windows.Point(pt.X, pt.Y);
        }

        return PointToScreen(Mouse.GetPosition(this));
    }
}

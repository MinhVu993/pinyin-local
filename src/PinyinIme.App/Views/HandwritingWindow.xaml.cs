using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using PinyinIme.App.Localization;
using PinyinIme.App.Native;
using PinyinIme.Core.Handwriting;
using PinyinIme.Core.Models;

namespace PinyinIme.App.Views;

public sealed record HandwritingCandidateDisplay(
    string DisplayChar,
    string PinyinTone,
    string TooltipText);

public partial class HandwritingWindow : Window
{
    private readonly Func<IReadOnlyList<IReadOnlyList<StrokePoint>>, IReadOnlyList<HandwritingMatch>> _recognizeFunc;
    private HwndSource? _hwndSource;
    private bool _isDragging;
    private System.Windows.Point _dragStartCursorDip;
    private double _dragStartLeft;
    private double _dragStartTop;

    public HandwritingWindow(Func<IReadOnlyList<IReadOnlyList<StrokePoint>>, IReadOnlyList<HandwritingMatch>> recognizeFunc)
    {
        _recognizeFunc = recognizeFunc ?? throw new ArgumentNullException(nameof(recognizeFunc));
        InitializeComponent();
        SyncPenColor();
        UpdateStrokeCountBadge(0);
        LocalizationManager.LanguageChanged += OnLanguageChanged;
    }

    public event Action<string>? CharacterSelected;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public void SyncPenColor()
    {
        var color = Colors.Black;
        if (TryFindResource("ImeTextBrush") is SolidColorBrush brush)
        {
            color = brush.Color;
        }

        DrawingCanvas.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = color,
            Width = 5.5,
            Height = 5.5,
            FitToCurve = true,
            IgnorePressure = true
        };
    }

    public void ClearStrokes()
    {
        DrawingCanvas.Strokes.Clear();
        MatchesList.ItemsSource = null;
        UpdateStrokeCountBadge(0);
        EmptyHintText.Visibility = Visibility.Visible;
        NoMatchHintText.Visibility = Visibility.Visible;
    }

    private void UpdateStrokeCountBadge(int strokeCount)
    {
        StrokeCountBadge.Text = LocalizationManager.Format("Str_Handwriting_StrokeCountFormat", strokeCount);
    }

    private void OnLanguageChanged(UiLanguage _)
    {
        if (Dispatcher.CheckAccess())
        {
            UpdateStrokeCountBadge(DrawingCanvas.Strokes.Count);
        }
        else
        {
            Dispatcher.BeginInvoke(() => UpdateStrokeCountBadge(DrawingCanvas.Strokes.Count));
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TOOLWINDOW;
        Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(exStyle));

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    protected override void OnClosed(EventArgs e)
    {
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
        _hwndSource?.RemoveHook(WndProc);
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

    private void DrawingCanvas_StrokeCollected(object sender, InkCanvasStrokeCollectedEventArgs e)
    {
        RunRecognition();
    }

    private void RunRecognition()
    {
        var strokeCount = DrawingCanvas.Strokes.Count;
        UpdateStrokeCountBadge(strokeCount);
        EmptyHintText.Visibility = strokeCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (strokeCount == 0)
        {
            MatchesList.ItemsSource = null;
            NoMatchHintText.Visibility = Visibility.Visible;
            return;
        }

        var rawStrokes = new List<IReadOnlyList<StrokePoint>>(strokeCount);
        foreach (var stroke in DrawingCanvas.Strokes)
        {
            var pts = new List<StrokePoint>(stroke.StylusPoints.Count);
            foreach (var sp in stroke.StylusPoints)
            {
                pts.Add(new StrokePoint(sp.X, sp.Y));
            }

            rawStrokes.Add(pts);
        }

        var matches = _recognizeFunc(rawStrokes);
        var displayItems = matches.Select(m =>
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(m.PinyinTone)) parts.Add(m.PinyinTone);
            if (!string.IsNullOrWhiteSpace(m.HanViet)) parts.Add(m.HanViet);
            if (!string.IsNullOrWhiteSpace(m.MeaningVi)) parts.Add(m.MeaningVi);
            var tip = parts.Count > 0 ? $"{m.DisplayChar}: {string.Join(" · ", parts)}" : m.DisplayChar;
            return new HandwritingCandidateDisplay(m.DisplayChar, m.PinyinTone, tip);
        }).ToList();

        MatchesList.ItemsSource = displayItems;
        NoMatchHintText.Visibility = displayItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CandidateButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HandwritingCandidateDisplay item })
        {
            CharacterSelected?.Invoke(item.DisplayChar);
            ClearStrokes();
        }
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (DrawingCanvas.Strokes.Count > 0)
        {
            DrawingCanvas.Strokes.RemoveAt(DrawingCanvas.Strokes.Count - 1);
            RunRecognition();
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        ClearStrokes();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = true;
        _dragStartCursorDip = GetCursorPositionDip();
        _dragStartLeft = Left;
        _dragStartTop = Top;
        HeaderBar.CaptureMouse();
        e.Handled = true;
    }

    private void HeaderBar_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging) return;
        var current = GetCursorPositionDip();
        Left = _dragStartLeft + (current.X - _dragStartCursorDip.X);
        Top = _dragStartTop + (current.Y - _dragStartCursorDip.Y);
    }

    private void HeaderBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        HeaderBar.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void HeaderBar_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isDragging = false;
    }

    private System.Windows.Point GetCursorPositionDip()
    {
        var screenPx = Win32Native.GetCursorPos(out var pt)
            ? new System.Windows.Point(pt.X, pt.Y)
            : PointToScreen(Mouse.GetPosition(this));

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            return source.CompositionTarget.TransformFromDevice.Transform(screenPx);
        }

        return screenPx;
    }
}


using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PinyinIme.App.Localization;
using PinyinIme.App.Native;
using PinyinIme.App.ViewModels;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.App.Views;

public partial class SnippetPaletteWindow : Window
{
    public SnippetPaletteWindow(
        ISnippetStore snippetStore,
        IScriptConverter scriptConverter,
        Func<string?>? clipboardTextProvider = null)
    {
        InitializeComponent();

        ViewModel = new SnippetPaletteViewModel(snippetStore, scriptConverter, clipboardTextProvider);
        ViewModel.SnippetCommitted += OnViewModelSnippetCommitted;
        DataContext = ViewModel;

        Deactivated += OnWindowDeactivated;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
    }

    public bool AllowClose { get; set; }

    public SnippetPaletteViewModel ViewModel { get; }

    public event Action<SnippetEntry, ExpandedSnippet>? SnippetCommitted;
    public event Action? DismissRequested;

    public void OpenAndFocus(ChineseScriptMode scriptMode, IntPtr targetHwnd = default)
    {
        ViewModel.Refresh(scriptMode, clearQuery: true);
        var workArea = GetTargetMonitorWorkAreaDip(targetHwnd);
        PositionInWorkArea(workArea);

        Show();
        UpdateLayout();
        ClampPositionToWorkArea(workArea);
        Activate();
        ScrollSelectedIntoView();

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (IsVisible)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
        Deactivated -= OnWindowDeactivated;
        ViewModel.SnippetCommitted -= OnViewModelSnippetCommitted;
        base.OnClosed(e);
    }

    private void OnLanguageChanged(UiLanguage _)
    {
        if (Dispatcher.CheckAccess())
        {
            ViewModel.RefreshLocalizedStrings();
        }
        else
        {
            Dispatcher.BeginInvoke(() => ViewModel.RefreshLocalizedStrings());
        }
    }

    private void OnViewModelSnippetCommitted(SnippetEntry entry, ExpandedSnippet expanded)
    {
        SnippetCommitted?.Invoke(entry, expanded);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                if (DismissRequested is not null)
                {
                    DismissRequested.Invoke();
                }
                else
                {
                    Hide();
                }
                break;

            case Key.Down:
                e.Handled = true;
                ViewModel.MoveSelection(+1);
                ScrollSelectedIntoView();
                break;

            case Key.Up:
                e.Handled = true;
                ViewModel.MoveSelection(-1);
                ScrollSelectedIntoView();
                break;

            case Key.Enter:
                e.Handled = true;
                ViewModel.CommitSelected();
                break;
        }
    }

    private void ResultsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ScrollSelectedIntoView();
    }

    private void ResultsListBoxItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (sender is ListBoxItem { DataContext: SnippetPaletteItem item })
        {
            ViewModel.SelectedItem = item;
            ViewModel.CommitSelected();
            e.Handled = true;
        }
    }

    private void ResultsListBoxItem_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsVisible)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (IsVisible)
                {
                    SearchBox.Focus();
                }
            });
        }
    }

    private void ScrollSelectedIntoView()
    {
        if (ViewModel.SelectedItem is not null)
        {
            ResultsListBox.ScrollIntoView(ViewModel.SelectedItem);
        }
    }

    private void PositionInWorkArea(Rect workArea)
    {
        var windowWidth = ActualWidth > 0 ? ActualWidth : Width;
        var windowHeight = EstimateWindowHeight(windowWidth);

        var left = workArea.Left + (workArea.Width - windowWidth) / 2.0;
        var top = workArea.Top + Math.Max(24.0, (workArea.Height - windowHeight) * 0.28);

        Left = Math.Clamp(left, workArea.Left, Math.Max(workArea.Left, workArea.Right - windowWidth));
        Top = Math.Clamp(top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - windowHeight));
    }

    private void ClampPositionToWorkArea(Rect workArea)
    {
        var windowWidth = ActualWidth > 0 ? ActualWidth : Width;
        var windowHeight = ActualHeight > 0 ? ActualHeight : EstimateWindowHeight(windowWidth);

        Left = Math.Clamp(Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - windowWidth));
        Top = Math.Clamp(Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - windowHeight));
    }

    private double EstimateWindowHeight(double windowWidth)
    {
        if (Content is UIElement root)
        {
            root.Measure(new System.Windows.Size(windowWidth, MaxHeight));
            if (root.DesiredSize.Height > 0 && double.IsFinite(root.DesiredSize.Height))
            {
                return Math.Min(root.DesiredSize.Height, MaxHeight);
            }
        }

        return ActualHeight > 0 ? Math.Min(ActualHeight, MaxHeight) : 420.0;
    }

    private static Rect GetTargetMonitorWorkAreaDip(IntPtr targetHwnd)
    {
        var hMonitor = IntPtr.Zero;
        if (targetHwnd != IntPtr.Zero && Win32Native.IsWindow(targetHwnd))
        {
            hMonitor = Win32Native.MonitorFromWindow(targetHwnd, Win32Native.MONITOR_DEFAULTTONEAREST);
        }

        if (hMonitor == IntPtr.Zero && Win32Native.GetCursorPos(out var cursorPt))
        {
            hMonitor = Win32Native.MonitorFromPoint(cursorPt, Win32Native.MONITOR_DEFAULTTONEAREST);
        }

        if (hMonitor != IntPtr.Zero)
        {
            var mi = new Win32Native.MONITORINFO
            {
                cbSize = Marshal.SizeOf<Win32Native.MONITORINFO>()
            };

            if (Win32Native.GetMonitorInfo(hMonitor, ref mi))
            {
                var dpi = Win32Native.GetDpiForMonitorSafe(hMonitor);
                var scale = dpi / 96.0;
                return new Rect(
                    mi.rcWork.Left / scale,
                    mi.rcWork.Top / scale,
                    mi.rcWork.Width / scale,
                    mi.rcWork.Height / scale);
            }
        }

        return SystemParameters.WorkArea;
    }
}


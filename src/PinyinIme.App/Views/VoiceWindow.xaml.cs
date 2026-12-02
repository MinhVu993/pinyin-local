using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PinyinIme.App.Localization;
using PinyinIme.App.Native;
using PinyinIme.App.Services;
using PinyinIme.Core.Models;

namespace PinyinIme.App.Views;

public partial class VoiceWindow : Window
{
    private readonly VoiceRecognitionService _voiceService;
    private readonly Func<ChineseScriptMode> _getScriptMode;
    private readonly DispatcherTimer _elapsedTimer;

    private HwndSource? _hwndSource;
    private CancellationTokenSource? _downloadCts;
    private DateTime _recordStartUtc;
    private bool _isTranscribing;
    private bool _suppressUiEvents;

    private bool _isDragging;
    private System.Windows.Point _dragStartCursorDip;
    private double _dragStartLeft;
    private double _dragStartTop;

    public VoiceWindow(
        VoiceRecognitionService voiceService,
        Func<ChineseScriptMode> getScriptMode,
        VoiceModelSize initialModel,
        bool initialAutoCommit)
    {
        _voiceService = voiceService ?? throw new ArgumentNullException(nameof(voiceService));
        _getScriptMode = getScriptMode ?? throw new ArgumentNullException(nameof(getScriptMode));

        InitializeComponent();

        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _elapsedTimer.Tick += (_, _) =>
        {
            var elapsed = DateTime.UtcNow - _recordStartUtc;
            TimerText.Text = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
        };

        _voiceService.AudioLevelChanged += OnAudioLevelChanged;

        _suppressUiEvents = true;
        ModelCombo.SelectedIndex = (int)initialModel;
        AutoCommitCheck.IsChecked = initialAutoCommit;
        _suppressUiEvents = false;

        RefreshDevices();
        RefreshModelStatus();
        LocalizationManager.LanguageChanged += OnLanguageChanged;
    }

    public event Action<string>? TextRecognizedForInsert;
    public event Action<VoiceModelSize, bool>? VoiceSettingsChanged;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public void RefreshDevices()
    {
        var devices = VoiceRecognitionService.GetInputDevices();
        DeviceCombo.ItemsSource = devices;
        if (devices.Count > 0 && DeviceCombo.SelectedIndex < 0)
        {
            DeviceCombo.SelectedIndex = 0;
        }
    }

    private VoiceModelSize SelectedModel => ModelCombo.SelectedIndex switch
    {
        0 => VoiceModelSize.Tiny,
        2 => VoiceModelSize.Small,
        _ => VoiceModelSize.Base
    };

    private void RefreshModelStatus()
    {
        var model = SelectedModel;
        var ready = VoiceRecognitionService.IsModelDownloaded(model);
        ModelStatusBadge.Text = LocalizationManager.Get(ready ? "Str_Voice_StatusReady" : "Str_Voice_StatusNotDownloaded");
        DownloadPanel.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        RecordButton.IsEnabled = ready && !_isTranscribing;
    }

    private void OnLanguageChanged(UiLanguage _)
    {
        if (Dispatcher.CheckAccess())
        {
            RefreshDynamicTexts();
        }
        else
        {
            Dispatcher.BeginInvoke(RefreshDynamicTexts);
        }
    }

    private void RefreshDynamicTexts()
    {
        RefreshModelStatus();

        DownloadButton.Content = LocalizationManager.Get(
            _downloadCts is not null ? "Str_Voice_BtnCancelDownload" : "Str_Voice_BtnDownload");

        if (_downloadCts is null && DownloadPanel.Visibility == Visibility.Visible)
        {
            DownloadInfoText.Text = LocalizationManager.Get("Str_Voice_DownloadPrompt");
        }

        if (_isTranscribing)
        {
            RecordButton.Content = LocalizationManager.Get("Str_Voice_BtnTranscribing");
            StatusHintText.Text = LocalizationManager.Get("Str_Voice_HintProcessing");
        }
        else if (_voiceService.IsRecording)
        {
            RecordButton.Content = LocalizationManager.Get("Str_Voice_BtnStopRecord");
            StatusHintText.Text = LocalizationManager.Get("Str_Voice_HintListening");
        }
        else
        {
            RecordButton.Content = LocalizationManager.Get("Str_Voice_BtnStartRecord");
            if (string.IsNullOrEmpty(TranscriptBox.Text))
            {
                StatusHintText.Text = LocalizationManager.Get("Str_Voice_HintInitial");
            }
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
        _elapsedTimer.Stop();
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _voiceService.AudioLevelChanged -= OnAudioLevelChanged;
        _voiceService.CancelRecording();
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

    private void OnAudioLevelChanged(double level)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var maxWidth = Math.Max(1.0, (AudioLevelFill.Parent as FrameworkElement)?.ActualWidth ?? 360.0);
            AudioLevelFill.Width = Math.Clamp(level, 0.0, 1.0) * maxWidth;
        });
    }

    private void ModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        RefreshModelStatus();
        VoiceSettingsChanged?.Invoke(SelectedModel, AutoCommitCheck.IsChecked == true);
    }

    private void AutoCommitCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        VoiceSettingsChanged?.Invoke(SelectedModel, AutoCommitCheck.IsChecked == true);
    }

    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is not null)
        {
            _downloadCts.Cancel();
            return;
        }

        var model = SelectedModel;
        _downloadCts = new CancellationTokenSource();
        DownloadButton.Content = LocalizationManager.Get("Str_Voice_BtnCancelDownload");
        DownloadProgressBar.Value = 0;
        DownloadProgressBar.Visibility = Visibility.Visible;
        ModelCombo.IsEnabled = false;
        RecordButton.IsEnabled = false;
        DownloadInfoText.Text = LocalizationManager.Format("Str_Voice_DownloadingFormat", model);

        var progress = new Progress<double>(p =>
        {
            DownloadProgressBar.Value = p * 100.0;
            DownloadInfoText.Text = LocalizationManager.Format("Str_Voice_DownloadingPctFormat", model, (int)(p * 100));
        });

        try
        {
            await VoiceRecognitionService.DownloadModelAsync(model, progress, _downloadCts.Token);
            StatusHintText.Text = LocalizationManager.Format("Str_Voice_DownloadDoneFormat", model);
        }
        catch (OperationCanceledException)
        {
            DownloadInfoText.Text = LocalizationManager.Get("Str_Voice_DownloadCanceled");
        }
        catch (Exception ex)
        {
            DownloadInfoText.Text = LocalizationManager.Format("Str_Voice_DownloadErrorFormat", ex.Message);
        }
        finally
        {
            _downloadCts.Dispose();
            _downloadCts = null;
            DownloadButton.Content = LocalizationManager.Get("Str_Voice_BtnDownload");
            DownloadProgressBar.Visibility = Visibility.Collapsed;
            ModelCombo.IsEnabled = true;
            RefreshModelStatus();
        }
    }

    private async void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTranscribing) return;

        if (!_voiceService.IsRecording)
        {
            if (!VoiceRecognitionService.IsModelDownloaded(SelectedModel))
            {
                RefreshModelStatus();
                StatusHintText.Text = LocalizationManager.Get("Str_Voice_HintNeedModel");
                return;
            }

            try
            {
                var deviceNumber = DeviceCombo.SelectedValue is int d ? d : 0;
                _voiceService.StartRecording(deviceNumber);
                _recordStartUtc = DateTime.UtcNow;
                TimerText.Text = "00:00";
                _elapsedTimer.Start();
                RecordButton.Content = LocalizationManager.Get("Str_Voice_BtnStopRecord");
                ModelCombo.IsEnabled = false;
                DeviceCombo.IsEnabled = false;
                StatusHintText.Text = LocalizationManager.Get("Str_Voice_HintListening");
            }
            catch (Exception ex)
            {
                StatusHintText.Text = LocalizationManager.Format("Str_Voice_HintMicErrorFormat", ex.Message);
            }
        }
        else
        {
            _elapsedTimer.Stop();
            _isTranscribing = true;
            RecordButton.IsEnabled = false;
            RecordButton.Content = LocalizationManager.Get("Str_Voice_BtnTranscribing");
            StatusHintText.Text = LocalizationManager.Get("Str_Voice_HintProcessing");

            try
            {
                var text = await _voiceService.StopAndTranscribeAsync(SelectedModel, _getScriptMode());
                if (string.IsNullOrWhiteSpace(text))
                {
                    StatusHintText.Text = LocalizationManager.Get("Str_Voice_HintNoSpeech");
                }
                else
                {
                    TranscriptBox.Text = text;
                    if (AutoCommitCheck.IsChecked == true)
                    {
                        TextRecognizedForInsert?.Invoke(text);
                        StatusHintText.Text = LocalizationManager.Format("Str_Voice_HintInsertedFormat", text);
                    }
                    else
                    {
                        StatusHintText.Text = LocalizationManager.Get("Str_Voice_HintDoneManual");
                    }
                }
            }
            catch (Exception ex)
            {
                StatusHintText.Text = LocalizationManager.Format("Str_Voice_HintTranscribeErrorFormat", ex.Message);
            }
            finally
            {
                _isTranscribing = false;
                RecordButton.Content = LocalizationManager.Get("Str_Voice_BtnStartRecord");
                ModelCombo.IsEnabled = true;
                DeviceCombo.IsEnabled = true;
                RefreshModelStatus();
            }
        }
    }

    private void InsertButton_Click(object sender, RoutedEventArgs e)
    {
        var text = TranscriptBox.Text?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            TextRecognizedForInsert?.Invoke(text);
            StatusHintText.Text = LocalizationManager.Format("Str_Voice_HintInsertedFormat", text);
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        TranscriptBox.Clear();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_voiceService.IsRecording)
        {
            _elapsedTimer.Stop();
            _voiceService.CancelRecording();
            RecordButton.Content = LocalizationManager.Get("Str_Voice_BtnStartRecord");
            ModelCombo.IsEnabled = true;
            DeviceCombo.IsEnabled = true;
        }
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

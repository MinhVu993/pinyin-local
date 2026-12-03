using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using PinyinIme.Linux.Services;

namespace PinyinIme.Linux.Views;

public partial class VoiceWindow : Window
{
    private readonly SettingsStore _settingsStore;
    private readonly UserSettings _settings;
    private readonly LinuxVoiceRecognitionService _voiceService;
    private readonly CancellationTokenSource _cts = new();
    private bool _isInitializing = true;
    private bool _isBusy;

    public VoiceWindow()
    {
        InitializeComponent();

        _settingsStore = new SettingsStore(SettingsStore.DefaultFilePath);
        (_settings, _, _) = _settingsStore.Load();
        LinuxThemeManager.ApplySkin(_settings.SkinId);

        _voiceService = new LinuxVoiceRecognitionService(new ScriptConverter());

        CmbModel.SelectedIndex = _settings.VoiceModel switch
        {
            VoiceModelSize.Tiny => 0,
            VoiceModelSize.Small => 2,
            _ => 1
        };
        ChkAutoCommit.IsChecked = _settings.VoiceAutoCommit;

        ApplyLocalization(_settings.UiLanguage);
        _isInitializing = false;
        UpdateReadyStatus();
    }

    protected override void OnClosed(EventArgs e)
    {
        _cts.Cancel();
        _voiceService.Dispose();
        _cts.Dispose();
        base.OnClosed(e);
    }

    private VoiceModelSize SelectedModel => CmbModel.SelectedIndex switch
    {
        0 => VoiceModelSize.Tiny,
        2 => VoiceModelSize.Small,
        _ => VoiceModelSize.Base
    };

    private void OnModelSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        _settings.VoiceModel = SelectedModel;
        _settingsStore.Save(_settings);
        UpdateReadyStatus();
    }

    private void OnAutoCommitChanged(object? sender, RoutedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        _settings.VoiceAutoCommit = ChkAutoCommit.IsChecked == true;
        _settingsStore.Save(_settings);
    }

    private async void OnRecordToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (_voiceService.IsRecording)
        {
            await StopAndTranscribeAsync();
            return;
        }

        await EnsureModelAndStartRecordingAsync();
    }

    private async Task EnsureModelAndStartRecordingAsync()
    {
        var model = SelectedModel;
        if (!LinuxVoiceRecognitionService.IsModelDownloaded(model))
        {
            _isBusy = true;
            BtnRecord.IsEnabled = false;
            DownloadProgress.IsVisible = true;
            DownloadProgress.Value = 0;

            TxtStatus.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => $"Downloading Whisper {model} model...",
                UiLanguage.Chinese => $"正在下载 Whisper {model} 模型...",
                _ => $"Đang tải mô hình Whisper {model}..."
            };

            try
            {
                var progress = new Progress<double>(p =>
                {
                    Dispatcher.UIThread.Post(() => DownloadProgress.Value = Math.Clamp(p * 100.0, 0, 100));
                });

                await LinuxVoiceRecognitionService.DownloadModelAsync(model, progress, _cts.Token);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = ex.Message;
                return;
            }
            finally
            {
                DownloadProgress.IsVisible = false;
                BtnRecord.IsEnabled = true;
                _isBusy = false;
            }
        }

        try
        {
            _voiceService.StartRecording();
            BtnRecord.Content = _settings.UiLanguage switch
            {
                UiLanguage.English => "Stop & Transcribe",
                UiLanguage.Chinese => "停止并识别",
                _ => "Dừng & nhận dạng"
            };
            TxtStatus.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => "Listening... Speak Chinese now.",
                UiLanguage.Chinese => "正在录音... 请说中文。",
                _ => "Đang ghi âm... Hãy nói tiếng Trung."
            };
        }
        catch (Exception ex)
        {
            TxtStatus.Text = ex.Message;
        }
    }

    private async Task StopAndTranscribeAsync()
    {
        _isBusy = true;
        BtnRecord.IsEnabled = false;
        TxtStatus.Text = _settings.UiLanguage switch
        {
            UiLanguage.English => "Transcribing...",
            UiLanguage.Chinese => "正在识别...",
            _ => "Đang nhận dạng..."
        };

        try
        {
            var text = await _voiceService.StopAndTranscribeAsync(SelectedModel, _settings.ScriptMode, _cts.Token);
            if (string.IsNullOrWhiteSpace(text))
            {
                TxtStatus.Text = _settings.UiLanguage switch
                {
                    UiLanguage.English => "No speech detected.",
                    UiLanguage.Chinese => "未检测到语音。",
                    _ => "Không phát hiện giọng nói."
                };
                return;
            }

            TxtTranscript.Text = string.IsNullOrWhiteSpace(TxtTranscript.Text)
                ? text
                : $"{TxtTranscript.Text.TrimEnd()} {text}";

            if (_settings.VoiceAutoCommit)
            {
                await CommitTextAsync(text);
            }
            else
            {
                TxtStatus.Text = _settings.UiLanguage switch
                {
                    UiLanguage.English => "Done. Click Insert to commit.",
                    UiLanguage.Chinese => "识别完成，点击插入提交。",
                    _ => "Hoàn tất. Nhấn Chèn văn bản để gửi."
                };
            }
        }
        catch (Exception ex)
        {
            TxtStatus.Text = ex.Message;
        }
        finally
        {
            BtnRecord.IsEnabled = true;
            BtnRecord.Content = GetStartRecordLabel(_settings.UiLanguage);
            _isBusy = false;
        }
    }

    private async void OnInsertClick(object? sender, RoutedEventArgs e)
    {
        var text = TxtTranscript.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        await CommitTextAsync(text);
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        TxtTranscript.Text = string.Empty;
        UpdateReadyStatus();
    }

    private async Task CommitTextAsync(string text)
    {
        if (_settings.EnableTypingStats)
        {
            var hanziCount = JsonTypingStatsStore.CountHanziChars(text);
            if (hanziCount > 0)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        using var stats = new JsonTypingStatsStore(JsonTypingStatsStore.DefaultFilePath);
                        stats.RecordVoiceCommit(hanziCount);
                    }
                    catch
                    {
                        // Best-effort analytics persistence.
                    }
                });
            }
        }

        var sent = await LinuxCommitBridge.TrySendCommitAsync(text, 0);
        if (sent)
        {
            TxtStatus.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => "Inserted via IBus.",
                UiLanguage.Chinese => "已通过 IBus 插入。",
                _ => "Đã chèn qua IBus."
            };
        }
        else
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(text);
            }

            TxtStatus.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => "IBus not active — copied transcript to clipboard.",
                UiLanguage.Chinese => "IBus 未运行 — 已复制到剪贴板。",
                _ => "IBus chưa chạy — đã sao chép vào khay nhớ tạm."
            };
        }
    }

    private void UpdateReadyStatus()
    {
        var recorder = LinuxVoiceRecognitionService.DetectRecorderTool();
        if (recorder is null)
        {
            TxtStatus.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => "Warning: pw-record / parecord / arecord not found in PATH.",
                UiLanguage.Chinese => "警告：未找到 pw-record / parecord / arecord。",
                _ => "Cảnh báo: không tìm thấy pw-record / parecord / arecord."
            };
            return;
        }

        var downloaded = LinuxVoiceRecognitionService.IsModelDownloaded(SelectedModel);
        TxtStatus.Text = _settings.UiLanguage switch
        {
            UiLanguage.English => downloaded
                ? $"Ready ({recorder}, model {SelectedModel} cached)."
                : $"Ready ({recorder}). Model {SelectedModel} will download on first record.",
            UiLanguage.Chinese => downloaded
                ? $"就绪（{recorder}，已缓存 {SelectedModel} 模型）。"
                : $"就绪（{recorder}）。首次录音将自动下载 {SelectedModel} 模型。",
            _ => downloaded
                ? $"Sẵn sàng ({recorder}, đã tải mô hình {SelectedModel})."
                : $"Sẵn sàng ({recorder}). Mô hình {SelectedModel} sẽ tự tải khi ghi âm."
        };
    }

    private static string GetStartRecordLabel(UiLanguage lang) => lang switch
    {
        UiLanguage.English => "Start Recording",
        UiLanguage.Chinese => "开始录音",
        _ => "Bắt đầu ghi âm"
    };

    private void ApplyLocalization(UiLanguage lang)
    {
        BtnRecord.Content = GetStartRecordLabel(lang);

        switch (lang)
        {
            case UiLanguage.English:
                Title = "Pinyin VG — Voice-to-Text";
                TxtHeader.Text = "Voice-to-Text (Offline Whisper)";
                LblModel.Text = "Model:";
                ChkAutoCommit.Content = "Auto-commit";
                TxtTranscript.Watermark = "Recognized Chinese text will appear here...";
                BtnClear.Content = "Clear";
                BtnInsert.Content = "Insert Text";
                break;

            case UiLanguage.Chinese:
                Title = "Pinyin VG — 离线语音输入";
                TxtHeader.Text = "离线语音输入 (Whisper)";
                LblModel.Text = "模型：";
                ChkAutoCommit.Content = "自动上屏";
                TxtTranscript.Watermark = "识别的中文文本将显示在此处...";
                BtnClear.Content = "清空";
                BtnInsert.Content = "插入文本";
                break;

            default:
                Title = "Pinyin VG — Nhận dạng giọng nói";
                TxtHeader.Text = "Nhận dạng giọng nói (Whisper Offline)";
                LblModel.Text = "Mô hình:";
                ChkAutoCommit.Content = "Tự động chèn";
                TxtTranscript.Watermark = "Văn bản nhận dạng sẽ hiển thị tại đây...";
                BtnClear.Content = "Xóa";
                BtnInsert.Content = "Chèn văn bản";
                break;
        }
    }
}

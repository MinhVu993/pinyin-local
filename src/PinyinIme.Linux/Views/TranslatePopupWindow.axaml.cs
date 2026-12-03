using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using PinyinIme.Linux.Services;

namespace PinyinIme.Linux.Views;

public partial class TranslatePopupWindow : Window
{
    private readonly UserSettings _settings;
    private readonly DictionaryRepository? _dictionary;
    private readonly HanziLookupService? _lookupService;
    private readonly LinuxOnlineTranslator _translator = new();

    private CancellationTokenSource? _translateCts;
    private bool _isInitializing = true;

    public TranslatePopupWindow()
    {
        InitializeComponent();

        var settingsStore = new SettingsStore(SettingsStore.DefaultFilePath);
        (_settings, _, _) = settingsStore.Load();
        LinuxThemeManager.ApplySkin(_settings.SkinId);

        var dictPath = ResolveAssetPath("data", "pinyin_dict.db");
        if (File.Exists(dictPath))
        {
            _dictionary = new DictionaryRepository(dictPath);
            _lookupService = new HanziLookupService(_dictionary, new ScriptConverter());
        }

        CmbTargetLang.SelectedIndex = 0;
        ApplyLocalization(_settings.UiLanguage);

        KeyDown += OnPopupKeyDown;
        Opened += OnWindowOpened;

        _isInitializing = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        _translateCts?.Cancel();
        _translateCts?.Dispose();
        _dictionary?.Dispose();
        base.OnClosed(e);
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        var initialText = await Task.Run(ReadLinuxSelectionOrClipboard);
        if (!string.IsNullOrWhiteSpace(initialText))
        {
            TxtInput.Text = initialText.Trim();
            await TranslateCurrentInputAsync();
        }
        else
        {
            TxtInput.Focus();
            TxtTranslation.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => "Highlight Chinese text anywhere or type/paste above, then press Translate.",
                UiLanguage.Chinese => "选中任意中文文本或在上方输入/粘贴，然后点击翻译。",
                _ => "Bôi đen đoạn tiếng Trung bất kỳ hoặc dán/nhập vào ô trên rồi nhấn Dịch."
            };
        }
    }

    private void OnPopupKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _ = TranslateCurrentInputAsync();
        }
    }

    private void OnInputTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        UpdateOfflineLookup(TxtInput.Text);
    }

    private async void OnTargetLangChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        await TranslateCurrentInputAsync();
    }

    private async void OnTranslateClick(object? sender, RoutedEventArgs e)
    {
        await TranslateCurrentInputAsync();
    }

    private async void OnCopyTranslationClick(object? sender, RoutedEventArgs e)
    {
        var text = TxtTranslation.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
            TxtStatus.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => "Copied translation to clipboard.",
                UiLanguage.Chinese => "已复制译文到剪贴板。",
                _ => "Đã sao chép bản dịch vào khay nhớ tạm."
            };
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private string ResolveTargetLang(string inputText)
    {
        if (CmbTargetLang.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            if (!string.Equals(tag, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return tag;
            }
        }

        // Auto-detect direction: Hanzi -> Vietnamese/English; Vietnamese/Latin -> Chinese (Simplified or Traditional).
        if (JsonTypingStatsStore.CountHanziChars(inputText) > 0)
        {
            return _settings.UiLanguage == UiLanguage.English ? "en" : "vi";
        }

        return _settings.ScriptMode == ChineseScriptMode.Traditional ? "zh-TW" : "zh-CN";
    }

    private HoverLookupResult? UpdateOfflineLookup(string? rawText)
    {
        var text = rawText?.Trim();
        if (string.IsNullOrWhiteSpace(text) || _lookupService is null)
        {
            PinyinCard.IsVisible = false;
            BreakdownCard.IsVisible = false;
            return null;
        }

        var lookup = _lookupService.LookupSentence(text);
        if (lookup is null)
        {
            PinyinCard.IsVisible = false;
            BreakdownCard.IsVisible = false;
            return null;
        }

        if (!string.IsNullOrWhiteSpace(lookup.PinyinTone))
        {
            TxtPinyin.Text = lookup.PinyinTone;
            PinyinCard.IsVisible = true;
        }
        else
        {
            PinyinCard.IsVisible = false;
        }

        if (!string.IsNullOrWhiteSpace(lookup.HanViet))
        {
            TxtHanViet.Text = $"Hán-Việt: {lookup.HanViet}";
            TxtHanViet.IsVisible = true;
        }
        else
        {
            TxtHanViet.IsVisible = false;
        }

        if (lookup.CharBreakdown is { Count: > 0 })
        {
            var sb = new StringBuilder();
            foreach (var item in lookup.CharBreakdown.Take(16))
            {
                if (sb.Length > 0)
                {
                    sb.AppendLine();
                }

                sb.Append(item.Char);
                if (!string.IsNullOrWhiteSpace(item.PinyinTone))
                {
                    sb.Append($" ({item.PinyinTone})");
                }

                if (!string.IsNullOrWhiteSpace(item.HanViet))
                {
                    sb.Append($" · {item.HanViet}");
                }

                if (!string.IsNullOrWhiteSpace(item.MeaningVi))
                {
                    sb.Append($" — {item.MeaningVi}");
                }
            }

            TxtBreakdown.Text = sb.ToString();
            BreakdownCard.IsVisible = sb.Length > 0;
        }
        else
        {
            BreakdownCard.IsVisible = false;
        }

        return lookup;
    }

    private async Task TranslateCurrentInputAsync()
    {
        var text = TxtInput.Text?.Trim();
        var offline = UpdateOfflineLookup(text);

        if (string.IsNullOrWhiteSpace(text))
        {
            TxtTranslation.Text = string.Empty;
            TxtStatus.Text = string.Empty;
            return;
        }

        _translateCts?.Cancel();
        _translateCts?.Dispose();
        _translateCts = new CancellationTokenSource();
        var ct = _translateCts.Token;

        var targetLang = ResolveTargetLang(text);
        TxtTranslation.Text = _settings.UiLanguage switch
        {
            UiLanguage.English => "Translating...",
            UiLanguage.Chinese => "正在翻译...",
            _ => "Đang dịch..."
        };
        TxtStatus.Text = string.Empty;

        var translated = await _translator.TranslateAsync(text, targetLang, "auto", ct);
        if (ct.IsCancellationRequested)
        {
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(translated))
            {
                TxtTranslation.Text = translated;
                if (targetLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                {
                    UpdateOfflineLookup(translated);
                }
                TxtStatus.Text = _settings.UiLanguage switch
                {
                    UiLanguage.English => "Online translation ready.",
                    UiLanguage.Chinese => "在线翻译完成。",
                    _ => "Đã dịch trực tuyến."
                };
            }
            else if (!string.IsNullOrWhiteSpace(offline?.OfflineGlossFallback))
            {
                TxtTranslation.Text = offline.OfflineGlossFallback;
                TxtStatus.Text = _settings.UiLanguage switch
                {
                    UiLanguage.English => "Offline fallback (network unavailable).",
                    UiLanguage.Chinese => "离线词义回退（网络不可用）。",
                    _ => "Nghĩa offline dự phòng (không có mạng)."
                };
            }
            else if (!string.IsNullOrWhiteSpace(offline?.MeaningVi))
            {
                TxtTranslation.Text = offline.MeaningVi;
                TxtStatus.Text = _settings.UiLanguage switch
                {
                    UiLanguage.English => "Offline dictionary match.",
                    UiLanguage.Chinese => "离线词典匹配。",
                    _ => "Kết quả từ điển offline."
                };
            }
            else
            {
                TxtTranslation.Text = _settings.UiLanguage switch
                {
                    UiLanguage.English => "Could not translate right now. Please check your internet connection.",
                    UiLanguage.Chinese => "暂时无法翻译，请检查网络连接。",
                    _ => "Không thể dịch lúc này. Vui lòng kiểm tra kết nối mạng."
                };
            }
        });
    }

    /// <summary>
    /// Reads currently highlighted text (PRIMARY selection) on Wayland/X11, falling back to clipboard.
    /// Each probe has a 400ms timeout and never throws.
    /// </summary>
    public static string? ReadLinuxSelectionOrClipboard()
    {
        (string FileName, string Args)[] probes =
        [
            ("wl-paste", "--primary --no-newline"),
            ("xclip", "-o -selection primary"),
            ("xsel", "-o -p"),
            ("wl-paste", "--no-newline"),
            ("xclip", "-o -selection clipboard"),
            ("xsel", "-o -b")
        ];

        foreach (var (fileName, args) in probes)
        {
            var output = TryRunClipCommand(fileName, args, timeoutMs: 400);
            if (!string.IsNullOrWhiteSpace(output))
            {
                return output.Trim();
            }
        }

        return null;
    }

    private static string? TryRunClipCommand(string fileName, string arguments, int timeoutMs)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                }
            };

            if (!proc.Start())
            {
                return null;
            }

            var outputTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return null;
            }

            if (proc.ExitCode != 0)
            {
                return null;
            }

            var result = outputTask.GetAwaiter().GetResult();
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }
        catch
        {
            return null;
        }
    }

    private void ApplyLocalization(UiLanguage lang)
    {
        switch (lang)
        {
            case UiLanguage.English:
                Title = "Pinyin VG — Quick Translate";
                TxtHeader.Text = "Quick Sentence Translate (Ctrl+Shift+T)";
                CmbItemAuto.Content = "Auto (ZH ↔ VI/EN)";
                BtnTranslate.Content = "Translate";
                TxtInput.Watermark = "Paste or type Chinese or Vietnamese text... (Ctrl+Enter)";
                LblPinyin.Text = "Pinyin:";
                LblTranslation.Text = "Translation:";
                LblBreakdown.Text = "Offline Phrase Breakdown:";
                BtnCopy.Content = "Copy Translation";
                BtnClose.Content = "Close (Esc)";
                break;

            case UiLanguage.Chinese:
                Title = "Pinyin VG — 快捷整句翻译";
                TxtHeader.Text = "快捷整句翻译 (Ctrl+Shift+T)";
                CmbItemAuto.Content = "自动 (中 ↔ 越)";
                BtnTranslate.Content = "翻译";
                TxtInput.Watermark = "粘贴或输入中文或越南语... (Ctrl+Enter)";
                LblPinyin.Text = "拼音：";
                LblTranslation.Text = "译文：";
                LblBreakdown.Text = "离线词义分解：";
                BtnCopy.Content = "复制译文";
                BtnClose.Content = "关闭 (Esc)";
                break;

            default:
                Title = "Pinyin VG — Dịch nhanh";
                TxtHeader.Text = "Dịch nhanh cả câu (Ctrl+Shift+T)";
                CmbItemAuto.Content = "Tự động (Hoa ↔ Việt)";
                BtnTranslate.Content = "Dịch";
                TxtInput.Watermark = "Dán hoặc nhập tiếng Trung hoặc tiếng Việt... (Ctrl+Enter)";
                LblPinyin.Text = "Pinyin:";
                LblTranslation.Text = "Bản dịch:";
                LblBreakdown.Text = "Phân tích từ (Offline):";
                BtnCopy.Content = "Sao chép bản dịch";
                BtnClose.Content = "Đóng (Esc)";
                break;
        }
    }

    private static string ResolveAssetPath(string subDir, string fileName)
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            System.IO.Path.Combine(baseDir, subDir, fileName),
            System.IO.Path.Combine("/usr/share/pinyin-vg", subDir, fileName),
            System.IO.Path.Combine(baseDir, fileName)
        ];

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return candidates[0];
    }
}

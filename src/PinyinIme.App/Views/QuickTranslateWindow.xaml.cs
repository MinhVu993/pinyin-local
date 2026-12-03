using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PinyinIme.App.Localization;
using PinyinIme.App.Services;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.App.Views;

public partial class QuickTranslateWindow : Window
{
    private readonly HanziLookupService _lookupService;
    private readonly OnlineSentenceTranslator _translator;
    private readonly Func<ChineseScriptMode> _getScriptMode;

    private CancellationTokenSource? _translateCts;
    private bool _isInitializing = true;

    public QuickTranslateWindow(
        HanziLookupService lookupService,
        OnlineSentenceTranslator translator,
        Func<ChineseScriptMode> getScriptMode)
    {
        InitializeComponent();

        _lookupService = lookupService ?? throw new ArgumentNullException(nameof(lookupService));
        _translator = translator ?? throw new ArgumentNullException(nameof(translator));
        _getScriptMode = getScriptMode ?? throw new ArgumentNullException(nameof(getScriptMode));

        PreviewKeyDown += OnWindowPreviewKeyDown;
        ApplyLocalization();
        _isInitializing = false;
    }

    public void OpenWithText(string? initialText)
    {
        ApplyLocalization();

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();

        var trimmed = initialText?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmed))
        {
            TxtInput.Text = trimmed;
            _ = TranslateCurrentInputAsync();
        }
        else
        {
            TxtInput.Text = string.Empty;
            PinyinCard.Visibility = Visibility.Collapsed;
            BreakdownCard.Visibility = Visibility.Collapsed;
            TxtTranslation.Text = LocalizationManager.CurrentLanguage switch
            {
                UiLanguage.English => "Highlight text anywhere and press Ctrl+Shift+T, or type/paste above.",
                UiLanguage.Chinese => "选中任意文本后按 Ctrl+Shift+T，或在上方输入/粘贴。",
                _ => "Bôi đen văn bản bất kỳ rồi nhấn Ctrl+Shift+T, hoặc dán/nhập vào ô trên."
            };
            TxtStatus.Text = string.Empty;
            TxtInput.Focus();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _translateCts?.Cancel();
        e.Cancel = true;
        Hide();
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Hide();
        }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            _ = TranslateCurrentInputAsync();
        }
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        UpdateOfflineLookup(TxtInput.Text);
    }

    private void OnTargetLangChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        _ = TranslateCurrentInputAsync();
    }

    private void OnTranslateClick(object sender, RoutedEventArgs e)
    {
        _ = TranslateCurrentInputAsync();
    }

    private void OnCopyTranslationClick(object sender, RoutedEventArgs e)
    {
        var text = TxtTranslation.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(text);
            TxtStatus.Text = LocalizationManager.CurrentLanguage switch
            {
                UiLanguage.English => "Copied translation to clipboard.",
                UiLanguage.Chinese => "已复制译文到剪贴板。",
                _ => "Đã sao chép bản dịch vào khay nhớ tạm."
            };
        }
        catch
        {
            // Ignore clipboard lock errors.
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Hide();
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

        if (JsonTypingStatsStore.CountHanziChars(inputText) > 0)
        {
            return LocalizationManager.CurrentLanguage == UiLanguage.English ? "en" : "vi";
        }

        return _getScriptMode() == ChineseScriptMode.Traditional ? "zh-TW" : "zh-CN";
    }

    private HoverLookupResult? UpdateOfflineLookup(string? rawText)
    {
        var text = rawText?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            PinyinCard.Visibility = Visibility.Collapsed;
            BreakdownCard.Visibility = Visibility.Collapsed;
            return null;
        }

        var lookup = _lookupService.LookupSentence(text);
        if (lookup is null)
        {
            PinyinCard.Visibility = Visibility.Collapsed;
            BreakdownCard.Visibility = Visibility.Collapsed;
            return null;
        }

        if (!string.IsNullOrWhiteSpace(lookup.PinyinTone))
        {
            TxtPinyin.Text = lookup.PinyinTone;
            PinyinCard.Visibility = Visibility.Visible;
        }
        else
        {
            PinyinCard.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(lookup.HanViet))
        {
            TxtHanViet.Text = $"Hán-Việt: {lookup.HanViet}";
            TxtHanViet.Visibility = Visibility.Visible;
        }
        else
        {
            TxtHanViet.Visibility = Visibility.Collapsed;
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
            BreakdownCard.Visibility = sb.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            BreakdownCard.Visibility = Visibility.Collapsed;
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
        TxtTranslation.Text = LocalizationManager.CurrentLanguage switch
        {
            UiLanguage.English => "Translating...",
            UiLanguage.Chinese => "正在翻译...",
            _ => "Đang dịch..."
        };
        TxtStatus.Text = string.Empty;

        var translated = await _translator.TranslateAsync(text, targetLang, "auto", ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested)
        {
            return;
        }

        await Dispatcher.InvokeAsync(() =>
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

                TxtStatus.Text = LocalizationManager.CurrentLanguage switch
                {
                    UiLanguage.English => "Online translation ready.",
                    UiLanguage.Chinese => "在线翻译完成。",
                    _ => "Đã dịch trực tuyến."
                };
            }
            else if (!string.IsNullOrWhiteSpace(offline?.OfflineGlossFallback))
            {
                TxtTranslation.Text = offline.OfflineGlossFallback;
                TxtStatus.Text = LocalizationManager.CurrentLanguage switch
                {
                    UiLanguage.English => "Offline fallback (network unavailable).",
                    UiLanguage.Chinese => "离线词义回退（网络不可用）。",
                    _ => "Nghĩa offline dự phòng (không có mạng)."
                };
            }
            else if (!string.IsNullOrWhiteSpace(offline?.MeaningVi))
            {
                TxtTranslation.Text = offline.MeaningVi;
                TxtStatus.Text = LocalizationManager.CurrentLanguage switch
                {
                    UiLanguage.English => "Offline dictionary match.",
                    UiLanguage.Chinese => "离线词典匹配。",
                    _ => "Kết quả từ điển offline."
                };
            }
            else
            {
                TxtTranslation.Text = LocalizationManager.CurrentLanguage switch
                {
                    UiLanguage.English => "Could not translate right now. Please check your internet connection.",
                    UiLanguage.Chinese => "暂时无法翻译，请检查网络连接。",
                    _ => "Không thể dịch lúc này. Vui lòng kiểm tra kết nối mạng."
                };
            }
        });
    }

    private void ApplyLocalization()
    {
        switch (LocalizationManager.CurrentLanguage)
        {
            case UiLanguage.English:
                Title = "Pinyin VG — Quick Translate";
                TxtHeader.Text = "Quick Sentence Translate (Ctrl+Shift+T)";
                CmbItemAuto.Content = "Auto (ZH ↔ VI/EN)";
                BtnTranslate.Content = "Translate";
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
                LblPinyin.Text = "Pinyin:";
                LblTranslation.Text = "Bản dịch:";
                LblBreakdown.Text = "Phân tích từ (Offline):";
                BtnCopy.Content = "Sao chép bản dịch";
                BtnClose.Content = "Đóng (Esc)";
                break;
        }
    }
}

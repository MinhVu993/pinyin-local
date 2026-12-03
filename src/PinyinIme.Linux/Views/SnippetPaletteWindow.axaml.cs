using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using PinyinIme.Linux.Services;

namespace PinyinIme.Linux.Views;

public partial class SnippetPaletteWindow : Window
{
    private readonly UserSettings _settings;
    private readonly JsonSnippetStore _snippetStore;
    private readonly ScriptConverter _scriptConverter = new();

    private IReadOnlyList<SnippetEntry> _filtered = Array.Empty<SnippetEntry>();
    private string? _selectedCategory;

    public SnippetPaletteWindow()
    {
        InitializeComponent();

        var settingsStore = new SettingsStore(SettingsStore.DefaultFilePath);
        (_settings, _, _) = settingsStore.Load();
        LinuxThemeManager.ApplySkin(_settings.SkinId);

        _snippetStore = new JsonSnippetStore(JsonSnippetStore.DefaultFilePath);

        ApplyLocalization(_settings.UiLanguage);
        BuildCategoryChips();
        RefreshSnippets();

        KeyDown += OnPaletteKeyDown;
        Opened += (_, _) => TxtSearch.Focus();
    }

    private void BuildCategoryChips()
    {
        CategoryChipsPanel.Children.Clear();
        var allLabel = _settings.UiLanguage switch
        {
            UiLanguage.English => "All",
            UiLanguage.Chinese => "全部",
            _ => "Tất cả"
        };

        CategoryChipsPanel.Children.Add(CreateChipButton(allLabel, null));
        foreach (var cat in _snippetStore.GetCategories())
        {
            CategoryChipsPanel.Children.Add(CreateChipButton(cat, cat));
        }
    }

    private Button CreateChipButton(string label, string? categoryValue)
    {
        var isSelected = string.Equals(_selectedCategory, categoryValue, StringComparison.Ordinal);
        var btn = new Button
        {
            Content = label,
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(14),
            FontSize = 12,
            Background = isSelected
                ? (this.FindResource("ImeAccentSoftBrush") as IBrush ?? Brushes.LightBlue)
                : (this.FindResource("ImeBadgeBgBrush") as IBrush ?? Brushes.LightGray),
            Foreground = isSelected
                ? (this.FindResource("ImeAccentBrush") as IBrush ?? Brushes.DodgerBlue)
                : (this.FindResource("ImeBadgeTextBrush") as IBrush ?? Brushes.Black)
        };

        btn.Click += (_, _) =>
        {
            _selectedCategory = categoryValue;
            BuildCategoryChips();
            RefreshSnippets();
        };

        return btn;
    }

    private void RefreshSnippets()
    {
        var query = TxtSearch.Text?.Trim();
        _filtered = _snippetStore.GetAll(_selectedCategory, string.IsNullOrEmpty(query) ? null : query);

        LstSnippets.ItemsSource = _filtered
            .Select(s => $"/{s.Trigger}  ·  {s.Title}  [{s.Category}]\n    {SnippetExpander.BuildSingleLineSnippetPreview(s.Content, 56)}")
            .ToList();

        if (_filtered.Count > 0)
        {
            LstSnippets.SelectedIndex = 0;
        }
        else
        {
            TxtPreview.Text = string.Empty;
        }
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        RefreshSnippets();
    }

    private void OnSnippetSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var idx = LstSnippets.SelectedIndex;
        if (idx < 0 || idx >= _filtered.Count)
        {
            TxtPreview.Text = string.Empty;
            return;
        }

        var item = _filtered[idx];
        TxtPreview.Text = SnippetExpander.FormatPreview(
            item.Content,
            DateTimeOffset.Now,
            _settings.ScriptMode,
            _scriptConverter,
            clipboardProvider: null,
            cursorMarker: "│");
    }

    private async void OnSnippetDoubleTapped(object? sender, TappedEventArgs e)
    {
        await CommitSelectedSnippetAsync();
    }

    private async void OnInsertClick(object? sender, RoutedEventArgs e)
    {
        await CommitSelectedSnippetAsync();
    }

    private async void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                Close();
                break;

            case Key.Down:
                if (_filtered.Count > 0)
                {
                    LstSnippets.SelectedIndex = (LstSnippets.SelectedIndex + 1) % _filtered.Count;
                    e.Handled = true;
                }
                break;

            case Key.Up:
                if (_filtered.Count > 0)
                {
                    var next = LstSnippets.SelectedIndex - 1;
                    LstSnippets.SelectedIndex = next < 0 ? _filtered.Count - 1 : next;
                    e.Handled = true;
                }
                break;

            case Key.Enter:
                e.Handled = true;
                await CommitSelectedSnippetAsync();
                break;
        }
    }

    private async Task CommitSelectedSnippetAsync()
    {
        var idx = LstSnippets.SelectedIndex;
        if (idx < 0 || idx >= _filtered.Count)
        {
            return;
        }

        var item = _filtered[idx];
        string? clipboardText = null;
        if (item.Content.Contains("{clipboard}", StringComparison.OrdinalIgnoreCase))
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                try
                {
                    clipboardText = await clipboard.GetTextAsync();
                }
                catch
                {
                    clipboardText = null;
                }
            }
        }

        var expanded = SnippetExpander.Expand(
            item.Content,
            DateTimeOffset.Now,
            _settings.ScriptMode,
            _scriptConverter,
            () => clipboardText);

        _snippetStore.RecordUse(item.Id);

        if (_settings.EnableTypingStats)
        {
            var expandedLen = expanded.Text.Length;
            var triggerLen = item.Trigger.Length + 1;
            _ = Task.Run(() =>
            {
                try
                {
                    using var stats = new JsonTypingStatsStore(JsonTypingStatsStore.DefaultFilePath);
                    stats.RecordSnippetCommit(expandedLen, triggerLen);
                }
                catch
                {
                    // Best-effort analytics persistence.
                }
            });
        }

        var sent = await LinuxCommitBridge.TrySendCommitAsync(expanded.Text, expanded.CursorLeftSteps);
        if (sent)
        {
            Close();
            return;
        }

        var cb = TopLevel.GetTopLevel(this)?.Clipboard;
        if (cb is not null)
        {
            await cb.SetTextAsync(expanded.Text);
        }

        TxtStatus.Text = _settings.UiLanguage switch
        {
            UiLanguage.English => "IBus not active — copied expanded snippet to clipboard.",
            UiLanguage.Chinese => "IBus 未运行 — 已将展开内容复制到剪贴板。",
            _ => "IBus chưa chạy — đã sao chép nội dung vào khay nhớ tạm."
        };
    }

    private void ApplyLocalization(UiLanguage lang)
    {
        switch (lang)
        {
            case UiLanguage.English:
                Title = "Pinyin VG — Quick Snippet Palette";
                TxtSearch.Watermark = "Search /trigger, title, or content... (↑↓ select, Enter insert, Esc close)";
                LblPreview.Text = "Live preview (│ = cursor position):";
                BtnInsert.Content = "Insert (Enter)";
                break;

            case UiLanguage.Chinese:
                Title = "Pinyin VG — 快捷短语面板";
                TxtSearch.Watermark = "搜索 /trigger、标题或内容... (↑↓ 选择，Enter 插入，Esc 关闭)";
                LblPreview.Text = "实时预览（│ = 光标位置）：";
                BtnInsert.Content = "插入 (Enter)";
                break;

            default:
                Title = "Pinyin VG — Bảng Snippet Nhanh";
                TxtSearch.Watermark = "Tìm /trigger, tiêu đề hoặc nội dung... (↑↓ chọn, Enter chèn, Esc đóng)";
                LblPreview.Text = "Xem trước trực tiếp (│ = vị trí con trỏ):";
                BtnInsert.Content = "Chèn (Enter)";
                break;
        }
    }
}

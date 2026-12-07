using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using PinyinIme.Linux.Services;

namespace PinyinIme.Linux.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsStore _settingsStore;
    private readonly UserLexiconStore _userLexicon;
    private readonly JsonSnippetStore _snippetStore;
    private readonly ScriptConverter _scriptConverter = new();

    private UserSettings _settings;
    private IReadOnlyList<CustomWord> _customWords = Array.Empty<CustomWord>();
    private long? _editingCustomWordId;
    private IReadOnlyList<SnippetEntry> _snippets = Array.Empty<SnippetEntry>();
    private string? _editingSnippetId;
    private bool _isTriggerManuallyEdited;
    private bool _isAutoUpdatingTrigger;
    private int _statsChartDays = 7;
    private bool _isInitializing = true;

    public SettingsWindow()
    {
        InitializeComponent();

        var settingsPath = SettingsStore.DefaultFilePath;
        var dataDir = Path.GetDirectoryName(settingsPath)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PinyinIme");
        Directory.CreateDirectory(dataDir);

        _settingsStore = new SettingsStore(settingsPath);
        (_settings, _, _) = _settingsStore.Load();
        LinuxThemeManager.ApplySkin(_settings.SkinId);

        _userLexicon = new UserLexiconStore(Path.Combine(dataDir, "user_lexicon.db"));
        _snippetStore = new JsonSnippetStore(JsonSnippetStore.DefaultFilePath);

        BindSettingsToControls();
        BuildSkinGallery();
        ApplyLocalization(_settings.UiLanguage);
        RefreshCustomWords();
        RefreshCategoriesAndSnippets();
        UpdateSnippetPreview();
        RefreshTypingStats();

        _isInitializing = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        _userLexicon.Dispose();
        base.OnClosed(e);
    }

    private void OnNavSelectionChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.IsChecked != true)
        {
            return;
        }

        if (PanelGeneral is null || PanelAppearance is null || PanelCustomDict is null ||
            PanelSnippets is null || PanelStats is null || PanelSandbox is null)
        {
            return;
        }

        var index = rb.Tag?.ToString();
        PanelGeneral.IsVisible = index == "0";
        PanelAppearance.IsVisible = index == "1";
        PanelCustomDict.IsVisible = index == "2";
        PanelSnippets.IsVisible = index == "3";
        PanelStats.IsVisible = index == "4";
        PanelSandbox.IsVisible = index == "5";
    }

    private void BindSettingsToControls()
    {
        CmbUiLanguage.SelectedIndex = _settings.UiLanguage switch
        {
            UiLanguage.English => 1,
            UiLanguage.Chinese => 2,
            _ => 0
        };

        CmbScriptMode.SelectedIndex = _settings.ScriptMode == ChineseScriptMode.Traditional ? 1 : 0;
        CmbPinyinScheme.SelectedIndex = _settings.Scheme switch
        {
            PinyinScheme.Xiaohe => 1,
            PinyinScheme.Microsoft => 2,
            PinyinScheme.Ziranma => 3,
            _ => 0
        };

        ChkChinesePunctuation.IsChecked = _settings.ChinesePunctuation;
        ChkAutoPairPunctuation.IsChecked = _settings.AutoPairPunctuation;
        ChkEnableLearning.IsChecked = _settings.EnableLearning;
        ChkShiftToggle.IsChecked = _settings.ShiftToggleEnabled;
        ChkSnippetsInEnglish.IsChecked = _settings.SnippetsInEnglishMode;

        var fuzzy = _settings.Fuzzy ?? new FuzzyPinyinSettings();
        ChkFuzzyEnabled.IsChecked = fuzzy.Enabled;
        ChkFuzzyZhZ.IsChecked = fuzzy.ZhZ;
        ChkFuzzyChC.IsChecked = fuzzy.ChC;
        ChkFuzzyShS.IsChecked = fuzzy.ShS;
        ChkFuzzyNL.IsChecked = fuzzy.NL;
        ChkFuzzyFH.IsChecked = fuzzy.FH;
        ChkFuzzyRL.IsChecked = fuzzy.RL;
        ChkFuzzyAnAng.IsChecked = fuzzy.AnAng;
        ChkFuzzyEnEng.IsChecked = fuzzy.EnEng;
        ChkFuzzyInIng.IsChecked = fuzzy.InIng;
        ChkFuzzyIanIang.IsChecked = fuzzy.IanIang;
        ChkFuzzyUanUang.IsChecked = fuzzy.UanUang;
        FuzzyPairsPanel.IsEnabled = fuzzy.Enabled;

        SldPopupOpacity.Value = Math.Round(_settings.PopupOpacity * 100.0);
        SldCornerRadius.Value = _settings.PopupCornerRadius;
        UpdateAppearanceSliderLabels();

        CmbDisplayMode.SelectedIndex = _settings.DisplayMode == CandidateDisplayMode.Compact ? 1 : 0;
        NumFontSize.Value = _settings.FontSize;
        NumPageSize.Value = _settings.PageSize;
        ChkShowPinyinTone.IsChecked = _settings.ShowPinyinTone;
        ChkShowHanViet.IsChecked = _settings.ShowHanViet;
        ChkShowMeaningVi.IsChecked = _settings.ShowVietnameseMeaning;
        ChkEnableTypingStats.IsChecked = _settings.EnableTypingStats;
    }

    private void ReadControlsToSettings()
    {
        _settings.UiLanguage = CmbUiLanguage.SelectedIndex switch
        {
            1 => UiLanguage.English,
            2 => UiLanguage.Chinese,
            _ => UiLanguage.Vietnamese
        };

        _settings.ScriptMode = CmbScriptMode.SelectedIndex == 1
            ? ChineseScriptMode.Traditional
            : ChineseScriptMode.Simplified;

        _settings.Scheme = CmbPinyinScheme.SelectedIndex switch
        {
            1 => PinyinScheme.Xiaohe,
            2 => PinyinScheme.Microsoft,
            3 => PinyinScheme.Ziranma,
            _ => PinyinScheme.Quanpin
        };

        _settings.ChinesePunctuation = ChkChinesePunctuation.IsChecked == true;
        _settings.AutoPairPunctuation = ChkAutoPairPunctuation.IsChecked == true;
        _settings.EnableLearning = ChkEnableLearning.IsChecked == true;
        _settings.ShiftToggleEnabled = ChkShiftToggle.IsChecked == true;
        _settings.SnippetsInEnglishMode = ChkSnippetsInEnglish.IsChecked == true;

        _settings.Fuzzy = new FuzzyPinyinSettings
        {
            Enabled = ChkFuzzyEnabled.IsChecked == true,
            ZhZ = ChkFuzzyZhZ.IsChecked == true,
            ChC = ChkFuzzyChC.IsChecked == true,
            ShS = ChkFuzzyShS.IsChecked == true,
            NL = ChkFuzzyNL.IsChecked == true,
            FH = ChkFuzzyFH.IsChecked == true,
            RL = ChkFuzzyRL.IsChecked == true,
            AnAng = ChkFuzzyAnAng.IsChecked == true,
            EnEng = ChkFuzzyEnEng.IsChecked == true,
            InIng = ChkFuzzyInIng.IsChecked == true,
            IanIang = ChkFuzzyIanIang.IsChecked == true,
            UanUang = ChkFuzzyUanUang.IsChecked == true
        };

        _settings.PopupOpacity = SldPopupOpacity.Value / 100.0;
        _settings.PopupCornerRadius = (int)Math.Round(SldCornerRadius.Value);
        _settings.DisplayMode = CmbDisplayMode.SelectedIndex == 1
            ? CandidateDisplayMode.Compact
            : CandidateDisplayMode.Learning;
        _settings.FontSize = (int)(NumFontSize.Value ?? 16);
        _settings.PageSize = (int)(NumPageSize.Value ?? 5);
        _settings.ShowPinyinTone = ChkShowPinyinTone.IsChecked == true;
        _settings.ShowHanViet = ChkShowHanViet.IsChecked == true;
        _settings.ShowVietnameseMeaning = ChkShowMeaningVi.IsChecked == true;
        _settings.EnableTypingStats = ChkEnableTypingStats.IsChecked == true;
        _settings.Clamp();
    }

    // --- Tab 1: Quick Launch Tools ---

    private void OnLaunchHandwritingClick(object? sender, RoutedEventArgs e)
    {
        var win = new HandwritingWindow();
        win.Show();
    }

    private void OnLaunchVoiceClick(object? sender, RoutedEventArgs e)
    {
        var win = new VoiceWindow();
        win.Show();
    }

    private void OnLaunchPaletteClick(object? sender, RoutedEventArgs e)
    {
        var win = new SnippetPaletteWindow();
        win.Show();
    }

    private void OnLaunchTranslateClick(object? sender, RoutedEventArgs e)
    {
        var win = new TranslatePopupWindow();
        win.Show();
    }

    private void OnUiLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        _settings.UiLanguage = CmbUiLanguage.SelectedIndex switch
        {
            1 => UiLanguage.English,
            2 => UiLanguage.Chinese,
            _ => UiLanguage.Vietnamese
        };
        ApplyLocalization(_settings.UiLanguage);
        RefreshCategoriesAndSnippets();
        RefreshTypingStats();
    }

    private void OnFuzzyEnabledChanged(object? sender, RoutedEventArgs e)
    {
        if (FuzzyPairsPanel is not null)
        {
            FuzzyPairsPanel.IsEnabled = ChkFuzzyEnabled.IsChecked == true;
        }
    }

    // --- Tab 2: 10-Skin Gallery & Appearance ---

    private void BuildSkinGallery()
    {
        SkinGalleryPanel.Children.Clear();

        foreach (var choice in SkinCatalog.AllChoices)
        {
            var isSelected = string.Equals(_settings.SkinId, choice.Id, StringComparison.OrdinalIgnoreCase);

            var swatchRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };

            swatchRow.Children.Add(new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = LinuxThemeManager.CreateBrush(choice.PreviewBg),
                BorderBrush = LinuxThemeManager.CreateBrush(choice.PreviewBorder),
                BorderThickness = new Thickness(1.5)
            });

            swatchRow.Children.Add(new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = LinuxThemeManager.CreateBrush(choice.PreviewAccent)
            });

            var content = new StackPanel { Spacing = 4 };
            content.Children.Add(swatchRow);
            content.Children.Add(new TextBlock
            {
                Text = choice.DisplayName,
                FontSize = 12,
                FontWeight = isSelected ? FontWeight.Bold : FontWeight.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            content.Children.Add(new TextBlock
            {
                Text = choice.Category,
                FontSize = 10,
                Foreground = this.FindResource("ImeMutedBrush") as IBrush ?? Brushes.Gray
            });

            var card = new Button
            {
                Content = content,
                Width = 148,
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(10, 8),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                BorderBrush = isSelected
                    ? LinuxThemeManager.CreateBrush(choice.PreviewAccent)
                    : (this.FindResource("ImeBorderBrush") as IBrush ?? Brushes.Gray),
                Background = this.FindResource("ImeSurfaceBrush") as IBrush ?? Brushes.Transparent
            };

            var skinId = choice.Id;
            card.Click += (_, _) =>
            {
                _settings.SkinId = skinId;
                LinuxThemeManager.ApplySkin(skinId);
                BuildSkinGallery();
            };

            SkinGalleryPanel.Children.Add(card);
        }
    }

    private void OnAppearanceSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateAppearanceSliderLabels();
    }

    private void UpdateAppearanceSliderLabels()
    {
        if (TxtOpacityValue is not null)
        {
            TxtOpacityValue.Text = $"{(int)Math.Round(SldPopupOpacity.Value)}%";
        }

        if (TxtCornerRadiusValue is not null)
        {
            TxtCornerRadiusValue.Text = $"{(int)Math.Round(SldCornerRadius.Value)} px";
        }
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        ReadControlsToSettings();
        _settingsStore.Save(_settings);
        StatusText.Text = _settings.UiLanguage switch
        {
            UiLanguage.English => "Settings saved.",
            UiLanguage.Chinese => "设置已保存。",
            _ => "Đã lưu cài đặt."
        };
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    // --- Tab 3: Custom Dictionary ---

    private void RefreshCustomWords()
    {
        var search = TxtDictSearch.Text?.Trim();
        _customWords = _userLexicon.GetAllCustomWords(string.IsNullOrEmpty(search) ? null : search);
        LstCustomWords.ItemsSource = _customWords
            .Select(w => $"{w.PinyinPlain}  →  {w.Phrase}  [{w.HanViet}]  {w.MeaningVi}")
            .ToList();
    }

    private void OnDictSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            RefreshCustomWords();
        }
    }

    private void OnDictSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var idx = LstCustomWords.SelectedIndex;
        if (idx < 0 || idx >= _customWords.Count)
        {
            return;
        }

        var w = _customWords[idx];
        _editingCustomWordId = w.Id;
        TxtNewPinyin.Text = w.PinyinPlain;
        TxtNewPhrase.Text = w.Phrase;
        TxtNewHanViet.Text = w.HanViet;
        TxtNewMeaning.Text = w.MeaningVi;
    }

    private void OnDictNewClick(object? sender, RoutedEventArgs e)
    {
        _editingCustomWordId = null;
        LstCustomWords.SelectedIndex = -1;
        TxtNewPinyin.Text = string.Empty;
        TxtNewPhrase.Text = string.Empty;
        TxtNewHanViet.Text = string.Empty;
        TxtNewMeaning.Text = string.Empty;
    }

    private void OnDictAddOrUpdateClick(object? sender, RoutedEventArgs e)
    {
        var pinyin = TxtNewPinyin.Text?.Trim() ?? string.Empty;
        var phrase = TxtNewPhrase.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(pinyin) || string.IsNullOrWhiteSpace(phrase))
        {
            return;
        }

        var word = new CustomWord(
            Id: _editingCustomWordId ?? 0,
            PinyinPlain: pinyin,
            Phrase: phrase,
            HanViet: TxtNewHanViet.Text?.Trim() ?? string.Empty,
            MeaningVi: TxtNewMeaning.Text?.Trim() ?? string.Empty);

        if (_editingCustomWordId is > 0)
        {
            _userLexicon.UpdateCustomWord(word);
        }
        else
        {
            _userLexicon.AddCustomWord(word);
        }

        OnDictNewClick(sender, e);
        RefreshCustomWords();
    }

    private void OnDictDeleteClick(object? sender, RoutedEventArgs e)
    {
        var idx = LstCustomWords.SelectedIndex;
        if (idx < 0 || idx >= _customWords.Count)
        {
            return;
        }

        _userLexicon.DeleteCustomWord(_customWords[idx].Id);
        OnDictNewClick(sender, e);
        RefreshCustomWords();
    }

    private async void OnDictImportCsvClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
        });

        if (files.Count == 0)
        {
            return;
        }

        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        var count = _userLexicon.ImportCustomWordsCsv(content);
        RefreshCustomWords();
        StatusText.Text = $"Imported {count} custom word(s).";
    }

    private async void OnDictExportCsvClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "custom_words.csv",
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
        });

        if (file is null)
        {
            return;
        }

        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(_userLexicon.ExportCustomWordsCsv());
        StatusText.Text = "Exported custom dictionary CSV.";
    }

    private void OnClearHistoryClick(object? sender, RoutedEventArgs e)
    {
        _userLexicon.ClearHistory();
        StatusText.Text = _settings.UiLanguage switch
        {
            UiLanguage.English => "Cleared user learning history.",
            UiLanguage.Chinese => "已清空用户词频学习记录。",
            _ => "Đã xóa lịch sử học tần suất từ."
        };
    }

    // --- Tab 4: Snippets & Category Manager ---

    private void RefreshCategoriesAndSnippets()
    {
        var categories = _snippetStore.GetCategories();
        var allLabel = GetAllCategoryLabel(_settings.UiLanguage);

        var filterItems = new List<string>(categories.Count + 1) { allLabel };
        filterItems.AddRange(categories);

        var prevFilter = CmbCategoryFilter.SelectedItem as string;
        CmbCategoryFilter.ItemsSource = filterItems;
        CmbCategoryFilter.SelectedIndex = prevFilter is not null && filterItems.Contains(prevFilter)
            ? filterItems.IndexOf(prevFilter)
            : 0;

        CmbSnippetCategory.ItemsSource = categories;
        if (CmbSnippetCategory.SelectedIndex < 0 && categories.Count > 0)
        {
            CmbSnippetCategory.SelectedIndex = 0;
        }

        RefreshSnippetsList();
    }

    private void RefreshSnippetsList()
    {
        var search = TxtSnippetSearch.Text?.Trim();
        var selectedFilter = CmbCategoryFilter.SelectedIndex > 0
            ? CmbCategoryFilter.SelectedItem as string
            : null;

        _snippets = _snippetStore.GetAll(selectedFilter, string.IsNullOrEmpty(search) ? null : search);
        LstSnippets.ItemsSource = _snippets
            .Select(s => $"/{s.Trigger}  —  {s.Title}  [{s.Category}]")
            .ToList();
    }

    private void OnSnippetFilterChanged(object? sender, RoutedEventArgs e)
    {
        if (!_isInitializing)
        {
            RefreshSnippetsList();
        }
    }

    private void OnSnippetSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var idx = LstSnippets.SelectedIndex;
        if (idx < 0 || idx >= _snippets.Count)
        {
            return;
        }

        var item = _snippets[idx];
        _editingSnippetId = item.Id;
        _isTriggerManuallyEdited = true;
        _isAutoUpdatingTrigger = true;
        try
        {
            TxtSnippetTrigger.Text = item.Trigger;
        }
        finally
        {
            _isAutoUpdatingTrigger = false;
        }

        TxtSnippetTitle.Text = item.Title;
        TxtSnippetContent.Text = item.Content;
        CmbSnippetCategory.SelectedItem = item.Category;
        UpdateSnippetPreview();
    }

    private void OnSnippetTriggerChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_isAutoUpdatingTrigger)
        {
            _isTriggerManuallyEdited = !string.IsNullOrWhiteSpace(TxtSnippetTrigger.Text);
        }
    }

    private void OnSnippetTitleChanged(object? sender, TextChangedEventArgs e)
    {
        TryAutoSuggestSnippetTrigger();
    }

    private void OnSnippetContentChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateSnippetPreview();
        TryAutoSuggestSnippetTrigger();
    }

    private void TryAutoSuggestSnippetTrigger()
    {
        if (!string.IsNullOrEmpty(_editingSnippetId) || _isTriggerManuallyEdited || _isInitializing)
        {
            return;
        }

        var title = TxtSnippetTitle.Text ?? string.Empty;
        var content = TxtSnippetContent.Text ?? string.Empty;
        var suggested = string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(content)
            ? string.Empty
            : SnippetTriggerGenerator.Suggest(
                title,
                content,
                candidate => _snippetStore.GetByTrigger(candidate) is not null);

        _isAutoUpdatingTrigger = true;
        try
        {
            TxtSnippetTrigger.Text = suggested;
        }
        finally
        {
            _isAutoUpdatingTrigger = false;
        }
    }

    private void UpdateSnippetPreview()
    {
        if (TxtSnippetPreview is null)
        {
            return;
        }

        var template = TxtSnippetContent.Text ?? string.Empty;
        TxtSnippetPreview.Text = string.IsNullOrEmpty(template)
            ? string.Empty
            : SnippetExpander.FormatPreview(
                template,
                DateTimeOffset.Now,
                _settings.ScriptMode,
                _scriptConverter,
                clipboardProvider: () => "<clipboard>",
                cursorMarker: "│");
    }

    private void OnInsertVarChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string token })
        {
            return;
        }

        var text = TxtSnippetContent.Text ?? string.Empty;
        var caret = Math.Clamp(TxtSnippetContent.CaretIndex, 0, text.Length);
        TxtSnippetContent.Text = text.Insert(caret, token);
        TxtSnippetContent.CaretIndex = caret + token.Length;
        TxtSnippetContent.Focus();
    }

    private void OnSnippetNewClick(object? sender, RoutedEventArgs e)
    {
        _editingSnippetId = null;
        _isTriggerManuallyEdited = false;
        LstSnippets.SelectedIndex = -1;
        _isAutoUpdatingTrigger = true;
        try
        {
            TxtSnippetTrigger.Text = string.Empty;
        }
        finally
        {
            _isAutoUpdatingTrigger = false;
        }

        TxtSnippetTitle.Text = string.Empty;
        TxtSnippetContent.Text = string.Empty;
        UpdateSnippetPreview();
    }

    private void OnSnippetSaveClick(object? sender, RoutedEventArgs e)
    {
        var trigger = TxtSnippetTrigger.Text?.Trim() ?? string.Empty;
        var content = TxtSnippetContent.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trigger) || string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        var title = string.IsNullOrWhiteSpace(TxtSnippetTitle.Text) ? trigger : TxtSnippetTitle.Text.Trim();
        var category = CmbSnippetCategory.SelectedItem as string ?? SnippetEntry.DefaultCategory;

        var saved = _snippetStore.Upsert(new SnippetEntry(
            Id: _editingSnippetId ?? string.Empty,
            Trigger: trigger,
            Title: title,
            Content: content,
            Category: category));

        _editingSnippetId = saved.Id;
        RefreshCategoriesAndSnippets();
    }

    private void OnSnippetDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_editingSnippetId))
        {
            return;
        }

        _snippetStore.Delete(_editingSnippetId);
        OnSnippetNewClick(sender, e);
        RefreshSnippetsList();
    }

    private void OnAddCategoryClick(object? sender, RoutedEventArgs e)
    {
        var name = TxtCategoryName.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            _snippetStore.AddCategory(name);
            TxtCategoryName.Text = string.Empty;
            RefreshCategoriesAndSnippets();
        }
        catch (ArgumentException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void OnRenameCategoryClick(object? sender, RoutedEventArgs e)
    {
        if (CmbCategoryFilter.SelectedIndex <= 0)
        {
            return;
        }

        var oldName = CmbCategoryFilter.SelectedItem as string;
        var newName = TxtCategoryName.Text?.Trim();
        if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName))
        {
            return;
        }

        if (string.Equals(oldName, SnippetEntry.DefaultCategory, StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = $"Cannot rename default category '{SnippetEntry.DefaultCategory}'.";
            return;
        }

        try
        {
            _snippetStore.RenameCategory(oldName, newName);
            TxtCategoryName.Text = string.Empty;
            RefreshCategoriesAndSnippets();
        }
        catch (ArgumentException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void OnDeleteCategoryClick(object? sender, RoutedEventArgs e)
    {
        if (CmbCategoryFilter.SelectedIndex <= 0)
        {
            return;
        }

        var name = CmbCategoryFilter.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (string.Equals(name, SnippetEntry.DefaultCategory, StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = $"Cannot delete default category '{SnippetEntry.DefaultCategory}'.";
            return;
        }

        _snippetStore.DeleteCategory(name);
        RefreshCategoriesAndSnippets();
    }

    private async void OnSnippetImportJsonClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
        });

        if (files.Count == 0)
        {
            return;
        }

        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        var count = _snippetStore.ImportJson(await reader.ReadToEndAsync());
        RefreshCategoriesAndSnippets();
        StatusText.Text = $"Imported {count} snippet(s) from JSON.";
    }

    private async void OnSnippetExportJsonClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "snippets.json",
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
        });

        if (file is null)
        {
            return;
        }

        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(_snippetStore.ExportJson());
        StatusText.Text = "Exported snippets JSON.";
    }

    private async void OnSnippetImportCsvClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
        });

        if (files.Count == 0)
        {
            return;
        }

        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        var count = _snippetStore.ImportCsv(await reader.ReadToEndAsync());
        RefreshCategoriesAndSnippets();
        StatusText.Text = $"Imported {count} snippet(s) from CSV.";
    }

    private async void OnSnippetExportCsvClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "snippets.csv",
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
        });

        if (file is null)
        {
            return;
        }

        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(_snippetStore.ExportCsv());
        StatusText.Text = "Exported snippets CSV.";
    }

    // --- Tab 5: Typing Analytics ---

    private void OnStatsRefreshClick(object? sender, RoutedEventArgs e)
    {
        RefreshTypingStats();
        StatusText.Text = _settings.UiLanguage switch
        {
            UiLanguage.English => "Typing statistics refreshed.",
            UiLanguage.Chinese => "输入统计已刷新。",
            _ => "Đã làm mới thống kê gõ."
        };
    }

    private void OnStatsResetClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            using var statsStore = new JsonTypingStatsStore(JsonTypingStatsStore.DefaultFilePath);
            statsStore.ResetAll();
            RefreshTypingStats();
            StatusText.Text = _settings.UiLanguage switch
            {
                UiLanguage.English => "Typing statistics reset.",
                UiLanguage.Chinese => "输入统计已重置。",
                _ => "Đã đặt lại toàn bộ thống kê gõ."
            };
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void OnChartRange7DaysClick(object? sender, RoutedEventArgs e)
    {
        _statsChartDays = 7;
        RefreshTypingStats();
    }

    private void OnChartRange30DaysClick(object? sender, RoutedEventArgs e)
    {
        _statsChartDays = 30;
        RefreshTypingStats();
    }

    private void RefreshTypingStats()
    {
        TypingStatsSummary summary;
        try
        {
            using var statsStore = new JsonTypingStatsStore(JsonTypingStatsStore.DefaultFilePath);
            summary = statsStore.GetSummary(_statsChartDays);
        }
        catch
        {
            return;
        }

        var lang = _settings.UiLanguage;
        TxtKpiTodayHanzi.Text = summary.TodayHanzi.ToString("N0");
        TxtKpiTodaySub.Text = lang switch
        {
            UiLanguage.English => $"7d: {summary.Last7DaysHanzi:N0} · Total: {summary.TotalHanzi:N0}",
            UiLanguage.Chinese => $"7天：{summary.Last7DaysHanzi:N0} · 累计：{summary.TotalHanzi:N0}",
            _ => $"7 ngày: {summary.Last7DaysHanzi:N0} · Tổng: {summary.TotalHanzi:N0}"
        };

        TxtKpiAvgCpm.Text = $"{summary.AverageCpm} CPM";

        TxtKpiStreak.Text = lang switch
        {
            UiLanguage.English => $"{summary.CurrentStreakDays} d",
            UiLanguage.Chinese => $"{summary.CurrentStreakDays} 天",
            _ => $"{summary.CurrentStreakDays} ngày"
        };
        TxtKpiBestStreak.Text = lang switch
        {
            UiLanguage.English => $"Best: {summary.BestStreakDays} d",
            UiLanguage.Chinese => $"最高：{summary.BestStreakDays} 天",
            _ => $"Kỷ lục: {summary.BestStreakDays} ngày"
        };

        TxtKpiFirstHit.Text = $"{summary.FirstCandidateRatePercent:0.0}%";
        TxtKpiCommitsSub.Text = lang switch
        {
            UiLanguage.English => $"{summary.TotalCommits:N0} commits",
            UiLanguage.Chinese => $"共 {summary.TotalCommits:N0} 次上屏",
            _ => $"{summary.TotalCommits:N0} lần chọn"
        };

        TxtProdSnippets.Text = lang switch
        {
            UiLanguage.English => $"{summary.TotalSnippets:N0} ({summary.TotalSnippetCharsSaved:N0} chars saved)",
            UiLanguage.Chinese => $"{summary.TotalSnippets:N0} 次（节省 {summary.TotalSnippetCharsSaved:N0} 字符）",
            _ => $"{summary.TotalSnippets:N0} (tiết kiệm {summary.TotalSnippetCharsSaved:N0} ký tự)"
        };
        TxtProdHandwriting.Text = lang switch
        {
            UiLanguage.English => $"{summary.TotalHandwriting:N0} chars",
            UiLanguage.Chinese => $"{summary.TotalHandwriting:N0} 字",
            _ => $"{summary.TotalHandwriting:N0} chữ"
        };
        TxtProdVoice.Text = lang switch
        {
            UiLanguage.English => $"{summary.TotalVoice:N0} chars",
            UiLanguage.Chinese => $"{summary.TotalVoice:N0} 字",
            _ => $"{summary.TotalVoice:N0} chữ"
        };

        RenderStatsChart(summary.DailySeries);

        var topPhrases = _userLexicon.GetTopLearnedPhrases(10);
        if (topPhrases.Count == 0)
        {
            LstTopPhrases.ItemsSource = new[]
            {
                lang switch
                {
                    UiLanguage.English => "(No learned phrases yet)",
                    UiLanguage.Chinese => "（暂无高频词记录）",
                    _ => "(Chưa có dữ liệu từ hay dùng)"
                }
            };
        }
        else
        {
            LstTopPhrases.ItemsSource = topPhrases
                .Select((item, idx) => $"{idx + 1}. {item.Phrase}  ({item.PinyinPlain})  ·  ×{item.UseCount}")
                .ToList();
        }
    }

    private void RenderStatsChart(IReadOnlyList<DailyTypingStat> series)
    {
        StatsChartGrid.Children.Clear();
        StatsChartGrid.ColumnDefinitions.Clear();

        if (series.Count == 0)
        {
            return;
        }

        var maxCount = Math.Max(1, series.Max(static d => d.HanziCount));
        var accentBrush = this.FindResource("ImeAccentBrush") as IBrush ?? Brushes.DodgerBlue;
        var mutedBrush = this.FindResource("ImeMutedBrush") as IBrush ?? Brushes.Gray;
        var showAllLabels = series.Count <= 10;

        for (var i = 0; i < series.Count; i++)
        {
            StatsChartGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var day = series[i];
            var barHeight = day.HanziCount <= 0
                ? 4.0
                : Math.Max(8.0, (day.HanziCount / (double)maxCount) * 116.0);

            var colStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(series.Count > 14 ? 1 : 4, 0)
            };

            var bar = new Border
            {
                Height = barHeight,
                CornerRadius = new CornerRadius(4, 4, 0, 0),
                Background = day.HanziCount > 0 ? accentBrush : mutedBrush,
                Opacity = day.HanziCount > 0 ? 0.9 : 0.25,
                VerticalAlignment = VerticalAlignment.Bottom
            };

            ToolTip.SetTip(bar, $"{day.Date}: {day.HanziCount:N0} Hanzi · {day.CommitCount:N0} commits");
            colStack.Children.Add(bar);

            var shortDate = day.Date.Length >= 10 ? day.Date[5..] : day.Date;
            var labelText = showAllLabels || i == 0 || i == series.Count - 1 || i % 5 == 0
                ? shortDate
                : string.Empty;

            colStack.Children.Add(new TextBlock
            {
                Text = labelText,
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = mutedBrush,
                Margin = new Thickness(0, 4, 0, 0)
            });

            Grid.SetColumn(colStack, i);
            StatsChartGrid.Children.Add(colStack);
        }
    }

    private static string GetAllCategoryLabel(UiLanguage lang) => lang switch
    {
        UiLanguage.English => "All",
        UiLanguage.Chinese => "全部",
        _ => "Tất cả"
    };

    private void ApplyLocalization(UiLanguage lang)
    {
        switch (lang)
        {
            case UiLanguage.English:
                Title = "Pinyin VG — Settings";
                LblAppSubtitle.Text = "Offline IME for Vietnamese users";
                NavGeneral.Content = "General & Shortcuts";
                NavAppearance.Content = "Appearance";
                NavCustomDict.Content = "Custom Dictionary";
                NavSnippets.Content = "Snippets";
                NavStats.Content = "Statistics";
                NavSandbox.Content = "Sandbox & Help";
                LblGeneralHeading.Text = "General & Shortcuts";
                LblAppearanceHeading.Text = "Appearance";
                LblCustomDictHeading.Text = "Custom Dictionary";
                LblSnippetsHeading.Text = "Snippets";
                LblStatsHeading.Text = "Statistics";
                LblSandboxHeading.Text = "Sandbox & Help";
                LblQuickTools.Text = "Quick Tools (also available via IBus hotkeys)";
                BtnLaunchHandwriting.Content = "Handwriting (Ctrl+Shift+H)";
                BtnLaunchVoice.Content = "Voice-to-Text (Ctrl+Shift+V)";
                BtnLaunchPalette.Content = "Snippet Palette (Ctrl+Shift+P)";
                BtnLaunchTranslate.Content = "Quick Translate (Ctrl+Shift+T)";
                LblUiLanguage.Text = "UI Language";
                LblScriptMode.Text = "Chinese Script";
                OptSimplified.Content = "Simplified (简体)";
                OptTraditional.Content = "Traditional (繁體)";
                LblPinyinScheme.Text = "Pinyin Scheme";
                ChkChinesePunctuation.Content = "Use Chinese punctuation (，。！？)";
                ChkAutoPairPunctuation.Content = "Auto-pair Chinese punctuation (“ ” （ ） 《 》)";
                ChkEnableLearning.Content = "Enable user frequency learning";
                ChkShiftToggle.Content = "Shift-tap to toggle CN / EN";
                ChkSnippetsInEnglish.Content = "Allow /snippet expansion in English mode";
                ChkFuzzyEnabled.Content = "Enable Fuzzy Pinyin";
                LblSkinGallery.Text = "Skin Gallery (10 Skins + System — click to apply live)";
                LblOpacity.Text = "Popup Opacity (70%–100%)";
                LblCornerRadius.Text = "Popup Corner Radius (0–24 px)";
                LblDisplayMode.Text = "Candidate Display Mode";
                OptLearning.Content = "Learning (with gloss)";
                OptCompact.Content = "Compact (Hanzi only)";
                LblFontSize.Text = "Font Size (12–24)";
                LblPageSize.Text = "Candidates per page (5–9)";
                ChkShowPinyinTone.Content = "Show Pinyin with tone marks";
                ChkShowHanViet.Content = "Show Hán-Việt reading";
                ChkShowMeaningVi.Content = "Show Vietnamese meaning";
                BtnDictImportCsv.Content = "Import CSV";
                BtnDictExportCsv.Content = "Export CSV";
                BtnClearHistory.Content = "Clear History";
                BtnDictAdd.Content = "Add / Update";
                BtnDictNew.Content = "New";
                BtnDictDelete.Content = "Delete Selected";
                BtnAddCategory.Content = "+ Category";
                BtnRenameCategory.Content = "Rename";
                BtnDeleteCategory.Content = "- Category";
                BtnSnippetImportJson.Content = "Import JSON";
                BtnSnippetExportJson.Content = "Export JSON";
                BtnSnippetImportCsv.Content = "Import CSV";
                BtnSnippetExportCsv.Content = "Export CSV";
                LblSnippetPreview.Text = "Live Preview (│ = cursor):";
                BtnSnippetSave.Content = "Save / Update";
                BtnSnippetNew.Content = "New";
                BtnSnippetDelete.Content = "Delete";
                LblSandboxIntro.Text = "Typing Sandbox (switch IBus to Pinyin VG with Super+Space and type below):";
                LblShortcutsTitle.Text = "Keyboard Shortcuts";
                TxtShortcutIBus.Text = "Switch IBus input source to Pinyin VG";
                TxtShortcutShift.Text = "Quick-toggle Chinese / English mode";
                TxtShortcutHandwriting.Text = "Open Chinese Handwriting Pad";
                TxtShortcutVoice.Text = "Open Offline Whisper Voice-to-Text";
                TxtShortcutPalette.Text = "Open Quick Snippet Command Palette";
                TxtShortcutTranslate.Text = "Quick full-sentence translate (selection or input)";
                TxtShortcutTrigger.Text = "Expand snippet inline with /trigger + Space";
                ChkEnableTypingStats.Content = "Record local typing statistics (stored on device)";
                BtnStatsRefresh.Content = "Refresh";
                BtnStatsReset.Content = "Reset";
                LblKpiToday.Text = "Today's Hanzi";
                LblKpiCpm.Text = "Average Speed";
                TxtKpiCpmSub.Text = "Hanzi / minute";
                LblKpiStreak.Text = "Active Streak";
                LblKpiFirstHit.Text = "1st Candidate Hit";
                LblChartTitle.Text = "Daily Hanzi Chart";
                BtnRange7Days.Content = "7 Days";
                BtnRange30Days.Content = "30 Days";
                LblProductivityTitle.Text = "Productivity Tools";
                LblProdSnippets.Text = "Snippets Used";
                LblProdHandwriting.Text = "Handwriting Hanzi";
                LblProdVoice.Text = "Voice Input (Whisper)";
                LblTopPhrasesTitle.Text = "Top 10 Most Used Phrases";
                SaveButton.Content = "Save Settings";
                CloseButton.Content = "Close";
                break;

            case UiLanguage.Chinese:
                Title = "Pinyin VG — 设置";
                LblAppSubtitle.Text = "越南语用户离线拼音输入法";
                NavGeneral.Content = "常规与快捷键";
                NavAppearance.Content = "外观";
                NavCustomDict.Content = "自定义词库";
                NavSnippets.Content = "快捷短语";
                NavStats.Content = "输入统计";
                NavSandbox.Content = "打字测试与帮助";
                LblGeneralHeading.Text = "常规与快捷键";
                LblAppearanceHeading.Text = "外观";
                LblCustomDictHeading.Text = "自定义词库";
                LblSnippetsHeading.Text = "快捷短语";
                LblStatsHeading.Text = "输入统计";
                LblSandboxHeading.Text = "打字测试与帮助";
                LblQuickTools.Text = "快捷工具（也可在 IBus 中通过快捷键呼出）";
                BtnLaunchHandwriting.Content = "手写输入 (Ctrl+Shift+H)";
                BtnLaunchVoice.Content = "离线语音 (Ctrl+Shift+V)";
                BtnLaunchPalette.Content = "短语面板 (Ctrl+Shift+P)";
                BtnLaunchTranslate.Content = "快捷翻译 (Ctrl+Shift+T)";
                LblUiLanguage.Text = "界面语言";
                LblScriptMode.Text = "简繁模式";
                OptSimplified.Content = "简体中文 (简体)";
                OptTraditional.Content = "繁体中文 (繁體)";
                LblPinyinScheme.Text = "拼音方案";
                ChkChinesePunctuation.Content = "使用中文标点 (，。！？)";
                ChkAutoPairPunctuation.Content = "自动配对中文标点 (“ ” （ ） 《 》)";
                ChkEnableLearning.Content = "启用用户词频学习";
                ChkShiftToggle.Content = "轻按 Shift 切换中/英文";
                ChkSnippetsInEnglish.Content = "英文模式下允许 /snippet 展开";
                ChkFuzzyEnabled.Content = "启用模糊音 (Fuzzy Pinyin)";
                LblSkinGallery.Text = "主题皮肤库（10 套皮肤 + 跟随系统 — 点击即时生效）";
                LblOpacity.Text = "候选窗透明度 (70%–100%)";
                LblCornerRadius.Text = "候选窗圆角 (0–24 px)";
                LblDisplayMode.Text = "候选词显示模式";
                OptLearning.Content = "学习模式 (含注音/释义)";
                OptCompact.Content = "简洁模式 (仅汉字)";
                LblFontSize.Text = "字体大小 (12–24)";
                LblPageSize.Text = "每页候选数 (5–9)";
                ChkShowPinyinTone.Content = "显示带声调拼音";
                ChkShowHanViet.Content = "显示汉越音";
                ChkShowMeaningVi.Content = "显示越南语释义";
                BtnDictImportCsv.Content = "导入 CSV";
                BtnDictExportCsv.Content = "导出 CSV";
                BtnClearHistory.Content = "清空学习记录";
                BtnDictAdd.Content = "添加 / 更新";
                BtnDictNew.Content = "新建";
                BtnDictDelete.Content = "删除选中";
                BtnAddCategory.Content = "+ 分类";
                BtnRenameCategory.Content = "重命名";
                BtnDeleteCategory.Content = "- 分类";
                BtnSnippetImportJson.Content = "导入 JSON";
                BtnSnippetExportJson.Content = "导出 JSON";
                BtnSnippetImportCsv.Content = "导入 CSV";
                BtnSnippetExportCsv.Content = "导出 CSV";
                LblSnippetPreview.Text = "实时预览（│ = 光标位置）：";
                BtnSnippetSave.Content = "保存 / 更新";
                BtnSnippetNew.Content = "新建";
                BtnSnippetDelete.Content = "删除";
                LblSandboxIntro.Text = "打字测试区（按 Super+Space 切换 IBus 到 Pinyin VG 后在下方输入）：";
                LblShortcutsTitle.Text = "快捷键速查";
                TxtShortcutIBus.Text = "切换 IBus 输入法至 Pinyin VG";
                TxtShortcutShift.Text = "轻按 Shift 切换中/英文";
                TxtShortcutHandwriting.Text = "打开汉字手写板";
                TxtShortcutVoice.Text = "打开离线 Whisper 语音输入";
                TxtShortcutPalette.Text = "打开快捷短语搜索面板";
                TxtShortcutTranslate.Text = "快捷整句翻译（划词或手动输入）";
                TxtShortcutTrigger.Text = "输入 /trigger + 空格展开快捷短语";
                ChkEnableTypingStats.Content = "记录本地输入统计（仅保存在本机）";
                BtnStatsRefresh.Content = "刷新";
                BtnStatsReset.Content = "重置";
                LblKpiToday.Text = "今日汉字";
                LblKpiCpm.Text = "平均速度";
                TxtKpiCpmSub.Text = "汉字 / 分钟";
                LblKpiStreak.Text = "连续打卡";
                LblKpiFirstHit.Text = "首选命中率";
                LblChartTitle.Text = "每日汉字趋势";
                BtnRange7Days.Content = "7 天";
                BtnRange30Days.Content = "30 天";
                LblProductivityTitle.Text = "效率工具";
                LblProdSnippets.Text = "快捷短语";
                LblProdHandwriting.Text = "手写输入";
                LblProdVoice.Text = "语音输入 (Whisper)";
                LblTopPhrasesTitle.Text = "最常用词 Top 10";
                SaveButton.Content = "保存设置";
                CloseButton.Content = "关闭";
                break;

            default:
                Title = "Pinyin VG — Cài đặt bộ gõ";
                LblAppSubtitle.Text = "Bộ gõ offline cho người Việt";
                NavGeneral.Content = "Chung & Phím tắt";
                NavAppearance.Content = "Giao diện";
                NavCustomDict.Content = "Từ điển cá nhân";
                NavSnippets.Content = "Đoạn mẫu (Snippets)";
                NavStats.Content = "Thống kê";
                NavSandbox.Content = "Thử gõ & Trợ giúp";
                LblGeneralHeading.Text = "Chung & Phím tắt";
                LblAppearanceHeading.Text = "Giao diện";
                LblCustomDictHeading.Text = "Từ điển cá nhân";
                LblSnippetsHeading.Text = "Đoạn mẫu (Snippets)";
                LblStatsHeading.Text = "Thống kê";
                LblSandboxHeading.Text = "Thử gõ & Trợ giúp";
                LblQuickTools.Text = "Công cụ nhanh (cũng có thể gọi bằng phím tắt trong IBus)";
                BtnLaunchHandwriting.Content = "Viết tay (Ctrl+Shift+H)";
                BtnLaunchVoice.Content = "Giọng nói (Ctrl+Shift+V)";
                BtnLaunchPalette.Content = "Bảng Snippet (Ctrl+Shift+P)";
                BtnLaunchTranslate.Content = "Dịch nhanh (Ctrl+Shift+T)";
                LblUiLanguage.Text = "Ngôn ngữ giao diện";
                LblScriptMode.Text = "Kiểu chữ Hán";
                OptSimplified.Content = "Giản thể (简体)";
                OptTraditional.Content = "Phồn thể (繁體)";
                LblPinyinScheme.Text = "Kiểu gõ Pinyin";
                ChkChinesePunctuation.Content = "Dùng dấu câu tiếng Trung (，。！？)";
                ChkAutoPairPunctuation.Content = "Tự động đóng cặp dấu câu (“ ” （ ） 《 》)";
                ChkEnableLearning.Content = "Tự học tần suất từ người dùng";
                ChkShiftToggle.Content = "Nhấn nhanh Shift để chuyển Trung / Anh";
                ChkSnippetsInEnglish.Content = "Cho phép gõ /snippet khi đang ở chế độ Tiếng Anh";
                ChkFuzzyEnabled.Content = "Bật Pinyin mờ (Fuzzy Pinyin)";
                LblSkinGallery.Text = "Kho giao diện (10 Skin + Theo hệ thống — nhấn để áp dụng ngay)";
                LblOpacity.Text = "Độ mờ popup (70%–100%)";
                LblCornerRadius.Text = "Bo góc popup (0–24 px)";
                LblDisplayMode.Text = "Chế độ hiển thị ứng viên";
                OptLearning.Content = "Học tập (kèm chú giải)";
                OptCompact.Content = "Gọn nhẹ (chỉ chữ Hán)";
                LblFontSize.Text = "Cỡ chữ (12–24)";
                LblPageSize.Text = "Số ứng viên mỗi trang (5–9)";
                ChkShowPinyinTone.Content = "Hiển thị Pinyin có dấu thanh";
                ChkShowHanViet.Content = "Hiển thị âm Hán-Việt";
                ChkShowMeaningVi.Content = "Hiển thị nghĩa tiếng Việt";
                BtnDictImportCsv.Content = "Nhập CSV";
                BtnDictExportCsv.Content = "Xuất CSV";
                BtnClearHistory.Content = "Xóa lịch sử học";
                BtnDictAdd.Content = "Thêm / Cập nhật";
                BtnDictNew.Content = "Mới";
                BtnDictDelete.Content = "Xóa mục chọn";
                BtnAddCategory.Content = "+ Nhóm";
                BtnRenameCategory.Content = "Đổi tên";
                BtnDeleteCategory.Content = "- Nhóm";
                BtnSnippetImportJson.Content = "Nhập JSON";
                BtnSnippetExportJson.Content = "Xuất JSON";
                BtnSnippetImportCsv.Content = "Nhập CSV";
                BtnSnippetExportCsv.Content = "Xuất CSV";
                LblSnippetPreview.Text = "Xem trước (│ = con trỏ):";
                BtnSnippetSave.Content = "Lưu / Cập nhật";
                BtnSnippetNew.Content = "Mới";
                BtnSnippetDelete.Content = "Xóa";
                LblSandboxIntro.Text = "Khu vực gõ thử (chuyển bộ gõ IBus sang Pinyin VG bằng Super+Space rồi gõ vào ô dưới đây):";
                LblShortcutsTitle.Text = "Bảng phím tắt nhanh";
                TxtShortcutIBus.Text = "Chuyển đổi bộ gõ IBus sang Pinyin VG";
                TxtShortcutShift.Text = "Chuyển nhanh chế độ Trung / Anh";
                TxtShortcutHandwriting.Text = "Mở bảng viết tay chữ Hán";
                TxtShortcutVoice.Text = "Mở nhận dạng giọng nói Whisper Offline";
                TxtShortcutPalette.Text = "Mở bảng Snippet nhanh (Command Palette)";
                TxtShortcutTranslate.Text = "Dịch nhanh cả câu (bôi đen hoặc nhập)";
                TxtShortcutTrigger.Text = "Gõ trực tiếp /trigger + Space để mở rộng Snippet";
                ChkEnableTypingStats.Content = "Ghi nhận thống kê gõ (lưu cục bộ trên máy)";
                BtnStatsRefresh.Content = "Làm mới";
                BtnStatsReset.Content = "Đặt lại";
                LblKpiToday.Text = "Chữ Hán hôm nay";
                LblKpiCpm.Text = "Tốc độ trung bình";
                TxtKpiCpmSub.Text = "Chữ Hán / phút";
                LblKpiStreak.Text = "Chuỗi ngày gõ";
                LblKpiFirstHit.Text = "Tỷ lệ chọn ứng viên #1";
                LblChartTitle.Text = "Biểu đồ chữ Hán theo ngày";
                BtnRange7Days.Content = "7 ngày";
                BtnRange30Days.Content = "30 ngày";
                LblProductivityTitle.Text = "Công cụ năng suất";
                LblProdSnippets.Text = "Snippets đã dùng";
                LblProdHandwriting.Text = "Viết tay chữ Hán";
                LblProdVoice.Text = "Nhập giọng nói (Whisper)";
                LblTopPhrasesTitle.Text = "Top 10 cụm từ dùng nhiều nhất";
                SaveButton.Content = "Lưu cài đặt";
                CloseButton.Content = "Đóng";
                break;
        }
    }
}

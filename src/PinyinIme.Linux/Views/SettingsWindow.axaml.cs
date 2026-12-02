using Avalonia.Controls;
using Avalonia.Interactivity;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;

namespace PinyinIme.Linux.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsStore _settingsStore;
    private readonly UserLexiconStore _userLexicon;
    private readonly JsonSnippetStore _snippetStore;

    private UserSettings _settings;
    private IReadOnlyList<CustomWord> _customWords = Array.Empty<CustomWord>();
    private IReadOnlyList<SnippetEntry> _snippets = Array.Empty<SnippetEntry>();
    private string? _editingSnippetId;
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
        _userLexicon = new UserLexiconStore(Path.Combine(dataDir, "user_lexicon.db"));
        _snippetStore = new JsonSnippetStore(JsonSnippetStore.DefaultFilePath);

        BindSettingsToControls();
        ApplyLocalization(_settings.UiLanguage);
        RefreshCustomWords();
        RefreshCategoriesAndSnippets();

        _isInitializing = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        _userLexicon.Dispose();
        base.OnClosed(e);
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

        CmbDisplayMode.SelectedIndex = _settings.DisplayMode == CandidateDisplayMode.Compact ? 1 : 0;
        NumFontSize.Value = _settings.FontSize;
        NumPageSize.Value = _settings.PageSize;
        ChkShowPinyinTone.IsChecked = _settings.ShowPinyinTone;
        ChkShowHanViet.IsChecked = _settings.ShowHanViet;
        ChkShowMeaningVi.IsChecked = _settings.ShowVietnameseMeaning;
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

        _settings.DisplayMode = CmbDisplayMode.SelectedIndex == 1
            ? CandidateDisplayMode.Compact
            : CandidateDisplayMode.Learning;
        _settings.FontSize = (int)(NumFontSize.Value ?? 16);
        _settings.PageSize = (int)(NumPageSize.Value ?? 5);
        _settings.ShowPinyinTone = ChkShowPinyinTone.IsChecked == true;
        _settings.ShowHanViet = ChkShowHanViet.IsChecked == true;
        _settings.ShowVietnameseMeaning = ChkShowMeaningVi.IsChecked == true;
        _settings.Clamp();
    }

    private void OnUiLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        var lang = CmbUiLanguage.SelectedIndex switch
        {
            1 => UiLanguage.English,
            2 => UiLanguage.Chinese,
            _ => UiLanguage.Vietnamese
        };
        ApplyLocalization(lang);
    }

    private void OnFuzzyEnabledChanged(object? sender, RoutedEventArgs e)
    {
        if (FuzzyPairsPanel is not null)
        {
            FuzzyPairsPanel.IsEnabled = ChkFuzzyEnabled.IsChecked == true;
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

    private void OnDictAddClick(object? sender, RoutedEventArgs e)
    {
        var pinyin = TxtNewPinyin.Text?.Trim() ?? string.Empty;
        var phrase = TxtNewPhrase.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(pinyin) || string.IsNullOrWhiteSpace(phrase))
        {
            return;
        }

        _userLexicon.AddCustomWord(new CustomWord(
            Id: 0,
            PinyinPlain: pinyin,
            Phrase: phrase,
            HanViet: TxtNewHanViet.Text?.Trim() ?? string.Empty,
            MeaningVi: TxtNewMeaning.Text?.Trim() ?? string.Empty));

        TxtNewPinyin.Text = string.Empty;
        TxtNewPhrase.Text = string.Empty;
        TxtNewHanViet.Text = string.Empty;
        TxtNewMeaning.Text = string.Empty;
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
        RefreshCustomWords();
    }

    // --- Tab 4: Snippets & Categories ---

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
        TxtSnippetTrigger.Text = item.Trigger;
        TxtSnippetTitle.Text = item.Title;
        TxtSnippetContent.Text = item.Content;
        CmbSnippetCategory.SelectedItem = item.Category;
    }

    private void OnSnippetNewClick(object? sender, RoutedEventArgs e)
    {
        _editingSnippetId = null;
        LstSnippets.SelectedIndex = -1;
        TxtSnippetTrigger.Text = string.Empty;
        TxtSnippetTitle.Text = string.Empty;
        TxtSnippetContent.Text = string.Empty;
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
        var name = TxtNewCategoryName.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            _snippetStore.AddCategory(name);
            TxtNewCategoryName.Text = string.Empty;
            RefreshCategoriesAndSnippets();
        }
        catch (ArgumentException)
        {
            // Ignore reserved or invalid category names.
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

        _snippetStore.DeleteCategory(name);
        RefreshCategoriesAndSnippets();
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
                TabGeneral.Header = "General";
                TabAppearance.Header = "Appearance";
                TabCustomDict.Header = "Custom Dictionary";
                TabSnippets.Header = "Snippets";
                LblUiLanguage.Text = "UI Language";
                LblScriptMode.Text = "Chinese Script";
                OptSimplified.Content = "Simplified (简体)";
                OptTraditional.Content = "Traditional (繁體)";
                LblPinyinScheme.Text = "Pinyin Scheme";
                ChkChinesePunctuation.Content = "Use Chinese punctuation (，。！？)";
                ChkEnableLearning.Content = "Enable user frequency learning";
                ChkShiftToggle.Content = "Shift-tap to toggle CN / EN";
                ChkSnippetsInEnglish.Content = "Allow /snippet expansion in English mode";
                ChkFuzzyEnabled.Content = "Enable Fuzzy Pinyin";
                LblDisplayMode.Text = "Candidate Display Mode";
                OptLearning.Content = "Learning (with gloss)";
                OptCompact.Content = "Compact (Hanzi only)";
                LblFontSize.Text = "Font Size (12–24)";
                LblPageSize.Text = "Candidates per page (5–9)";
                ChkShowPinyinTone.Content = "Show Pinyin with tone marks";
                ChkShowHanViet.Content = "Show Hán-Việt reading";
                ChkShowMeaningVi.Content = "Show Vietnamese meaning";
                BtnDictAdd.Content = "Add Word";
                BtnDictDelete.Content = "Delete Selected";
                BtnAddCategory.Content = "+ Category";
                BtnDeleteCategory.Content = "- Category";
                BtnSnippetSave.Content = "Save / Update";
                BtnSnippetNew.Content = "New";
                BtnSnippetDelete.Content = "Delete";
                LblSnippetVarsHint.Text = "Vars: {date}, {date_cn}, {time}, {cursor}";
                SaveButton.Content = "Save Settings";
                CloseButton.Content = "Close";
                break;

            case UiLanguage.Chinese:
                Title = "Pinyin VG — 设置";
                TabGeneral.Header = "常规";
                TabAppearance.Header = "外观";
                TabCustomDict.Header = "自定义词库";
                TabSnippets.Header = "快捷短语";
                LblUiLanguage.Text = "界面语言";
                LblScriptMode.Text = "简繁模式";
                OptSimplified.Content = "简体中文 (简体)";
                OptTraditional.Content = "繁体中文 (繁體)";
                LblPinyinScheme.Text = "拼音方案";
                ChkChinesePunctuation.Content = "使用中文标点 (，。！？)";
                ChkEnableLearning.Content = "启用用户词频学习";
                ChkShiftToggle.Content = "轻按 Shift 切换中/英文";
                ChkSnippetsInEnglish.Content = "英文模式下允许 /snippet 展开";
                ChkFuzzyEnabled.Content = "启用模糊音 (Fuzzy Pinyin)";
                LblDisplayMode.Text = "候选词显示模式";
                OptLearning.Content = "学习模式 (含注音/释义)";
                OptCompact.Content = "简洁模式 (仅汉字)";
                LblFontSize.Text = "字体大小 (12–24)";
                LblPageSize.Text = "每页候选数 (5–9)";
                ChkShowPinyinTone.Content = "显示带声调拼音";
                ChkShowHanViet.Content = "显示汉越音";
                ChkShowMeaningVi.Content = "显示越南语释义";
                BtnDictAdd.Content = "添加词条";
                BtnDictDelete.Content = "删除选中";
                BtnAddCategory.Content = "+ 分类";
                BtnDeleteCategory.Content = "- 分类";
                BtnSnippetSave.Content = "保存 / 更新";
                BtnSnippetNew.Content = "新建";
                BtnSnippetDelete.Content = "删除";
                LblSnippetVarsHint.Text = "变量: {date}, {date_cn}, {time}, {cursor}";
                SaveButton.Content = "保存设置";
                CloseButton.Content = "关闭";
                break;

            default:
                Title = "Pinyin VG — Cài đặt";
                TabGeneral.Header = "Chung";
                TabAppearance.Header = "Giao diện";
                TabCustomDict.Header = "Từ điển cá nhân";
                TabSnippets.Header = "Snippets";
                LblUiLanguage.Text = "Ngôn ngữ giao diện";
                LblScriptMode.Text = "Kiểu chữ Hán";
                OptSimplified.Content = "Giản thể (简体)";
                OptTraditional.Content = "Phồn thể (繁體)";
                LblPinyinScheme.Text = "Kiểu gõ Pinyin";
                ChkChinesePunctuation.Content = "Dùng dấu câu tiếng Trung (，。！？)";
                ChkEnableLearning.Content = "Tự học tần suất từ người dùng";
                ChkShiftToggle.Content = "Nhấn nhanh Shift để chuyển Trung / Anh";
                ChkSnippetsInEnglish.Content = "Cho phép gõ /snippet khi đang ở chế độ Tiếng Anh";
                ChkFuzzyEnabled.Content = "Bật Pinyin mờ (Fuzzy Pinyin)";
                LblDisplayMode.Text = "Chế độ hiển thị ứng viên";
                OptLearning.Content = "Học tập (kèm chú giải)";
                OptCompact.Content = "Gọn nhẹ (chỉ chữ Hán)";
                LblFontSize.Text = "Cỡ chữ (12–24)";
                LblPageSize.Text = "Số ứng viên mỗi trang (5–9)";
                ChkShowPinyinTone.Content = "Hiển thị Pinyin có dấu thanh";
                ChkShowHanViet.Content = "Hiển thị âm Hán-Việt";
                ChkShowMeaningVi.Content = "Hiển thị nghĩa tiếng Việt";
                BtnDictAdd.Content = "Thêm từ";
                BtnDictDelete.Content = "Xóa mục chọn";
                BtnAddCategory.Content = "+ Nhóm";
                BtnDeleteCategory.Content = "- Nhóm";
                BtnSnippetSave.Content = "Lưu / Cập nhật";
                BtnSnippetNew.Content = "Mới";
                BtnSnippetDelete.Content = "Xóa";
                LblSnippetVarsHint.Text = "Biến: {date}, {date_cn}, {time}, {cursor}";
                SaveButton.Content = "Lưu cài đặt";
                CloseButton.Content = "Đóng";
                break;
        }
    }
}

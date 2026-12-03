using PinyinIme.App.Localization;
using PinyinIme.App.Services;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private UserSettings _settings;
    private InputLanguageMode _languageMode;
    private bool _isSyncing;

    private int _selectedTabIndex;
    private string _sandboxText = string.Empty;

    public SettingsViewModel(
        UserSettings initialSettings,
        InputLanguageMode initialLanguage,
        IUserLexiconStore userLexicon,
        ISnippetStore? snippetStore = null,
        IScriptConverter? scriptConverter = null,
        ITypingStatsStore? typingStatsStore = null)
    {
        ArgumentNullException.ThrowIfNull(initialSettings);
        ArgumentNullException.ThrowIfNull(userLexicon);

        _settings = initialSettings.Clone();
        _settings.Clamp();
        _languageMode = initialLanguage;

        CustomDict = new CustomDictViewModel(userLexicon);
        Snippets = snippetStore is not null
            ? new SnippetsViewModel(snippetStore, scriptConverter ?? new ScriptConverter(), () => _settings.ScriptMode)
            : null;
        TypingStats = typingStatsStore is not null
            ? new TypingStatsViewModel(typingStatsStore, userLexicon)
            : null;
        PreviewCandidate = new CandidateViewModel();
        PreviewCandidate.UpdateSamplePreview(_settings);

        IsRunningAsAdmin = AdminElevationHelper.IsRunningAsAdministrator();

        SelectTabCommand = new RelayCommand<object>(SelectTab);
        SelectSkinCommand = new RelayCommand<string>(SelectSkin);
        OpenHandwritingCommand = new RelayCommand(() => OpenHandwritingRequested?.Invoke());
        OpenVoiceCommand = new RelayCommand(() => OpenVoiceRequested?.Invoke());
        OpenSnippetPaletteCommand = new RelayCommand(() => OpenSnippetPaletteRequested?.Invoke());
        RestartAsAdminCommand = new RelayCommand(() => RestartAsAdminRequested?.Invoke(), () => !IsRunningAsAdmin);
        ResetAnchorCommand = new RelayCommand(() => ResetAnchorRequested?.Invoke());
        ToggleLanguageCommand = new RelayCommand(() => ToggleLanguageRequested?.Invoke());

        SkinCards = SkinCatalog.AllChoices
            .Select(c => new SkinCardViewModel(c, string.Equals(c.Id, _settings.SkinId, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        LocalizationManager.LanguageChanged += OnLanguageChanged;
    }

    public void Dispose()
    {
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
    }

    public event Action<UserSettings>? SettingsChanged;
    public event Action? OpenHandwritingRequested;
    public event Action? OpenVoiceRequested;
    public event Action? OpenSnippetPaletteRequested;
    public event Action? RestartAsAdminRequested;
    public event Action? ResetAnchorRequested;
    public event Action? ToggleLanguageRequested;

    public CustomDictViewModel CustomDict { get; }

    public SnippetsViewModel? Snippets { get; }

    public TypingStatsViewModel? TypingStats { get; }

    public CandidateViewModel PreviewCandidate { get; }

    public IReadOnlyList<SkinCardViewModel> SkinCards { get; }

    public IReadOnlyList<int> PageSizeOptions { get; } = [5, 6, 7, 8, 9];

    public RelayCommand<object> SelectTabCommand { get; }
    public RelayCommand<string> SelectSkinCommand { get; }
    public RelayCommand OpenHandwritingCommand { get; }
    public RelayCommand OpenVoiceCommand { get; }
    public RelayCommand OpenSnippetPaletteCommand { get; }
    public RelayCommand RestartAsAdminCommand { get; }
    public RelayCommand ResetAnchorCommand { get; }
    public RelayCommand ToggleLanguageCommand { get; }

    public bool IsRunningAsAdmin { get; }

    public string AdminStatusText => IsRunningAsAdmin
        ? LocalizationManager.Get("Str_General_AdminRunning")
        : LocalizationManager.Get("Str_General_AdminStandard");

    public int UiLanguageIndex
    {
        get => _settings.UiLanguage switch
        {
            UiLanguage.English => 1,
            UiLanguage.Chinese => 2,
            _ => 0
        };
        set
        {
            var lang = value switch
            {
                1 => UiLanguage.English,
                2 => UiLanguage.Chinese,
                _ => UiLanguage.Vietnamese
            };

            if (_settings.UiLanguage != lang)
            {
                _settings.UiLanguage = lang;
                OnPropertyChanged();
                LocalizationManager.ApplyLanguage(lang);
                NotifySettingsUpdated();
            }
        }
    }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, 5);
            if (SetProperty(ref _selectedTabIndex, clamped))
            {
                OnPropertyChanged(nameof(IsGeneralTab));
                OnPropertyChanged(nameof(IsAppearanceTab));
                OnPropertyChanged(nameof(IsCustomDictTab));
                OnPropertyChanged(nameof(IsSnippetsTab));
                OnPropertyChanged(nameof(IsStatsTab));
                OnPropertyChanged(nameof(IsSandboxTab));

                if (clamped == 4)
                {
                    TypingStats?.Refresh();
                }
            }
        }
    }

    public bool IsGeneralTab => _selectedTabIndex == 0;
    public bool IsAppearanceTab => _selectedTabIndex == 1;
    public bool IsCustomDictTab => _selectedTabIndex == 2;
    public bool IsSnippetsTab => _selectedTabIndex == 3;
    public bool IsStatsTab => _selectedTabIndex == 4;
    public bool IsSandboxTab => _selectedTabIndex == 5;

    public bool IsChineseActive => _languageMode == InputLanguageMode.Chinese;

    public string StatusText => _languageMode == InputLanguageMode.Chinese
        ? (_settings.ScriptMode == ChineseScriptMode.Traditional
            ? LocalizationManager.Get("Str_Status_ChineseTraditional")
            : LocalizationManager.Get("Str_Status_ChineseSimplified"))
        : LocalizationManager.Get("Str_Status_English");

    public bool IsSimplified
    {
        get => _settings.ScriptMode == ChineseScriptMode.Simplified;
        set
        {
            if (value && _settings.ScriptMode != ChineseScriptMode.Simplified)
            {
                _settings.ScriptMode = ChineseScriptMode.Simplified;
                OnPropertyChanged(nameof(IsSimplified));
                OnPropertyChanged(nameof(IsTraditional));
                OnPropertyChanged(nameof(StatusText));
                Snippets?.RefreshPreview();
                NotifySettingsUpdated();
            }
        }
    }

    public bool IsTraditional
    {
        get => _settings.ScriptMode == ChineseScriptMode.Traditional;
        set
        {
            if (value && _settings.ScriptMode != ChineseScriptMode.Traditional)
            {
                _settings.ScriptMode = ChineseScriptMode.Traditional;
                OnPropertyChanged(nameof(IsSimplified));
                OnPropertyChanged(nameof(IsTraditional));
                OnPropertyChanged(nameof(StatusText));
                Snippets?.RefreshPreview();
                NotifySettingsUpdated();
            }
        }
    }

    public bool ChinesePunctuation
    {
        get => _settings.ChinesePunctuation;
        set
        {
            if (_settings.ChinesePunctuation != value)
            {
                _settings.ChinesePunctuation = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool EnableLearning
    {
        get => _settings.EnableLearning;
        set
        {
            if (_settings.EnableLearning != value)
            {
                _settings.EnableLearning = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool EnableTypingStats
    {
        get => _settings.EnableTypingStats;
        set
        {
            if (_settings.EnableTypingStats != value)
            {
                _settings.EnableTypingStats = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool EnableHoverTranslate
    {
        get => _settings.EnableHoverTranslate;
        set
        {
            if (_settings.EnableHoverTranslate != value)
            {
                _settings.EnableHoverTranslate = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public int HoverModifierIndex
    {
        get => _settings.HoverTranslateModifier switch
        {
            HoverTranslateModifier.Ctrl => 1,
            HoverTranslateModifier.Shift => 2,
            _ => 0
        };
        set
        {
            var next = value switch
            {
                1 => HoverTranslateModifier.Ctrl,
                2 => HoverTranslateModifier.Shift,
                _ => HoverTranslateModifier.Alt
            };
            if (_settings.HoverTranslateModifier != next)
            {
                _settings.HoverTranslateModifier = next;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool ShiftToggleEnabled
    {
        get => _settings.ShiftToggleEnabled;
        set
        {
            if (_settings.ShiftToggleEnabled != value)
            {
                _settings.ShiftToggleEnabled = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool SnippetsInEnglishMode
    {
        get => _settings.SnippetsInEnglishMode;
        set
        {
            if (_settings.SnippetsInEnglishMode != value)
            {
                _settings.SnippetsInEnglishMode = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool StartWithWindows
    {
        get => _settings.StartWithWindows;
        set
        {
            if (_settings.StartWithWindows != value)
            {
                _settings.StartWithWindows = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public int ThemeIndex
    {
        get => _settings.Theme switch
        {
            ThemePreference.Light => 1,
            ThemePreference.Dark => 2,
            _ => 0
        };
        set
        {
            var pref = value switch
            {
                1 => ThemePreference.Light,
                2 => ThemePreference.Dark,
                _ => ThemePreference.System
            };

            if (_settings.Theme != pref)
            {
                _settings.Theme = pref;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool IsLearningMode
    {
        get => _settings.DisplayMode == CandidateDisplayMode.Learning;
        set
        {
            if (value && _settings.DisplayMode != CandidateDisplayMode.Learning)
            {
                _settings.DisplayMode = CandidateDisplayMode.Learning;
                OnPropertyChanged(nameof(IsLearningMode));
                OnPropertyChanged(nameof(IsCompactMode));
                NotifySettingsUpdated();
            }
        }
    }

    public bool IsCompactMode
    {
        get => _settings.DisplayMode == CandidateDisplayMode.Compact;
        set
        {
            if (value && _settings.DisplayMode != CandidateDisplayMode.Compact)
            {
                _settings.DisplayMode = CandidateDisplayMode.Compact;
                OnPropertyChanged(nameof(IsLearningMode));
                OnPropertyChanged(nameof(IsCompactMode));
                NotifySettingsUpdated();
            }
        }
    }

    public bool ShowPinyinTone
    {
        get => _settings.ShowPinyinTone;
        set
        {
            if (_settings.ShowPinyinTone != value)
            {
                _settings.ShowPinyinTone = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool ShowHanViet
    {
        get => _settings.ShowHanViet;
        set
        {
            if (_settings.ShowHanViet != value)
            {
                _settings.ShowHanViet = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool ShowVietnameseMeaning
    {
        get => _settings.ShowVietnameseMeaning;
        set
        {
            if (_settings.ShowVietnameseMeaning != value)
            {
                _settings.ShowVietnameseMeaning = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool ShowCompactFooterGloss
    {
        get => _settings.ShowCompactFooterGloss;
        set
        {
            if (_settings.ShowCompactFooterGloss != value)
            {
                _settings.ShowCompactFooterGloss = value;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public int FontSize
    {
        get => _settings.FontSize;
        set
        {
            var clamped = Math.Clamp(value, UserSettings.MinFontSize, UserSettings.MaxFontSize);
            if (_settings.FontSize != clamped)
            {
                _settings.FontSize = clamped;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public int PageSize
    {
        get => _settings.PageSize;
        set
        {
            var clamped = Math.Clamp(value, UserSettings.MinPageSize, UserSettings.MaxPageSize);
            if (_settings.PageSize != clamped)
            {
                _settings.PageSize = clamped;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public int PopupOpacityPercent
    {
        get => (int)Math.Round(_settings.PopupOpacity * 100.0);
        set
        {
            var clampedPct = Math.Clamp(value, 70, 100);
            var opacity = clampedPct / 100.0;
            if (Math.Abs(_settings.PopupOpacity - opacity) > 0.001)
            {
                _settings.PopupOpacity = opacity;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public int PopupCornerRadius
    {
        get => _settings.PopupCornerRadius;
        set
        {
            var clamped = Math.Clamp(value, UserSettings.MinPopupCornerRadius, UserSettings.MaxPopupCornerRadius);
            if (_settings.PopupCornerRadius != clamped)
            {
                _settings.PopupCornerRadius = clamped;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public string ActiveSkinDisplayName
    {
        get
        {
            var choice = SkinCatalog.AllChoices.FirstOrDefault(
                c => string.Equals(c.Id, _settings.SkinId, StringComparison.OrdinalIgnoreCase));
            if (choice is null)
            {
                return LocalizationManager.GetSkinDisplayName(SkinCatalog.SystemSkinId, "Theo Windows");
            }

            var displayName = LocalizationManager.GetSkinDisplayName(choice.Id, choice.DisplayName);
            var category = LocalizationManager.GetSkinCategory(choice.Category);
            return $"{displayName} ({category})";
        }
    }

    public int SchemeIndex
    {
        get => (int)_settings.Scheme;
        set
        {
            var scheme = Enum.IsDefined(typeof(PinyinScheme), value)
                ? (PinyinScheme)value
                : PinyinScheme.Quanpin;
            if (_settings.Scheme != scheme)
            {
                _settings.Scheme = scheme;
                OnPropertyChanged();
                NotifySettingsUpdated();
            }
        }
    }

    public bool FuzzyEnabled
    {
        get => _settings.Fuzzy.Enabled;
        set { if (_settings.Fuzzy.Enabled != value) { _settings.Fuzzy.Enabled = value; OnPropertyChanged(); NotifySettingsUpdated(); } }
    }

    public bool FuzzyZhZ { get => _settings.Fuzzy.ZhZ; set { if (_settings.Fuzzy.ZhZ != value) { _settings.Fuzzy.ZhZ = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyChC { get => _settings.Fuzzy.ChC; set { if (_settings.Fuzzy.ChC != value) { _settings.Fuzzy.ChC = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyShS { get => _settings.Fuzzy.ShS; set { if (_settings.Fuzzy.ShS != value) { _settings.Fuzzy.ShS = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyNL { get => _settings.Fuzzy.NL; set { if (_settings.Fuzzy.NL != value) { _settings.Fuzzy.NL = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyFH { get => _settings.Fuzzy.FH; set { if (_settings.Fuzzy.FH != value) { _settings.Fuzzy.FH = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyRL { get => _settings.Fuzzy.RL; set { if (_settings.Fuzzy.RL != value) { _settings.Fuzzy.RL = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyAnAng { get => _settings.Fuzzy.AnAng; set { if (_settings.Fuzzy.AnAng != value) { _settings.Fuzzy.AnAng = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyEnEng { get => _settings.Fuzzy.EnEng; set { if (_settings.Fuzzy.EnEng != value) { _settings.Fuzzy.EnEng = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyInIng { get => _settings.Fuzzy.InIng; set { if (_settings.Fuzzy.InIng != value) { _settings.Fuzzy.InIng = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyIanIang { get => _settings.Fuzzy.IanIang; set { if (_settings.Fuzzy.IanIang != value) { _settings.Fuzzy.IanIang = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }
    public bool FuzzyUanUang { get => _settings.Fuzzy.UanUang; set { if (_settings.Fuzzy.UanUang != value) { _settings.Fuzzy.UanUang = value; OnPropertyChanged(); NotifySettingsUpdated(); } } }

    public string SandboxText
    {
        get => _sandboxText;
        set => SetProperty(ref _sandboxText, value);
    }

    public void SyncFromState(UserSettings settings, InputLanguageMode lang)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _isSyncing = true;
        try
        {
            _settings = settings.Clone();
            _settings.Clamp();
            _languageMode = lang;

            UpdateSelectedSkinCard();

            OnPropertyChanged(nameof(IsChineseActive));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(UiLanguageIndex));
            OnPropertyChanged(nameof(IsSimplified));
            OnPropertyChanged(nameof(IsTraditional));
            OnPropertyChanged(nameof(ChinesePunctuation));
            OnPropertyChanged(nameof(EnableLearning));
            OnPropertyChanged(nameof(EnableTypingStats));
            OnPropertyChanged(nameof(EnableHoverTranslate));
            OnPropertyChanged(nameof(HoverModifierIndex));
            OnPropertyChanged(nameof(ShiftToggleEnabled));
            OnPropertyChanged(nameof(SnippetsInEnglishMode));
            OnPropertyChanged(nameof(StartWithWindows));
            OnPropertyChanged(nameof(ThemeIndex));
            OnPropertyChanged(nameof(IsLearningMode));
            OnPropertyChanged(nameof(IsCompactMode));
            OnPropertyChanged(nameof(ShowPinyinTone));
            OnPropertyChanged(nameof(ShowHanViet));
            OnPropertyChanged(nameof(ShowVietnameseMeaning));
            OnPropertyChanged(nameof(ShowCompactFooterGloss));
            OnPropertyChanged(nameof(FontSize));
            OnPropertyChanged(nameof(PageSize));
            OnPropertyChanged(nameof(PopupOpacityPercent));
            OnPropertyChanged(nameof(PopupCornerRadius));
            OnPropertyChanged(nameof(ActiveSkinDisplayName));
            OnPropertyChanged(nameof(SchemeIndex));
            OnPropertyChanged(nameof(FuzzyEnabled));
            OnPropertyChanged(nameof(FuzzyZhZ));
            OnPropertyChanged(nameof(FuzzyChC));
            OnPropertyChanged(nameof(FuzzyShS));
            OnPropertyChanged(nameof(FuzzyNL));
            OnPropertyChanged(nameof(FuzzyFH));
            OnPropertyChanged(nameof(FuzzyRL));
            OnPropertyChanged(nameof(FuzzyAnAng));
            OnPropertyChanged(nameof(FuzzyEnEng));
            OnPropertyChanged(nameof(FuzzyInIng));
            OnPropertyChanged(nameof(FuzzyIanIang));
            OnPropertyChanged(nameof(FuzzyUanUang));

            PreviewCandidate.UpdateSamplePreview(_settings);
            Snippets?.RefreshPreview();
        }
        finally
        {
            _isSyncing = false;
        }
    }

    public void RefreshLocalizedStrings()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AdminStatusText));
        OnPropertyChanged(nameof(ActiveSkinDisplayName));

        for (var i = 0; i < SkinCards.Count; i++)
        {
            SkinCards[i].RefreshLocalization();
        }

        PreviewCandidate.UpdateSamplePreview(_settings);
        CustomDict.RefreshLocalization();
        Snippets?.RefreshLocalization();
        TypingStats?.RefreshLocalization();
    }

    private void OnLanguageChanged(UiLanguage _)
    {
        RefreshLocalizedStrings();
    }

    private void SelectSkin(string? skinId)
    {
        var normalized = SkinCatalog.NormalizeSkinId(skinId);
        if (string.Equals(_settings.SkinId, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _settings.SkinId = normalized;
        _settings.Theme = normalized switch
        {
            SkinCatalog.FluentLightId => ThemePreference.Light,
            SkinCatalog.FluentDarkId => ThemePreference.Dark,
            SkinCatalog.SystemSkinId => ThemePreference.System,
            _ => SkinCatalog.TryGetExplicitSkin(normalized)?.IsDark == true
                ? ThemePreference.Dark
                : ThemePreference.Light
        };

        var explicitSkin = SkinCatalog.TryGetExplicitSkin(normalized);
        if (explicitSkin is not null)
        {
            _settings.PopupOpacity = explicitSkin.DefaultOpacity;
            _settings.PopupCornerRadius = explicitSkin.DefaultCornerRadius;
            OnPropertyChanged(nameof(PopupOpacityPercent));
            OnPropertyChanged(nameof(PopupCornerRadius));
        }

        UpdateSelectedSkinCard();
        OnPropertyChanged(nameof(ThemeIndex));
        OnPropertyChanged(nameof(ActiveSkinDisplayName));
        NotifySettingsUpdated();
    }

    private void UpdateSelectedSkinCard()
    {
        foreach (var card in SkinCards)
        {
            card.IsSelected = string.Equals(card.Id, _settings.SkinId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void SelectTab(object? parameter)
    {
        if (parameter is int index)
        {
            SelectedTabIndex = index;
        }
        else if (parameter is string s && int.TryParse(s, out var parsed))
        {
            SelectedTabIndex = parsed;
        }
    }

    private void NotifySettingsUpdated()
    {
        PreviewCandidate.UpdateSamplePreview(_settings);

        if (!_isSyncing)
        {
            SettingsChanged?.Invoke(_settings.Clone());
        }
    }
}

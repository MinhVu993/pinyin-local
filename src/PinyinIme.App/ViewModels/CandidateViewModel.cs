using System.Collections.ObjectModel;
using PinyinIme.App.Localization;
using PinyinIme.Core.Models;
using PinyinIme.Core.Text;

namespace PinyinIme.App.ViewModels;

public sealed class CandidateViewModel : ObservableObject
{
    private static readonly UserSettings UtilityGlossSettings = new()
    {
        ShowPinyinTone = true,
        ShowHanViet = true,
        ShowVietnameseMeaning = true
    };

    private string _pendingCommittedText = string.Empty;
    private string _compositionDisplay = string.Empty;
    private string _scriptBadge = "简";
    private string _punctuationBadge = "。";
    private string _modeBadge = LocalizationManager.Get("Str_Candidate_ModeLearning");
    private string _pageInfo = "1/1";
    private bool _canGoPrev;
    private bool _canGoNext;
    private bool _isLearningMode = true;
    private bool _isCompactMode;
    private bool _showCompactFooterGloss = true;
    private string _selectedCompactGloss = string.Empty;
    private double _fontSize = 16;
    private double _popupOpacity = UserSettings.DefaultPopupOpacity;
    private System.Windows.CornerRadius _popupCornerRadius = new(UserSettings.DefaultPopupCornerRadius);
    private System.Windows.CornerRadius _popupHeaderCornerRadius = new(UserSettings.DefaultPopupCornerRadius, UserSettings.DefaultPopupCornerRadius, 0, 0);

    public ObservableCollection<CandidateItemViewModel> Items { get; } = new();

    public string PendingCommittedText
    {
        get => _pendingCommittedText;
        set
        {
            if (SetProperty(ref _pendingCommittedText, value))
            {
                OnPropertyChanged(nameof(HasPendingCommittedText));
            }
        }
    }

    public bool HasPendingCommittedText => !string.IsNullOrEmpty(_pendingCommittedText);

    public string CompositionDisplay
    {
        get => _compositionDisplay;
        set => SetProperty(ref _compositionDisplay, value);
    }

    public string ScriptBadge
    {
        get => _scriptBadge;
        set => SetProperty(ref _scriptBadge, value);
    }

    public string PunctuationBadge
    {
        get => _punctuationBadge;
        set => SetProperty(ref _punctuationBadge, value);
    }

    public string ModeBadge
    {
        get => _modeBadge;
        set => SetProperty(ref _modeBadge, value);
    }

    public string PageInfo
    {
        get => _pageInfo;
        set => SetProperty(ref _pageInfo, value);
    }

    public bool CanGoPrev
    {
        get => _canGoPrev;
        set => SetProperty(ref _canGoPrev, value);
    }

    public bool CanGoNext
    {
        get => _canGoNext;
        set => SetProperty(ref _canGoNext, value);
    }

    public bool IsLearningMode
    {
        get => _isLearningMode;
        set => SetProperty(ref _isLearningMode, value);
    }

    public bool IsCompactMode
    {
        get => _isCompactMode;
        set => SetProperty(ref _isCompactMode, value);
    }

    public bool ShowCompactFooterGloss
    {
        get => _showCompactFooterGloss;
        set
        {
            if (SetProperty(ref _showCompactFooterGloss, value))
            {
                OnPropertyChanged(nameof(IsCompactFooterVisible));
            }
        }
    }

    public string SelectedCompactGloss
    {
        get => _selectedCompactGloss;
        set
        {
            if (SetProperty(ref _selectedCompactGloss, value))
            {
                OnPropertyChanged(nameof(IsCompactFooterVisible));
            }
        }
    }

    public bool IsCompactFooterVisible => _showCompactFooterGloss && !string.IsNullOrWhiteSpace(_selectedCompactGloss);

    public double FontSize
    {
        get => _fontSize;
        set => SetProperty(ref _fontSize, value);
    }

    public double PopupOpacity
    {
        get => _popupOpacity;
        set => SetProperty(ref _popupOpacity, value);
    }

    public System.Windows.CornerRadius PopupCornerRadius
    {
        get => _popupCornerRadius;
        set => SetProperty(ref _popupCornerRadius, value);
    }

    public System.Windows.CornerRadius PopupHeaderCornerRadius
    {
        get => _popupHeaderCornerRadius;
        set => SetProperty(ref _popupHeaderCornerRadius, value);
    }

    public void UpdateFromResult(InputResult result, UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(settings);

        PendingCommittedText = result.PendingCommittedText ?? string.Empty;
        CompositionDisplay = result.CompositionDisplay ?? string.Empty;
        ScriptBadge = result.ScriptMode == ChineseScriptMode.Traditional ? "繁" : "简";
        PunctuationBadge = result.ChinesePunctuation ? "。" : "En.";

        var isLearning = result.DisplayMode == CandidateDisplayMode.Learning;
        IsLearningMode = isLearning;
        IsCompactMode = !isLearning;
        ModeBadge = CompositionDisplay.StartsWith('/')
            ? LocalizationManager.Get("Str_Candidate_ModeSnippet")
            : (isLearning
                ? LocalizationManager.Get("Str_Candidate_ModeLearning")
                : LocalizationManager.Get("Str_Candidate_ModeCompact"));

        var totalPages = Math.Max(1, result.TotalPages);
        var currentPageDisplay = Math.Clamp(result.CurrentPage + 1, 1, totalPages);
        PageInfo = $"{currentPageDisplay}/{totalPages}";
        CanGoPrev = result.CurrentPage > 0;
        CanGoNext = result.CurrentPage + 1 < result.TotalPages;

        FontSize = settings.FontSize;
        ShowCompactFooterGloss = settings.ShowCompactFooterGloss;
        PopupOpacity = Math.Clamp(settings.PopupOpacity, UserSettings.MinPopupOpacity, UserSettings.MaxPopupOpacity);
        var radius = Math.Clamp(settings.PopupCornerRadius, UserSettings.MinPopupCornerRadius, UserSettings.MaxPopupCornerRadius);
        PopupCornerRadius = new System.Windows.CornerRadius(radius);
        var innerTopRadius = Math.Max(0, radius - 1);
        PopupHeaderCornerRadius = new System.Windows.CornerRadius(innerTopRadius, innerTopRadius, 0, 0);

        Items.Clear();
        var candidates = result.PageCandidates;
        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            var isUtility = c.Kind == MatchKind.Utility;
            Items.Add(new CandidateItemViewModel
            {
                IndexOnPage = i,
                DisplayNumber = (i + 1).ToString(),
                DisplayText = c.DisplayText,
                PinyinTone = c.PinyinTone,
                HanViet = c.HanViet,
                MeaningVi = c.MeaningVi,
                ShowPinyinTone = isUtility || settings.ShowPinyinTone,
                ShowHanViet = isUtility || settings.ShowHanViet,
                ShowVietnameseMeaning = isUtility || settings.ShowVietnameseMeaning,
                IsSelected = i == result.SelectedIndexOnPage,
                FontSize = settings.FontSize
            });
        }

        if (candidates.Count > 0 && result.SelectedIndexOnPage >= 0 && result.SelectedIndexOnPage < candidates.Count)
        {
            var selected = candidates[result.SelectedIndexOnPage];
            var glossSettings = selected.Kind == MatchKind.Utility ? UtilityGlossSettings : settings;
            SelectedCompactGloss = CandidateGlossFormatter.FormatGloss(selected, glossSettings);
        }
        else
        {
            SelectedCompactGloss = string.Empty;
        }
    }

    public void UpdateSamplePreview(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var isTraditional = settings.ScriptMode == ChineseScriptMode.Traditional;
        var sampleCandidates = new List<Candidate>
        {
            new("你好", "你好", "nihao", "nǐ hǎo", "NHĨ HẢO", "xin chào", 2, 100.0, MatchKind.ExactFull),
            new("拟好", isTraditional ? "擬好" : "拟好", "nihao", "nǐ hǎo", "NGHĨ HẢO", "soạn thảo xong", 2, 85.0, MatchKind.ExactFull),
            new("妮好", "妮好", "nihao", "nī hǎo", "NI HẢO", "cô bé tốt", 2, 70.0, MatchKind.ExactFull),
            new("你", "你", "ni", "nǐ", "NHĨ", "bạn, anh, chị", 1, 60.0, MatchKind.SingleChar),
            new("泥", "泥", "ni", "ní", "NÊ", "bùn, đất sét", 1, 50.0, MatchKind.SingleChar)
        };

        var sampleResult = new InputResult(
            Handled: true,
            CommitText: null,
            ShowPopup: true,
            CompositionDisplay: "ni'hao",
            PendingCommittedText: string.Empty,
            PageCandidates: sampleCandidates,
            SelectedIndexOnPage: 0,
            CurrentPage: 0,
            TotalPages: 3,
            StateFlagsChanged: false,
            LanguageMode: InputLanguageMode.Chinese,
            ScriptMode: settings.ScriptMode,
            DisplayMode: settings.DisplayMode,
            ChinesePunctuation: settings.ChinesePunctuation);

        UpdateFromResult(sampleResult, settings);
    }
}

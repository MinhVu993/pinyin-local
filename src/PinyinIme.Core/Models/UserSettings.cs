namespace PinyinIme.Core.Models;

public sealed class UserSettings
{
    public const int MinFontSize = 12;
    public const int MaxFontSize = 24;
    public const int MinPageSize = 5;
    public const int MaxPageSize = 9;
    public const double MinPopupOpacity = 0.70;
    public const double MaxPopupOpacity = 1.00;
    public const double DefaultPopupOpacity = 0.98;
    public const int MinPopupCornerRadius = 0;
    public const int MaxPopupCornerRadius = 24;
    public const int DefaultPopupCornerRadius = 12;
    public const int MaxRecentSymbols = 24;

    public ChineseScriptMode ScriptMode { get; set; } = ChineseScriptMode.Simplified;
    public CandidateDisplayMode DisplayMode { get; set; } = CandidateDisplayMode.Learning;
    public ThemePreference Theme { get; set; } = ThemePreference.System;
    public UiLanguage UiLanguage { get; set; } = UiLanguage.Vietnamese;
    public PinyinScheme Scheme { get; set; } = PinyinScheme.Quanpin;
    public FuzzyPinyinSettings Fuzzy { get; set; } = new();
    public VoiceModelSize VoiceModel { get; set; } = VoiceModelSize.Base;
    public bool VoiceAutoCommit { get; set; } = true;
    public string SkinId { get; set; } = SkinCatalog.SystemSkinId;
    public double PopupOpacity { get; set; } = DefaultPopupOpacity;
    public int PopupCornerRadius { get; set; } = DefaultPopupCornerRadius;
    public bool ChinesePunctuation { get; set; } = true;
    public bool AutoPairPunctuation { get; set; } = false;
    public bool SnippetsInEnglishMode { get; set; } = false;
    public List<string> RecentSymbols { get; set; } = new();
    public bool EnableLearning { get; set; } = true;
    public bool EnableTypingStats { get; set; } = true;
    public bool EnableHoverTranslate { get; set; } = true;
    public HoverTranslateModifier HoverTranslateModifier { get; set; } = HoverTranslateModifier.Alt;
    public bool ShiftToggleEnabled { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool ShowPinyinTone { get; set; } = true;
    public bool ShowHanViet { get; set; } = true;
    public bool ShowVietnameseMeaning { get; set; } = true;
    public bool ShowCompactFooterGloss { get; set; } = true;
    public int FontSize { get; set; } = 16;
    public int PageSize { get; set; } = 5;
    public double? ManualAnchorX { get; set; }
    public double? ManualAnchorY { get; set; }

    public UserSettings Clone() => new()
    {
        ScriptMode = ScriptMode,
        DisplayMode = DisplayMode,
        Theme = Theme,
        UiLanguage = UiLanguage,
        Scheme = Scheme,
        Fuzzy = (Fuzzy ?? new FuzzyPinyinSettings()).Clone(),
        VoiceModel = VoiceModel,
        VoiceAutoCommit = VoiceAutoCommit,
        SkinId = SkinId,
        PopupOpacity = PopupOpacity,
        PopupCornerRadius = PopupCornerRadius,
        ChinesePunctuation = ChinesePunctuation,
        AutoPairPunctuation = AutoPairPunctuation,
        SnippetsInEnglishMode = SnippetsInEnglishMode,
        RecentSymbols = RecentSymbols is null ? new List<string>() : new List<string>(RecentSymbols),
        EnableLearning = EnableLearning,
        EnableTypingStats = EnableTypingStats,
        EnableHoverTranslate = EnableHoverTranslate,
        HoverTranslateModifier = HoverTranslateModifier,
        ShiftToggleEnabled = ShiftToggleEnabled,
        StartWithWindows = StartWithWindows,
        ShowPinyinTone = ShowPinyinTone,
        ShowHanViet = ShowHanViet,
        ShowVietnameseMeaning = ShowVietnameseMeaning,
        ShowCompactFooterGloss = ShowCompactFooterGloss,
        FontSize = FontSize,
        PageSize = PageSize,
        ManualAnchorX = ManualAnchorX,
        ManualAnchorY = ManualAnchorY
    };

    public void Clamp()
    {
        FontSize = Math.Clamp(FontSize, MinFontSize, MaxFontSize);
        PageSize = Math.Clamp(PageSize, MinPageSize, MaxPageSize);
        SkinId = SkinCatalog.NormalizeSkinId(SkinId);
        PopupOpacity = double.IsFinite(PopupOpacity)
            ? Math.Clamp(PopupOpacity, MinPopupOpacity, MaxPopupOpacity)
            : DefaultPopupOpacity;
        PopupCornerRadius = Math.Clamp(PopupCornerRadius, MinPopupCornerRadius, MaxPopupCornerRadius);
        if (!Enum.IsDefined(UiLanguage))
        {
            UiLanguage = UiLanguage.Vietnamese;
        }

        if (!Enum.IsDefined(Scheme))
        {
            Scheme = PinyinScheme.Quanpin;
        }

        if (!Enum.IsDefined(VoiceModel))
        {
            VoiceModel = VoiceModelSize.Base;
        }

        if (!Enum.IsDefined(HoverTranslateModifier))
        {
            HoverTranslateModifier = HoverTranslateModifier.Alt;
        }

        Fuzzy ??= new FuzzyPinyinSettings();

        if (RecentSymbols is null)
        {
            RecentSymbols = new List<string>();
        }
        else
        {
            var normalized = new List<string>(Math.Min(RecentSymbols.Count, MaxRecentSymbols));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var symbol in RecentSymbols)
            {
                if (string.IsNullOrWhiteSpace(symbol))
                {
                    continue;
                }

                if (seen.Add(symbol))
                {
                    normalized.Add(symbol);
                    if (normalized.Count >= MaxRecentSymbols)
                    {
                        break;
                    }
                }
            }

            RecentSymbols = normalized;
        }
    }
}

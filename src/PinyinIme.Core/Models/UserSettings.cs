namespace PinyinIme.Core.Models;

public sealed class UserSettings
{
    public const int MinFontSize = 12;
    public const int MaxFontSize = 24;
    public const int MinPageSize = 5;
    public const int MaxPageSize = 9;

    public ChineseScriptMode ScriptMode { get; set; } = ChineseScriptMode.Simplified;
    public CandidateDisplayMode DisplayMode { get; set; } = CandidateDisplayMode.Learning;
    public ThemePreference Theme { get; set; } = ThemePreference.System;
    public bool ChinesePunctuation { get; set; } = true;
    public bool EnableLearning { get; set; } = true;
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
        ChinesePunctuation = ChinesePunctuation,
        EnableLearning = EnableLearning,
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
    }
}

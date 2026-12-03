namespace PinyinIme.Core.Models;

public enum InputLanguageMode
{
    English,
    Chinese
}

public enum ChineseScriptMode
{
    Simplified,
    Traditional
}

public enum CandidateDisplayMode
{
    Learning,
    Compact
}

public enum ThemePreference
{
    System,
    Light,
    Dark
}

public enum UiLanguage
{
    Vietnamese,
    English,
    Chinese
}

public enum PinyinScheme
{
    Quanpin,
    Xiaohe,
    Microsoft,
    Ziranma
}

public enum VoiceModelSize
{
    Tiny,
    Base,
    Small
}

public enum HoverTranslateModifier
{
    Alt,
    Ctrl,
    Shift
}

public enum MatchKind
{
    CustomWord,
    ExactFull,
    ViterbiSentence,
    ExactAbbreviation,
    Prefix,
    SingleChar,
    Utility
}

public enum ImeKey
{
    A, B, C, D, E, F, G, H, I, J, K, L, M,
    N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    Space,
    Enter,
    Escape,
    Backspace,
    Up,
    Down,
    Left,
    Right,
    PageUp,
    PageDown,
    Minus,
    Equals,
    Apostrophe,
    Comma,
    Period,
    Slash,
    Semicolon,
    OpenBracket,
    CloseBracket,
    Backslash,
    Shift,
    Other
}

namespace PinyinIme.Core.Models;

public sealed record InputResult(
    bool Handled,
    string? CommitText,
    bool ShowPopup,
    string CompositionDisplay,
    string PendingCommittedText,
    IReadOnlyList<Candidate> PageCandidates,
    int SelectedIndexOnPage,
    int CurrentPage,
    int TotalPages,
    bool StateFlagsChanged,
    InputLanguageMode LanguageMode,
    ChineseScriptMode ScriptMode,
    CandidateDisplayMode DisplayMode,
    bool ChinesePunctuation,
    IReadOnlyList<(string Phrase, string PinyinPlain)>? LearnedItems = null,
    int CursorLeftSteps = 0,
    string? UsedSnippetId = null,
    bool CommittedFirstCandidate = false)
{
    public static InputResult PassThrough(
        InputLanguageMode lang,
        ChineseScriptMode script,
        CandidateDisplayMode display,
        bool cnPunct,
        int cursorLeftSteps = 0) =>
        new(
            Handled: false,
            CommitText: null,
            ShowPopup: false,
            CompositionDisplay: string.Empty,
            PendingCommittedText: string.Empty,
            PageCandidates: Array.Empty<Candidate>(),
            SelectedIndexOnPage: 0,
            CurrentPage: 0,
            TotalPages: 0,
            StateFlagsChanged: false,
            LanguageMode: lang,
            ScriptMode: script,
            DisplayMode: display,
            ChinesePunctuation: cnPunct,
            LearnedItems: null,
            CursorLeftSteps: cursorLeftSteps,
            UsedSnippetId: null,
            CommittedFirstCandidate: false);
}

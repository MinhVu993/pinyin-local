using System.Text;
using PinyinIme.Core.Models;
using PinyinIme.Core.Pinyin;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.Core.Engine;

/// <summary>
/// Deterministic, platform-independent IME key-event state machine managing CN/EN mode switching,
/// Shift-tap detection, global hotkeys, Pinyin composition, inline slash snippet commands,
/// candidate pagination, partial commits with undo support, and smart Chinese punctuation mapping.
/// </summary>
public sealed class InputSession
{
    private const long ShiftTapThresholdMs = 400L;
    private const int MaxLearnedAssembledPhraseRunes = 8;

    private enum CompositionKind
    {
        None,
        Pinyin,
        SnippetCommand
    }

    private readonly CandidateEngine _candidateEngine;
    private readonly PunctuationMapper _punctuationMapper;
    private readonly ISnippetStore? _snippetStore;
    private readonly Func<string?>? _clipboardTextProvider;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Stack<PartialCommitStep> _partialStack = new();

    private UserSettings _settings;
    private CompositionKind _compositionKind;
    private string _rawPinyin = string.Empty;
    private string _snippetQuery = string.Empty;
    private string _pendingCommittedText = string.Empty;
    private SegmentationPath? _bestPath;
    private IReadOnlyList<Candidate> _allCandidates = Array.Empty<Candidate>();
    private int _currentPage;
    private int _selectedIndexOnPage;

    private bool _isShiftDown;
    private bool _shiftTapEligible;
    private long _shiftDownTimestampMs;

    public InputLanguageMode LanguageMode { get; private set; }

    public bool IsComposing => _compositionKind != CompositionKind.None;

    public string RawPinyin => _rawPinyin;

    public string PendingCommittedText => _pendingCommittedText;

    public UserSettings Settings => _settings.Clone();

    public InputSession(
        CandidateEngine candidateEngine,
        PunctuationMapper punctuationMapper,
        UserSettings settings,
        InputLanguageMode initialLanguage = InputLanguageMode.Chinese,
        ISnippetStore? snippetStore = null,
        Func<string?>? clipboardTextProvider = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(candidateEngine);
        ArgumentNullException.ThrowIfNull(punctuationMapper);
        ArgumentNullException.ThrowIfNull(settings);

        _candidateEngine = candidateEngine;
        _punctuationMapper = punctuationMapper;
        _snippetStore = snippetStore;
        _clipboardTextProvider = clipboardTextProvider;
        _clock = clock ?? (static () => DateTimeOffset.Now);
        _settings = settings.Clone();
        _settings.Clamp();
        LanguageMode = initialLanguage;
    }

    /// <summary>
    /// Processes a single keyboard event and returns the resulting IME action and popup state.
    /// </summary>
    public InputResult HandleKey(ImeKeyEvent keyEvent)
    {
        ArgumentNullException.ThrowIfNull(keyEvent);

        // 1. Shift tap detection (active across CN and EN modes on both KeyDown and KeyUp)
        if (keyEvent.Key == ImeKey.Shift)
        {
            return HandleShiftKey(keyEvent);
        }

        // Any other KeyDown cancels Shift-tap eligibility (e.g., Shift+A, Ctrl+Shift+F)
        if (keyEvent.IsKeyDown)
        {
            _shiftTapEligible = false;
        }
        else
        {
            // 2. Non-Shift KeyUp always passes through untouched
            return PassThrough();
        }

        // 3. Global IME hotkeys (active on KeyDown in BOTH CN and EN modes)
        if (keyEvent.CtrlPressed && !keyEvent.AltPressed && !keyEvent.WinPressed)
        {
            if (keyEvent.Key == ImeKey.Space && !keyEvent.ShiftPressed)
            {
                return ToggleLanguageMode();
            }

            if (keyEvent.Key == ImeKey.F && keyEvent.ShiftPressed)
            {
                return ToggleScriptMode();
            }

            if (keyEvent.Key == ImeKey.Period && !keyEvent.ShiftPressed)
            {
                return ToggleChinesePunctuation();
            }

            if (keyEvent.Key == ImeKey.L && keyEvent.ShiftPressed)
            {
                return ToggleDisplayMode();
            }
        }

        // 4. All other Ctrl / Alt / Win chords pass straight through to the OS/target app
        if (keyEvent.CtrlPressed || keyEvent.AltPressed || keyEvent.WinPressed)
        {
            if (!IsComposing)
            {
                _punctuationMapper.NotifyDigitOrAsciiChar('\0');
            }

            return PassThrough();
        }

        // 5. English mode: active snippet command, optional '/' trigger, or ASCII context tracking + pass-through
        if (LanguageMode == InputLanguageMode.English)
        {
            if (_compositionKind == CompositionKind.SnippetCommand)
            {
                return HandleSnippetComposingKey(keyEvent);
            }

            if (_settings.SnippetsInEnglishMode && CanTriggerSnippetMode(keyEvent))
            {
                return EnterSnippetCommandMode();
            }

            var enChar = ResolveCharacter(keyEvent);
            _punctuationMapper.NotifyDigitOrAsciiChar(enChar ?? '\0');
            return PassThrough();
        }

        // 6 & 7. Chinese mode dispatch
        return _compositionKind switch
        {
            CompositionKind.SnippetCommand => HandleSnippetComposingKey(keyEvent),
            CompositionKind.Pinyin => HandleChineseComposingKey(keyEvent),
            _ => HandleChineseIdleKey(keyEvent)
        };
    }

    /// <summary>
    /// Commits (or partially commits) the candidate at <paramref name="indexOnPage"/> on the active page.
    /// </summary>
    public InputResult SelectCandidateOnPage(int indexOnPage)
    {
        if (!IsComposing)
        {
            return PassThrough();
        }

        if (_compositionKind == CompositionKind.SnippetCommand)
        {
            return SelectSnippetOnPage(indexOnPage);
        }

        var pageCandidates = GetCurrentPageCandidates();
        if (indexOnPage < 0 || indexOnPage >= pageCandidates.Count)
        {
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        var candidate = pageCandidates[indexOnPage];

        var isPartial = _bestPath is not null
            && candidate.Kind is MatchKind.Prefix or MatchKind.SingleChar
            && candidate.ConsumedSyllables > 0
            && candidate.ConsumedSyllables < _bestPath.Tokens.Count;

        if (isPartial)
        {
            var lastToken = _bestPath!.Tokens[candidate.ConsumedSyllables - 1];
            var endPos = Math.Clamp(lastToken.StartIndex + lastToken.Length, 0, _rawPinyin.Length);
            while (endPos < _rawPinyin.Length && _rawPinyin[endPos] == '\'')
            {
                endPos++;
            }

            if (endPos < _rawPinyin.Length)
            {
                var consumedRawSlice = _rawPinyin[..endPos];
                var remainingRaw = _rawPinyin[endPos..];

                _partialStack.Push(new PartialCommitStep(
                    DisplayText: candidate.DisplayText,
                    SimplifiedText: candidate.SimplifiedText,
                    ConsumedRawPrefix: consumedRawSlice,
                    PinyinPlain: candidate.PinyinPlain,
                    RemainingRawLengthAtCommit: remainingRaw.Length,
                    IsCustomWord: candidate.Kind == MatchKind.CustomWord));

                _pendingCommittedText += candidate.DisplayText;
                _rawPinyin = remainingRaw;
                RecomputeCandidates(resetNavigation: true);
                return BuildComposingResult(handled: true, stateFlagsChanged: false);
            }
        }

        // Full commit
        var finalText = _pendingCommittedText + candidate.DisplayText;
        var learnedItems = BuildLearnedItems(candidate);
        var committedFirstCandidate = _currentPage == 0 && indexOnPage == 0;

        ClearCompositionState();
        _punctuationMapper.NotifyCommittedText(finalText);
        return BuildIdleResult(
            handled: true,
            commitText: finalText,
            stateFlagsChanged: false,
            learnedItems: learnedItems,
            committedFirstCandidate: committedFirstCandidate);
    }

    /// <summary>
    /// Advances to the next candidate page if available.
    /// </summary>
    public InputResult NextPage()
    {
        if (!IsComposing)
        {
            return PassThrough();
        }

        var totalPages = GetTotalPages();
        if (_currentPage + 1 < totalPages)
        {
            _currentPage++;
            _selectedIndexOnPage = 0;
        }

        return BuildComposingResult(handled: true, stateFlagsChanged: false);
    }

    /// <summary>
    /// Moves to the previous candidate page if available.
    /// </summary>
    public InputResult PreviousPage()
    {
        if (!IsComposing)
        {
            return PassThrough();
        }

        if (_currentPage > 0)
        {
            _currentPage--;
            _selectedIndexOnPage = 0;
        }

        return BuildComposingResult(handled: true, stateFlagsChanged: false);
    }

    /// <summary>
    /// Cancels the active Pinyin composition and hides the candidate popup without committing text.
    /// </summary>
    public InputResult CancelComposition()
    {
        _shiftTapEligible = false;
        ClearCompositionState();
        return BuildIdleResult(handled: true, commitText: null, stateFlagsChanged: false);
    }

    /// <summary>
    /// Toggles Chinese ↔ English mode. When switching out of Chinese mode while composing,
    /// flushes the raw pending text as <see cref="InputResult.CommitText"/>.
    /// </summary>
    public InputResult ToggleLanguageMode()
        => ToggleLanguageModeInternal(handled: true);

    /// <summary>
    /// Toggles Simplified ↔ Traditional Chinese mode and refreshes active popup candidates if composing.
    /// </summary>
    public InputResult ToggleScriptMode()
    {
        _settings.ScriptMode = _settings.ScriptMode == ChineseScriptMode.Simplified
            ? ChineseScriptMode.Traditional
            : ChineseScriptMode.Simplified;

        if (IsComposing)
        {
            if (_compositionKind == CompositionKind.SnippetCommand)
            {
                RecomputeSnippetCandidates(resetNavigation: false);
            }
            else
            {
                RebuildPendingCommittedTextForScript();
                RecomputeCandidates(resetNavigation: false);
            }

            return BuildComposingResult(handled: true, stateFlagsChanged: true);
        }

        return BuildIdleResult(handled: true, commitText: null, stateFlagsChanged: true);
    }

    /// <summary>
    /// Toggles Learning ↔ Compact candidate display mode.
    /// </summary>
    public InputResult ToggleDisplayMode()
    {
        _settings.DisplayMode = _settings.DisplayMode == CandidateDisplayMode.Learning
            ? CandidateDisplayMode.Compact
            : CandidateDisplayMode.Learning;

        return IsComposing
            ? BuildComposingResult(handled: true, stateFlagsChanged: true)
            : BuildIdleResult(handled: true, commitText: null, stateFlagsChanged: true);
    }

    /// <summary>
    /// Toggles Chinese full-width punctuation mapping on or off.
    /// </summary>
    public InputResult ToggleChinesePunctuation()
    {
        _settings.ChinesePunctuation = !_settings.ChinesePunctuation;

        return IsComposing
            ? BuildComposingResult(handled: true, stateFlagsChanged: true)
            : BuildIdleResult(handled: true, commitText: null, stateFlagsChanged: true);
    }

    /// <summary>
    /// Applies updated settings (clamped to valid ranges) and refreshes candidates if composing.
    /// </summary>
    public void UpdateSettings(UserSettings newSettings)
    {
        ArgumentNullException.ThrowIfNull(newSettings);

        var scriptChanged = _settings.ScriptMode != newSettings.ScriptMode;
        _settings = newSettings.Clone();
        _settings.Clamp();

        if (!_settings.ShiftToggleEnabled)
        {
            _shiftTapEligible = false;
        }

        if (IsComposing)
        {
            if (_compositionKind == CompositionKind.SnippetCommand)
            {
                RecomputeSnippetCandidates(resetNavigation: false);
            }
            else
            {
                if (scriptChanged)
                {
                    RebuildPendingCommittedTextForScript();
                }

                RecomputeCandidates(resetNavigation: false);
            }
        }
    }

    private InputResult HandleShiftKey(ImeKeyEvent keyEvent)
    {
        if (keyEvent.IsKeyDown)
        {
            if (!_isShiftDown)
            {
                _isShiftDown = true;
                if (_settings.ShiftToggleEnabled && !keyEvent.CtrlPressed && !keyEvent.AltPressed && !keyEvent.WinPressed)
                {
                    _shiftTapEligible = true;
                    _shiftDownTimestampMs = keyEvent.TimestampMs;
                }
                else
                {
                    _shiftTapEligible = false;
                }
            }
            else if (keyEvent.CtrlPressed || keyEvent.AltPressed || keyEvent.WinPressed || !_settings.ShiftToggleEnabled)
            {
                // OS auto-repeat while holding Shift: keep original _shiftDownTimestampMs intact.
                _shiftTapEligible = false;
            }

            return PassThrough();
        }

        // Shift KeyUp
        _isShiftDown = false;
        var eligible = _shiftTapEligible;
        _shiftTapEligible = false;

        if (eligible
            && _settings.ShiftToggleEnabled
            && !keyEvent.CtrlPressed
            && !keyEvent.AltPressed
            && !keyEvent.WinPressed)
        {
            var elapsedMs = keyEvent.TimestampMs - _shiftDownTimestampMs;
            if (elapsedMs >= 0 && elapsedMs < ShiftTapThresholdMs)
            {
                // Keep Handled = false on Shift KeyUp so Windows modifier state stays clean.
                return ToggleLanguageModeInternal(handled: false);
            }
        }

        return PassThrough();
    }

    private InputResult ToggleLanguageModeInternal(bool handled)
    {
        _shiftTapEligible = false;

        string? flushedText = null;
        if (_compositionKind == CompositionKind.SnippetCommand)
        {
            flushedText = "/" + _snippetQuery;
            ClearCompositionState();
            _punctuationMapper.NotifyCommittedText(flushedText);
        }
        else if (LanguageMode == InputLanguageMode.Chinese && IsComposing)
        {
            flushedText = _pendingCommittedText + _rawPinyin;
            ClearCompositionState();
            _punctuationMapper.NotifyCommittedText(flushedText);
        }
        else
        {
            _punctuationMapper.NotifyDigitOrAsciiChar('\0');
        }

        LanguageMode = LanguageMode == InputLanguageMode.Chinese
            ? InputLanguageMode.English
            : InputLanguageMode.Chinese;

        return BuildIdleResult(handled: handled, commitText: flushedText, stateFlagsChanged: true);
    }

    private InputResult HandleChineseIdleKey(ImeKeyEvent keyEvent)
    {
        // Letters A..Z
        if (keyEvent.Key is >= ImeKey.A and <= ImeKey.Z)
        {
            var letterLower = (char)('a' + (keyEvent.Key - ImeKey.A));
            if (keyEvent.CapsLockOn || keyEvent.ShiftPressed)
            {
                var passChar = keyEvent.Character ?? char.ToUpperInvariant(letterLower);
                _punctuationMapper.NotifyDigitOrAsciiChar(passChar);
                return PassThrough();
            }

            _compositionKind = CompositionKind.Pinyin;
            _rawPinyin = letterLower.ToString();
            RecomputeCandidates(resetNavigation: true);
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // Inline '/' snippet command trigger (checked before general punctuation)
        if (CanTriggerSnippetMode(keyEvent))
        {
            return EnterSnippetCommandMode();
        }

        // Printable characters (digits, punctuation, symbols)
        var resolvedChar = ResolveCharacter(keyEvent);
        if (resolvedChar is char ch)
        {
            if (ch is >= '0' and <= '9')
            {
                _punctuationMapper.NotifyDigitOrAsciiChar(ch);
                return PassThrough();
            }

            var mapped = _punctuationMapper.TryMap(ch, _settings.ChinesePunctuation, isComposing: false);
            if (mapped is not null)
            {
                // Numeric decimal/thousands separator ('.' or ',' right after a digit) passes through as ASCII.
                if (mapped.Length == 1 && mapped[0] == ch)
                {
                    return PassThrough();
                }

                return BuildIdleResult(handled: true, commitText: mapped, stateFlagsChanged: false);
            }

            _punctuationMapper.NotifyDigitOrAsciiChar(ch);
            return PassThrough();
        }

        // Navigation/control keys while idle clear digit context without resetting smart quote pairing.
        _punctuationMapper.NotifyDigitOrAsciiChar('\0');
        return PassThrough();
    }

    private InputResult HandleChineseComposingKey(ImeKeyEvent keyEvent)
    {
        // 1. Lowercase letters a..z (no Shift) extend RawPinyin
        if (keyEvent.Key is >= ImeKey.A and <= ImeKey.Z && !keyEvent.ShiftPressed)
        {
            var letterLower = (char)('a' + (keyEvent.Key - ImeKey.A));
            if (_rawPinyin.Length < SyllableSegmenter.MaxInputLength)
            {
                _rawPinyin += letterLower;
                RecomputeCandidates(resetNavigation: true);
            }

            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 2. Explicit syllable separator apostrophe (not Shift+Apostrophe which is '"')
        var resolvedChar = ResolveCharacter(keyEvent);
        if (resolvedChar == '\'' && !keyEvent.ShiftPressed)
        {
            if (_rawPinyin.Length < SyllableSegmenter.MaxInputLength)
            {
                _rawPinyin += '\'';
                RecomputeCandidates(resetNavigation: true);
            }

            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 2b. Semicolon final ('ing') in Microsoft Shuangpin
        if (resolvedChar == ';' && !keyEvent.ShiftPressed && ShuangpinDecoder.AllowsSemicolonKey(_settings.Scheme))
        {
            if (_rawPinyin.Length < SyllableSegmenter.MaxInputLength)
            {
                _rawPinyin += ';';
                RecomputeCandidates(resetNavigation: true);
            }

            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 3. Space selects highlighted candidate (or commits raw Latin if zero candidates exist)
        if (keyEvent.Key == ImeKey.Space)
        {
            if (_allCandidates.Count == 0)
            {
                return CommitRawLatin();
            }

            return SelectCandidateOnPage(_selectedIndexOnPage);
        }

        // 4. Digits 1..9 without Shift select candidate on active page
        if (!keyEvent.ShiftPressed && keyEvent.Key is >= ImeKey.D1 and <= ImeKey.D9)
        {
            var digit = (keyEvent.Key - ImeKey.D1) + 1;
            var indexOnPage = digit - 1;
            var pageCandidates = GetCurrentPageCandidates();
            if (digit <= _settings.PageSize && indexOnPage < pageCandidates.Count)
            {
                return SelectCandidateOnPage(indexOnPage);
            }

            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        if (!keyEvent.ShiftPressed && keyEvent.Key == ImeKey.D0)
        {
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 5. Arrow navigation (supports both vertical Up/Down and horizontal Left/Right with page wrap)
        if (keyEvent.Key is ImeKey.Down or ImeKey.Right)
        {
            MoveSelection(+1);
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        if (keyEvent.Key is ImeKey.Up or ImeKey.Left)
        {
            MoveSelection(-1);
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 6. Pagination (= / PageDown, - / PageUp; Shift+Minus is '_' auto-commit punctuation!)
        if ((!keyEvent.ShiftPressed && keyEvent.Key == ImeKey.Equals) || keyEvent.Key == ImeKey.PageDown)
        {
            return NextPage();
        }

        if ((!keyEvent.ShiftPressed && keyEvent.Key == ImeKey.Minus) || keyEvent.Key == ImeKey.PageUp)
        {
            return PreviousPage();
        }

        // 7. Enter commits raw Latin without learning
        if (keyEvent.Key == ImeKey.Enter)
        {
            return CommitRawLatin();
        }

        // 8. Escape cancels composition
        if (keyEvent.Key == ImeKey.Escape)
        {
            return CancelComposition();
        }

        // 9. Backspace: undo partial commit or delete last character from RawPinyin
        if (keyEvent.Key == ImeKey.Backspace)
        {
            return HandleComposingBackspace();
        }

        // 10. Auto-commit punctuation commits highlighted candidate + mapped punctuation
        if (resolvedChar is char punctChar && _punctuationMapper.IsComposingAutoCommitPunctuation(punctChar))
        {
            return HandleAutoCommitPunctuation(punctChar);
        }

        // Unmapped non-printable keys (e.g., function/media keys) pass through cleanly
        if (keyEvent.Key == ImeKey.Other && keyEvent.Character is null)
        {
            return PassThrough();
        }

        // Other printable keys during composition are absorbed cleanly without corrupting target text
        return BuildComposingResult(handled: true, stateFlagsChanged: false);
    }

    private InputResult HandleComposingBackspace()
    {
        // If user has a partial commit on the stack and hasn't typed additional letters beyond
        // the remaining suffix from that commit (or RawPinyin became empty), undo the partial commit step.
        if (_partialStack.Count > 0 && _rawPinyin.Length <= _partialStack.Peek().RemainingRawLengthAtCommit)
        {
            var step = _partialStack.Pop();
            _rawPinyin = step.ConsumedRawPrefix + _rawPinyin;
            RebuildPendingCommittedTextFromStack();
            RecomputeCandidates(resetNavigation: true);
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        if (_rawPinyin.Length > 0)
        {
            _rawPinyin = _rawPinyin[..^1];
            if (_rawPinyin.Length == 0)
            {
                if (_partialStack.Count > 0)
                {
                    var step = _partialStack.Pop();
                    _rawPinyin = step.ConsumedRawPrefix;
                    RebuildPendingCommittedTextFromStack();
                    RecomputeCandidates(resetNavigation: true);
                    return BuildComposingResult(handled: true, stateFlagsChanged: false);
                }

                ClearCompositionState();
                return BuildIdleResult(handled: true, commitText: null, stateFlagsChanged: false);
            }

            RecomputeCandidates(resetNavigation: true);
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        ClearCompositionState();
        return BuildIdleResult(handled: true, commitText: null, stateFlagsChanged: false);
    }

    private InputResult HandleAutoCommitPunctuation(char punctChar)
    {
        var mappedPunct = _punctuationMapper.TryMap(punctChar, _settings.ChinesePunctuation, isComposing: true)
            ?? punctChar.ToString();

        var pageCandidates = GetCurrentPageCandidates();
        string finalText;
        IReadOnlyList<(string Phrase, string PinyinPlain)>? learnedItems = null;
        var committedFirstCandidate = false;

        if (_selectedIndexOnPage >= 0 && _selectedIndexOnPage < pageCandidates.Count)
        {
            var selected = pageCandidates[_selectedIndexOnPage];
            finalText = _pendingCommittedText + selected.DisplayText + mappedPunct;
            learnedItems = BuildLearnedItems(selected);
            committedFirstCandidate = _currentPage == 0 && _selectedIndexOnPage == 0;
        }
        else
        {
            finalText = _pendingCommittedText + _rawPinyin + mappedPunct;
        }

        ClearCompositionState();
        _punctuationMapper.NotifyCommittedText(finalText);
        return BuildIdleResult(
            handled: true,
            commitText: finalText,
            stateFlagsChanged: false,
            learnedItems: learnedItems,
            committedFirstCandidate: committedFirstCandidate);
    }

    private InputResult CommitRawLatin()
    {
        var committed = _pendingCommittedText + _rawPinyin;
        ClearCompositionState();
        _punctuationMapper.NotifyCommittedText(committed);
        return BuildIdleResult(handled: true, commitText: committed, stateFlagsChanged: false, learnedItems: null);
    }

    private void MoveSelection(int delta)
    {
        if (_allCandidates.Count == 0)
        {
            _currentPage = 0;
            _selectedIndexOnPage = 0;
            return;
        }

        var pageSize = GetEffectivePageSize();
        var currentGlobal = _currentPage * pageSize + _selectedIndexOnPage;
        var nextGlobal = ((currentGlobal + delta) % _allCandidates.Count + _allCandidates.Count) % _allCandidates.Count;
        _currentPage = nextGlobal / pageSize;
        _selectedIndexOnPage = nextGlobal % pageSize;
    }

    private IReadOnlyList<(string Phrase, string PinyinPlain)>? BuildLearnedItems(Candidate finalCandidate)
    {
        if (!_settings.EnableLearning)
        {
            return null;
        }

        var items = new List<(string Phrase, string PinyinPlain)>(_partialStack.Count + 2);
        var finalIsCustomWord = finalCandidate.Kind == MatchKind.CustomWord;
        var finalCanLearn = !finalIsCustomWord
            && !string.IsNullOrWhiteSpace(finalCandidate.SimplifiedText)
            && !string.IsNullOrWhiteSpace(finalCandidate.PinyinPlain)
            && (finalCandidate.Kind != MatchKind.ViterbiSentence
                || CountRunes(finalCandidate.SimplifiedText) <= MaxLearnedAssembledPhraseRunes);

        if (_partialStack.Count > 0)
        {
            // Stack iterates LIFO; reverse into chronological order.
            var chronological = _partialStack.ToArray();
            Array.Reverse(chronological);

            var fullSimpBuilder = new StringBuilder();
            var fullPinyinParts = new List<string>(chronological.Length + 1);
            var anyCustomWord = finalIsCustomWord;

            for (var i = 0; i < chronological.Length; i++)
            {
                var step = chronological[i];
                if (step.IsCustomWord)
                {
                    anyCustomWord = true;
                }
                else if (!string.IsNullOrWhiteSpace(step.SimplifiedText) && !string.IsNullOrWhiteSpace(step.PinyinPlain))
                {
                    items.Add((step.SimplifiedText, step.PinyinPlain));
                }

                fullSimpBuilder.Append(step.SimplifiedText);
                if (!string.IsNullOrWhiteSpace(step.PinyinPlain))
                {
                    fullPinyinParts.Add(step.PinyinPlain);
                }
            }

            if (finalCanLearn)
            {
                items.Add((finalCandidate.SimplifiedText, finalCandidate.PinyinPlain));
            }

            fullSimpBuilder.Append(finalCandidate.SimplifiedText);
            if (!string.IsNullOrWhiteSpace(finalCandidate.PinyinPlain))
            {
                fullPinyinParts.Add(finalCandidate.PinyinPlain);
            }

            var assembledSimplified = fullSimpBuilder.ToString();
            var assembledPinyin = string.Join(' ', fullPinyinParts);
            if (!anyCustomWord
                && !string.IsNullOrWhiteSpace(assembledSimplified)
                && !string.IsNullOrWhiteSpace(assembledPinyin)
                && CountRunes(assembledSimplified) <= MaxLearnedAssembledPhraseRunes)
            {
                items.Add((assembledSimplified, assembledPinyin));
            }
        }
        else if (finalCanLearn)
        {
            items.Add((finalCandidate.SimplifiedText, finalCandidate.PinyinPlain));
        }

        return items.Count > 0 ? items : null;
    }

    private bool CanTriggerSnippetMode(ImeKeyEvent keyEvent)
        => keyEvent.IsKeyDown
            && keyEvent.Key == ImeKey.Slash
            && !keyEvent.ShiftPressed
            && !keyEvent.CtrlPressed
            && !keyEvent.AltPressed
            && !keyEvent.WinPressed
            && _snippetStore is not null
            && (LanguageMode == InputLanguageMode.Chinese || _settings.SnippetsInEnglishMode)
            && !_punctuationMapper.IsSlashAsciiContext
            && !_punctuationMapper.LastWasDigit;

    private InputResult EnterSnippetCommandMode()
    {
        ClearCompositionState();
        _compositionKind = CompositionKind.SnippetCommand;
        _snippetQuery = string.Empty;
        RecomputeSnippetCandidates(resetNavigation: true);
        return BuildComposingResult(handled: true, stateFlagsChanged: false);
    }

    private InputResult HandleSnippetComposingKey(ImeKeyEvent keyEvent)
    {
        // 1. Literal "//" escape when query is empty
        if (keyEvent.Key == ImeKey.Slash && !keyEvent.ShiftPressed)
        {
            if (_snippetQuery.Length == 0)
            {
                ClearCompositionState();
                _punctuationMapper.NotifyCommittedText("//");
                return BuildIdleResult(handled: true, commitText: "//", stateFlagsChanged: false);
            }

            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 2. Space: literal "/ " when query is empty; otherwise commit highlighted candidate or raw query
        if (keyEvent.Key == ImeKey.Space)
        {
            if (_snippetQuery.Length == 0)
            {
                ClearCompositionState();
                _punctuationMapper.NotifyCommittedText("/ ");
                return BuildIdleResult(handled: true, commitText: "/ ", stateFlagsChanged: false);
            }

            if (_allCandidates.Count > 0)
            {
                return SelectSnippetOnPage(_selectedIndexOnPage);
            }

            return CommitRawSnippetCommand();
        }

        // 3. Digits 1..9 without Shift: select candidate on page when in range, else append to query
        if (!keyEvent.ShiftPressed && keyEvent.Key is >= ImeKey.D1 and <= ImeKey.D9)
        {
            var digit = (keyEvent.Key - ImeKey.D1) + 1;
            var indexOnPage = digit - 1;
            var pageCandidates = GetCurrentPageCandidates();
            if (digit <= GetEffectivePageSize() && indexOnPage < pageCandidates.Count)
            {
                return SelectSnippetOnPage(indexOnPage);
            }

            AppendSnippetQueryChar((char)('0' + digit));
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 4. Lowercase a..z without Shift
        if (!keyEvent.ShiftPressed && keyEvent.Key is >= ImeKey.A and <= ImeKey.Z)
        {
            AppendSnippetQueryChar((char)('a' + (keyEvent.Key - ImeKey.A)));
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 5. Digit '0' without Shift
        if (!keyEvent.ShiftPressed && keyEvent.Key == ImeKey.D0)
        {
            AppendSnippetQueryChar('0');
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 6. Hyphen '-' without Shift
        if (!keyEvent.ShiftPressed && keyEvent.Key == ImeKey.Minus)
        {
            AppendSnippetQueryChar('-');
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 7. Underscore '_' (Shift+Minus or resolved '_')
        var resolvedChar = ResolveCharacter(keyEvent);
        if ((keyEvent.ShiftPressed && keyEvent.Key == ImeKey.Minus) || resolvedChar == '_')
        {
            AppendSnippetQueryChar('_');
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 8. Enter commits raw "/query" without expanding or recording usage
        if (keyEvent.Key == ImeKey.Enter)
        {
            return CommitRawSnippetCommand();
        }

        // 9. Escape cancels snippet command mode
        if (keyEvent.Key == ImeKey.Escape)
        {
            return CancelComposition();
        }

        // 10. Backspace deletes last query char, or cancels when query is empty
        if (keyEvent.Key == ImeKey.Backspace)
        {
            if (_snippetQuery.Length > 0)
            {
                _snippetQuery = _snippetQuery[..^1];
                RecomputeSnippetCandidates(resetNavigation: true);
                return BuildComposingResult(handled: true, stateFlagsChanged: false);
            }

            return CancelComposition();
        }

        // 11. Arrow navigation
        if (keyEvent.Key is ImeKey.Up or ImeKey.Left)
        {
            MoveSelection(-1);
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        if (keyEvent.Key is ImeKey.Down or ImeKey.Right)
        {
            MoveSelection(+1);
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        // 12. Pagination
        if (keyEvent.Key == ImeKey.PageUp)
        {
            return PreviousPage();
        }

        if (keyEvent.Key == ImeKey.PageDown)
        {
            return NextPage();
        }

        // 13. Unmapped non-printable keys pass through cleanly
        if (keyEvent.Key == ImeKey.Other && keyEvent.Character is null)
        {
            return PassThrough();
        }

        // 14. Other printable keys while in SnippetCommand are absorbed cleanly
        return BuildComposingResult(handled: true, stateFlagsChanged: false);
    }

    private InputResult SelectSnippetOnPage(int indexOnPage)
    {
        var pageCandidates = GetCurrentPageCandidates();
        if (indexOnPage < 0 || indexOnPage >= pageCandidates.Count)
        {
            return BuildComposingResult(handled: true, stateFlagsChanged: false);
        }

        var candidate = pageCandidates[indexOnPage];
        var entry = _snippetStore?.GetById(candidate.SimplifiedText);
        if (entry is null)
        {
            return CommitRawSnippetCommand();
        }

        var expanded = SnippetExpander.Expand(
            entry.Content,
            _clock(),
            _settings.ScriptMode,
            _candidateEngine.ScriptConverter,
            _clipboardTextProvider);

        ClearCompositionState();
        _punctuationMapper.NotifyCommittedText(expanded.Text);
        return BuildIdleResult(
            handled: true,
            commitText: expanded.Text,
            stateFlagsChanged: false,
            learnedItems: null,
            cursorLeftSteps: expanded.CursorLeftSteps,
            usedSnippetId: entry.Id);
    }

    private InputResult CommitRawSnippetCommand()
    {
        var committed = "/" + _snippetQuery;
        ClearCompositionState();
        _punctuationMapper.NotifyCommittedText(committed);
        return BuildIdleResult(
            handled: true,
            commitText: committed,
            stateFlagsChanged: false,
            learnedItems: null,
            cursorLeftSteps: 0,
            usedSnippetId: null);
    }

    private void AppendSnippetQueryChar(char ch)
    {
        if (_snippetQuery.Length < SnippetEntry.MaxTriggerLength)
        {
            _snippetQuery += ch;
            RecomputeSnippetCandidates(resetNavigation: true);
        }
    }

    private void RecomputeSnippetCandidates(bool resetNavigation)
    {
        _bestPath = null;
        var entries = _snippetStore is null
            ? Array.Empty<SnippetEntry>()
            : _snippetStore.SearchForCommand(_snippetQuery);

        if (entries.Count == 0)
        {
            _allCandidates = Array.Empty<Candidate>();
            _currentPage = 0;
            _selectedIndexOnPage = 0;
            return;
        }

        var mapped = new Candidate[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var preview = SnippetExpander.BuildSingleLineSnippetPreview(entry.Content);
            var displayText = _candidateEngine.ConvertScript(preview, _settings.ScriptMode);

            mapped[i] = new Candidate(
                SimplifiedText: entry.Id,
                DisplayText: displayText,
                PinyinPlain: entry.Trigger,
                PinyinTone: "/" + entry.Trigger,
                HanViet: entry.Category,
                MeaningVi: entry.Title,
                ConsumedSyllables: 1,
                Score: 1000.0 - i,
                Kind: MatchKind.Utility);
        }

        _allCandidates = mapped;

        if (resetNavigation)
        {
            _currentPage = 0;
            _selectedIndexOnPage = 0;
            return;
        }

        var totalPages = GetTotalPages();
        _currentPage = Math.Clamp(_currentPage, 0, totalPages - 1);
        var pageCount = GetCurrentPageCandidates().Count;
        _selectedIndexOnPage = pageCount > 0 ? Math.Clamp(_selectedIndexOnPage, 0, pageCount - 1) : 0;
    }

    private void RecomputeCandidates(bool resetNavigation)
    {
        if (_rawPinyin.Length == 0)
        {
            _bestPath = null;
            _allCandidates = Array.Empty<Candidate>();
            _currentPage = 0;
            _selectedIndexOnPage = 0;
            return;
        }

        (_bestPath, _allCandidates) = _candidateEngine.GenerateCandidates(_rawPinyin, _settings);

        if (resetNavigation || _allCandidates.Count == 0)
        {
            _currentPage = 0;
            _selectedIndexOnPage = 0;
            return;
        }

        var totalPages = GetTotalPages();
        _currentPage = Math.Clamp(_currentPage, 0, totalPages - 1);
        var pageCount = GetCurrentPageCandidates().Count;
        _selectedIndexOnPage = pageCount > 0 ? Math.Clamp(_selectedIndexOnPage, 0, pageCount - 1) : 0;
    }

    private void RebuildPendingCommittedTextFromStack()
    {
        if (_partialStack.Count == 0)
        {
            _pendingCommittedText = string.Empty;
            return;
        }

        var chronological = _partialStack.ToArray();
        Array.Reverse(chronological);

        var sb = new StringBuilder();
        for (var i = 0; i < chronological.Length; i++)
        {
            sb.Append(chronological[i].DisplayText);
        }

        _pendingCommittedText = sb.ToString();
    }

    private void RebuildPendingCommittedTextForScript()
    {
        if (_partialStack.Count == 0)
        {
            _pendingCommittedText = string.Empty;
            return;
        }

        var chronological = _partialStack.ToArray();
        Array.Reverse(chronological);
        _partialStack.Clear();

        var sb = new StringBuilder();
        for (var i = 0; i < chronological.Length; i++)
        {
            var step = chronological[i];
            var converted = _candidateEngine.ConvertScript(step.SimplifiedText, _settings.ScriptMode);
            _partialStack.Push(step with { DisplayText = converted });
            sb.Append(converted);
        }

        _pendingCommittedText = sb.ToString();
    }

    private void ClearCompositionState()
    {
        _compositionKind = CompositionKind.None;
        _rawPinyin = string.Empty;
        _snippetQuery = string.Empty;
        _pendingCommittedText = string.Empty;
        _partialStack.Clear();
        _bestPath = null;
        _allCandidates = Array.Empty<Candidate>();
        _currentPage = 0;
        _selectedIndexOnPage = 0;
    }

    private int GetEffectivePageSize()
        => Math.Clamp(_settings.PageSize, UserSettings.MinPageSize, UserSettings.MaxPageSize);

    private int GetTotalPages()
    {
        if (_allCandidates.Count == 0)
        {
            return 0;
        }

        var pageSize = GetEffectivePageSize();
        return (_allCandidates.Count + pageSize - 1) / pageSize;
    }

    private IReadOnlyList<Candidate> GetCurrentPageCandidates()
    {
        if (_allCandidates.Count == 0)
        {
            return Array.Empty<Candidate>();
        }

        var pageSize = GetEffectivePageSize();
        var start = _currentPage * pageSize;
        if (start >= _allCandidates.Count)
        {
            return Array.Empty<Candidate>();
        }

        var count = Math.Min(pageSize, _allCandidates.Count - start);
        var slice = new Candidate[count];
        for (var i = 0; i < count; i++)
        {
            slice[i] = _allCandidates[start + i];
        }

        return slice;
    }

    private InputResult PassThrough()
        => IsComposing
            ? BuildComposingResult(handled: false, stateFlagsChanged: false)
            : InputResult.PassThrough(LanguageMode, _settings.ScriptMode, _settings.DisplayMode, _settings.ChinesePunctuation);

    private InputResult BuildIdleResult(
        bool handled,
        string? commitText,
        bool stateFlagsChanged,
        IReadOnlyList<(string Phrase, string PinyinPlain)>? learnedItems = null,
        int cursorLeftSteps = 0,
        string? usedSnippetId = null,
        bool committedFirstCandidate = false)
        => new(
            Handled: handled,
            CommitText: commitText,
            ShowPopup: false,
            CompositionDisplay: string.Empty,
            PendingCommittedText: string.Empty,
            PageCandidates: Array.Empty<Candidate>(),
            SelectedIndexOnPage: 0,
            CurrentPage: 0,
            TotalPages: 0,
            StateFlagsChanged: stateFlagsChanged,
            LanguageMode: LanguageMode,
            ScriptMode: _settings.ScriptMode,
            DisplayMode: _settings.DisplayMode,
            ChinesePunctuation: _settings.ChinesePunctuation,
            LearnedItems: learnedItems,
            CursorLeftSteps: cursorLeftSteps,
            UsedSnippetId: usedSnippetId,
            CommittedFirstCandidate: committedFirstCandidate);

    private InputResult BuildComposingResult(bool handled, bool stateFlagsChanged)
    {
        var pageCandidates = GetCurrentPageCandidates();
        var totalPages = GetTotalPages();
        var selectedIndex = pageCandidates.Count > 0
            ? Math.Clamp(_selectedIndexOnPage, 0, pageCandidates.Count - 1)
            : 0;
        var compositionDisplay = _compositionKind == CompositionKind.SnippetCommand
            ? "/" + _snippetQuery
            : _candidateEngine.Segmenter.FormatForDisplay(_rawPinyin, _bestPath);

        return new InputResult(
            Handled: handled,
            CommitText: null,
            ShowPopup: true,
            CompositionDisplay: compositionDisplay,
            PendingCommittedText: _pendingCommittedText,
            PageCandidates: pageCandidates,
            SelectedIndexOnPage: selectedIndex,
            CurrentPage: _currentPage,
            TotalPages: totalPages,
            StateFlagsChanged: stateFlagsChanged,
            LanguageMode: LanguageMode,
            ScriptMode: _settings.ScriptMode,
            DisplayMode: _settings.DisplayMode,
            ChinesePunctuation: _settings.ChinesePunctuation,
            LearnedItems: null);
    }

    private static char? ResolveCharacter(ImeKeyEvent keyEvent)
    {
        if (keyEvent.Character is char ch)
        {
            return ch;
        }

        if (keyEvent.Key is >= ImeKey.A and <= ImeKey.Z)
        {
            var baseChar = (char)('a' + (keyEvent.Key - ImeKey.A));
            return (keyEvent.ShiftPressed ^ keyEvent.CapsLockOn)
                ? char.ToUpperInvariant(baseChar)
                : baseChar;
        }

        return keyEvent.Key switch
        {
            ImeKey.D0 => keyEvent.ShiftPressed ? ')' : '0',
            ImeKey.D1 => keyEvent.ShiftPressed ? '!' : '1',
            ImeKey.D2 => keyEvent.ShiftPressed ? '@' : '2',
            ImeKey.D3 => keyEvent.ShiftPressed ? '#' : '3',
            ImeKey.D4 => keyEvent.ShiftPressed ? '$' : '4',
            ImeKey.D5 => keyEvent.ShiftPressed ? '%' : '5',
            ImeKey.D6 => keyEvent.ShiftPressed ? '^' : '6',
            ImeKey.D7 => keyEvent.ShiftPressed ? '&' : '7',
            ImeKey.D8 => keyEvent.ShiftPressed ? '*' : '8',
            ImeKey.D9 => keyEvent.ShiftPressed ? '(' : '9',
            ImeKey.Comma => keyEvent.ShiftPressed ? '<' : ',',
            ImeKey.Period => keyEvent.ShiftPressed ? '>' : '.',
            ImeKey.Slash => keyEvent.ShiftPressed ? '?' : '/',
            ImeKey.Semicolon => keyEvent.ShiftPressed ? ':' : ';',
            ImeKey.Apostrophe => keyEvent.ShiftPressed ? '"' : '\'',
            ImeKey.OpenBracket => keyEvent.ShiftPressed ? '{' : '[',
            ImeKey.CloseBracket => keyEvent.ShiftPressed ? '}' : ']',
            ImeKey.Backslash => keyEvent.ShiftPressed ? '|' : '\\',
            ImeKey.Minus => keyEvent.ShiftPressed ? '_' : '-',
            ImeKey.Equals => keyEvent.ShiftPressed ? '+' : '=',
            _ => null
        };
    }

    private static int CountRunes(string text)
    {
        var count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    private sealed record PartialCommitStep(
        string DisplayText,
        string SimplifiedText,
        string ConsumedRawPrefix,
        string PinyinPlain,
        int RemainingRawLengthAtCommit,
        bool IsCustomWord);
}

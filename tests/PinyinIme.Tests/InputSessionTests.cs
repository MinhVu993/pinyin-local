using PinyinIme.Core.Engine;
using PinyinIme.Core.Models;
using PinyinIme.Core.Pinyin;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class InputSessionTests : IClassFixture<TestDictionaryFixture>, IDisposable
{
    private readonly string _tempDir;
    private readonly DictionaryRepository _dictionary;
    private readonly UserLexiconStore _userLexicon;
    private readonly ScriptConverter _scriptConverter;
    private readonly CandidateEngine _engine;
    private readonly PunctuationMapper _punctuationMapper;
    private readonly InputSession _session;

    private long _clockMs = 1_000L;

    public InputSessionTests(TestDictionaryFixture fixture)
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_session_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _dictionary = new DictionaryRepository(fixture.DbPath);
        _userLexicon = new UserLexiconStore(Path.Combine(_tempDir, "user_data.db"));
        _scriptConverter = new ScriptConverter();
        _engine = new CandidateEngine(_dictionary, _userLexicon, _scriptConverter, new SyllableSegmenter());
        _punctuationMapper = new PunctuationMapper();
        _session = new InputSession(_engine, _punctuationMapper, new UserSettings(), InputLanguageMode.Chinese);
    }

    public void Dispose()
    {
        _userLexicon.Dispose();
        _dictionary.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private ImeKeyEvent KeyDown(
        ImeKey key,
        char? ch = null,
        bool shift = false,
        bool ctrl = false,
        bool alt = false,
        bool win = false,
        bool caps = false,
        long? timestampMs = null)
    {
        var ts = timestampMs ?? (_clockMs += 50);
        return new ImeKeyEvent(key, ch, IsKeyDown: true, shift, ctrl, alt, win, caps, ts);
    }

    private ImeKeyEvent KeyUp(
        ImeKey key,
        char? ch = null,
        bool shift = false,
        bool ctrl = false,
        bool alt = false,
        bool win = false,
        bool caps = false,
        long? timestampMs = null)
    {
        var ts = timestampMs ?? (_clockMs += 50);
        return new ImeKeyEvent(key, ch, IsKeyDown: false, shift, ctrl, alt, win, caps, ts);
    }

    private InputResult TypeLetters(string letters, InputSession? target = null)
    {
        var s = target ?? _session;
        InputResult? last = null;
        foreach (var ch in letters)
        {
            if (ch == '\'')
            {
                last = s.HandleKey(KeyDown(ImeKey.Apostrophe, '\''));
                s.HandleKey(KeyUp(ImeKey.Apostrophe, '\''));
            }
            else
            {
                var key = (ImeKey)((int)ImeKey.A + (char.ToLowerInvariant(ch) - 'a'));
                last = s.HandleKey(KeyDown(key, ch));
                s.HandleKey(KeyUp(key, ch));
            }
        }

        return last ?? throw new InvalidOperationException("Letters cannot be empty.");
    }

    [Fact]
    public void TypeNihaoAndSpace_CommitsNiHaoAndEmitsLearningItem()
    {
        var typingResult = TypeLetters("nihao");

        Assert.True(typingResult.Handled);
        Assert.True(typingResult.ShowPopup);
        Assert.True(_session.IsComposing);
        Assert.Equal("nihao", _session.RawPinyin);
        Assert.Equal("ni'hao", typingResult.CompositionDisplay);
        Assert.NotEmpty(typingResult.PageCandidates);
        Assert.Equal("你好", typingResult.PageCandidates[0].DisplayText);

        var commitResult = _session.HandleKey(KeyDown(ImeKey.Space, ' '));

        Assert.True(commitResult.Handled);
        Assert.Equal("你好", commitResult.CommitText);
        Assert.False(commitResult.ShowPopup);
        Assert.False(_session.IsComposing);
        Assert.Equal(string.Empty, _session.RawPinyin);
        Assert.NotNull(commitResult.LearnedItems);
        Assert.Contains(("你好", "ni hao"), commitResult.LearnedItems);
    }

    [Fact]
    public void TypeNihaoAndDigit2_SelectsSecondCandidate()
    {
        TypeLetters("nihao");

        var result = _session.HandleKey(KeyDown(ImeKey.D2, '2'));

        Assert.True(result.Handled);
        Assert.Equal("拟好", result.CommitText);
        Assert.False(result.ShowPopup);
        Assert.False(_session.IsComposing);
        Assert.NotNull(result.LearnedItems);
        Assert.Contains(("拟好", "ni hao"), result.LearnedItems);
    }

    [Fact]
    public void TypeNihaoAndDigitOutOfPageSize_ConsumesWithoutCommitting()
    {
        TypeLetters("nihao");

        // Default PageSize is 5; pressing '9' must not commit or crash
        var result = _session.HandleKey(KeyDown(ImeKey.D9, '9'));

        Assert.True(result.Handled);
        Assert.Null(result.CommitText);
        Assert.True(result.ShowPopup);
        Assert.True(_session.IsComposing);
    }

    [Fact]
    public void TypeNihaoAndEnter_CommitsRawLatinWithoutLearning()
    {
        TypeLetters("nihao");

        var result = _session.HandleKey(KeyDown(ImeKey.Enter, '\r'));

        Assert.True(result.Handled);
        Assert.Equal("nihao", result.CommitText);
        Assert.False(result.ShowPopup);
        Assert.False(_session.IsComposing);
        Assert.Null(result.LearnedItems);
    }

    [Fact]
    public void TypeNihaoAndEscape_CancelsCompositionAndHidesPopup()
    {
        TypeLetters("nihao");

        var result = _session.HandleKey(KeyDown(ImeKey.Escape));

        Assert.True(result.Handled);
        Assert.Null(result.CommitText);
        Assert.False(result.ShowPopup);
        Assert.False(_session.IsComposing);
        Assert.Equal(string.Empty, _session.RawPinyin);
        Assert.Equal(string.Empty, _session.PendingCommittedText);
    }

    [Fact]
    public void TypeNihaoAndPunctuation_AutoCommitsHighlightedCandidateWithMappedChinesePunctuation()
    {
        TypeLetters("nihao");

        var commaResult = _session.HandleKey(KeyDown(ImeKey.Comma, ','));
        Assert.True(commaResult.Handled);
        Assert.Equal("你好，", commaResult.CommitText);
        Assert.False(commaResult.ShowPopup);
        Assert.False(_session.IsComposing);
        Assert.NotNull(commaResult.LearnedItems);
        Assert.Contains(("你好", "ni hao"), commaResult.LearnedItems);

        // Shift+1 ('!') while composing should also auto-commit with full-width '！'
        TypeLetters("nihao");
        var bangResult = _session.HandleKey(KeyDown(ImeKey.D1, '!', shift: true));
        Assert.True(bangResult.Handled);
        Assert.Equal("你好！", bangResult.CommitText);
        Assert.False(bangResult.ShowPopup);

        // With ChinesePunctuation disabled, auto-commits with ASCII ','
        _session.ToggleChinesePunctuation();
        TypeLetters("nihao");
        var asciiCommaResult = _session.HandleKey(KeyDown(ImeKey.Comma, ','));
        Assert.True(asciiCommaResult.Handled);
        Assert.Equal("你好,", asciiCommaResult.CommitText);
    }

    [Fact]
    public void PartialCommitFlow_SelectPartial_BackspaceUndoesPartial_ThenCompletesSentenceWithLearningItems()
    {
        var typed = TypeLetters("woxiangqubeijing");
        Assert.True(typed.ShowPopup);
        Assert.Equal("我想去北京", typed.PageCandidates[0].DisplayText);

        var woXiangIdx = -1;
        for (var i = 0; i < typed.PageCandidates.Count; i++)
        {
            if (typed.PageCandidates[i].DisplayText == "我想")
            {
                woXiangIdx = i;
                break;
            }
        }
        Assert.True(woXiangIdx >= 0, "Expected partial prefix candidate '我想' on page 1.");

        // 1. Select partial candidate "我想"
        var partialResult = _session.SelectCandidateOnPage(woXiangIdx);
        Assert.True(partialResult.Handled);
        Assert.Null(partialResult.CommitText);
        Assert.True(partialResult.ShowPopup);
        Assert.Equal("我想", _session.PendingCommittedText);
        Assert.Equal("我想", partialResult.PendingCommittedText);
        Assert.Equal("qubeijing", _session.RawPinyin);
        Assert.Equal("qu'bei'jing", partialResult.CompositionDisplay);

        // 2. Backspace immediately undoes the partial commit back to "woxiangqubeijing"
        var undoResult = _session.HandleKey(KeyDown(ImeKey.Backspace));
        Assert.True(undoResult.Handled);
        Assert.True(undoResult.ShowPopup);
        Assert.Equal(string.Empty, _session.PendingCommittedText);
        Assert.Equal("woxiangqubeijing", _session.RawPinyin);
        Assert.Equal("wo'xiang'qu'bei'jing", undoResult.CompositionDisplay);

        // 3. Re-select "我想" then select "去北京" to complete the sentence
        var partialAgain = _session.SelectCandidateOnPage(woXiangIdx);
        Assert.Equal("我想", partialAgain.PendingCommittedText);
        Assert.Equal("qubeijing", _session.RawPinyin);
        Assert.Equal("去北京", partialAgain.PageCandidates[0].DisplayText);

        var finalCommit = _session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.True(finalCommit.Handled);
        Assert.Equal("我想去北京", finalCommit.CommitText);
        Assert.False(finalCommit.ShowPopup);
        Assert.False(_session.IsComposing);
        Assert.NotNull(finalCommit.LearnedItems);
        Assert.Contains(("我想", "wo xiang"), finalCommit.LearnedItems);
        Assert.Contains(("去北京", "qu bei jing"), finalCommit.LearnedItems);
        Assert.Contains(("我想去北京", "wo xiang qu bei jing"), finalCommit.LearnedItems);
    }

    [Fact]
    public void Backspace_RemovesCharactersAndHidesPopupWhenEmpty_AndPassesThroughWhenIdle()
    {
        // Idle backspace passes through
        var idleBs = _session.HandleKey(KeyDown(ImeKey.Backspace));
        Assert.False(idleBs.Handled);

        TypeLetters("ni");
        Assert.Equal("ni", _session.RawPinyin);

        var bs1 = _session.HandleKey(KeyDown(ImeKey.Backspace));
        Assert.True(bs1.Handled);
        Assert.True(bs1.ShowPopup);
        Assert.Equal("n", _session.RawPinyin);

        var bs2 = _session.HandleKey(KeyDown(ImeKey.Backspace));
        Assert.True(bs2.Handled);
        Assert.False(bs2.ShowPopup);
        Assert.False(_session.IsComposing);
        Assert.Equal(string.Empty, _session.RawPinyin);
    }

    [Fact]
    public void ShiftTap_Under400Ms_TogglesLanguageModeAndFlushesComposingLatin()
    {
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);

        // Fast Shift tap: CN -> EN
        var down = _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 1_000));
        Assert.False(down.Handled);

        var up = _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 1_150));
        Assert.False(up.Handled); // Never swallow Shift key itself
        Assert.True(up.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.English, up.LanguageMode);
        Assert.Equal(InputLanguageMode.English, _session.LanguageMode);

        // In English mode, letters pass straight through
        var enLetter = _session.HandleKey(KeyDown(ImeKey.A, 'a', timestampMs: 1_250));
        Assert.False(enLetter.Handled);
        Assert.False(_session.IsComposing);

        // Fast Shift tap: EN -> CN
        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 2_000));
        var backToCn = _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 2_120));
        Assert.False(backToCn.Handled);
        Assert.True(backToCn.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);

        // While composing, fast Shift tap switches CN -> EN and flushes raw Latin
        TypeLetters("nihao");
        Assert.True(_session.IsComposing);
        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 5_000));
        var flushToggle = _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 5_180));
        Assert.False(flushToggle.Handled);
        Assert.True(flushToggle.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.English, flushToggle.LanguageMode);
        Assert.Equal("nihao", flushToggle.CommitText);
        Assert.False(flushToggle.ShowPopup);
        Assert.False(_session.IsComposing);
    }

    [Fact]
    public void ShiftPlusA_DoesNotToggleLanguageModeAndPassesUppercaseThrough()
    {
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);

        var sDown = _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 1_000));
        Assert.False(sDown.Handled);

        var aDown = _session.HandleKey(KeyDown(ImeKey.A, 'A', shift: true, timestampMs: 1_050));
        Assert.False(aDown.Handled);
        Assert.False(_session.IsComposing);

        _session.HandleKey(KeyUp(ImeKey.A, 'A', shift: true, timestampMs: 1_100));
        var sUp = _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 1_150));

        Assert.False(sUp.Handled);
        Assert.False(sUp.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);
    }

    [Fact]
    public void SlowShiftHold_AutoRepeat_AndDisabledShiftToggle_DoNotToggleLanguageMode()
    {
        // Hold > 400ms
        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 1_000));
        var slowUp = _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 1_450));
        Assert.False(slowUp.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);

        // OS key auto-repeat while holding Shift must NOT reset initial timestamp
        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 2_000));
        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 2_350));
        var repeatUp = _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 2_450));
        Assert.False(repeatUp.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);

        // ShiftToggleEnabled = false disables Shift tap completely
        var disabledSettings = _session.Settings.Clone();
        disabledSettings.ShiftToggleEnabled = false;
        _session.UpdateSettings(disabledSettings);

        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 3_000));
        var disabledUp = _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 3_100));
        Assert.False(disabledUp.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);
    }

    [Fact]
    public void CapsLockOn_WhenIdleInChineseMode_PassesUppercaseLettersThrough()
    {
        var result = _session.HandleKey(KeyDown(ImeKey.A, 'A', caps: true));

        Assert.False(result.Handled);
        Assert.False(_session.IsComposing);
    }

    [Fact]
    public void GlobalHotkeys_ToggleModesInChineseAndEnglish_AndSystemChordsPassThrough()
    {
        // Ctrl+Shift+F while composing refreshes candidates to Traditional immediately
        TypeLetters("toufa");
        var tradResult = _session.HandleKey(KeyDown(ImeKey.F, 'F', shift: true, ctrl: true));
        Assert.True(tradResult.Handled);
        Assert.True(tradResult.StateFlagsChanged);
        Assert.Equal(ChineseScriptMode.Traditional, tradResult.ScriptMode);
        Assert.True(tradResult.ShowPopup);
        Assert.Equal("頭髮", tradResult.PageCandidates[0].DisplayText);

        // Ctrl+Shift+L toggles Learning -> Compact while composing
        var compactResult = _session.HandleKey(KeyDown(ImeKey.L, 'L', shift: true, ctrl: true));
        Assert.True(compactResult.Handled);
        Assert.True(compactResult.StateFlagsChanged);
        Assert.Equal(CandidateDisplayMode.Compact, compactResult.DisplayMode);
        Assert.True(compactResult.ShowPopup);

        // Ctrl+. toggles ChinesePunctuation
        var punctResult = _session.HandleKey(KeyDown(ImeKey.Period, '.', ctrl: true));
        Assert.True(punctResult.Handled);
        Assert.True(punctResult.StateFlagsChanged);
        Assert.False(punctResult.ChinesePunctuation);
        Assert.True(punctResult.ShowPopup);

        // Ctrl+Space toggles CN -> EN and flushes raw pinyin
        var enResult = _session.HandleKey(KeyDown(ImeKey.Space, ' ', ctrl: true));
        Assert.True(enResult.Handled);
        Assert.True(enResult.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.English, enResult.LanguageMode);
        Assert.Equal("toufa", enResult.CommitText);
        Assert.False(enResult.ShowPopup);
        Assert.False(_session.IsComposing);

        // Hotkeys also work while in English mode
        var cnResult = _session.HandleKey(KeyDown(ImeKey.Space, ' ', ctrl: true));
        Assert.True(cnResult.Handled);
        Assert.True(cnResult.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.Chinese, cnResult.LanguageMode);

        // System chords pass through untouched
        Assert.False(_session.HandleKey(KeyDown(ImeKey.C, 'c', ctrl: true)).Handled);
        Assert.False(_session.HandleKey(KeyDown(ImeKey.Other, alt: true)).Handled);
        Assert.False(_session.HandleKey(KeyDown(ImeKey.D, 'd', win: true)).Handled);
    }

    [Fact]
    public void PaginationAndArrowNavigation_PagesAndWrapsAcrossPagesCleanly()
    {
        // "ni" has 10 single-char entries in TestDictionaryFixture -> 2 pages of 5
        var first = TypeLetters("ni");
        Assert.Equal(2, first.TotalPages);
        Assert.Equal(0, first.CurrentPage);
        Assert.Equal(0, first.SelectedIndexOnPage);
        Assert.Equal(5, first.PageCandidates.Count);

        // '=' moves to page 2
        var page2 = _session.HandleKey(KeyDown(ImeKey.Equals, '='));
        Assert.True(page2.Handled);
        Assert.Equal(1, page2.CurrentPage);
        Assert.Equal(0, page2.SelectedIndexOnPage);
        Assert.NotEqual(first.PageCandidates[0].DisplayText, page2.PageCandidates[0].DisplayText);

        // '-' moves back to page 1
        var backToPage1 = _session.HandleKey(KeyDown(ImeKey.Minus, '-'));
        Assert.Equal(0, backToPage1.CurrentPage);
        Assert.Equal(0, backToPage1.SelectedIndexOnPage);

        // PageDown / PageUp also work
        var pd = _session.HandleKey(KeyDown(ImeKey.PageDown));
        Assert.Equal(1, pd.CurrentPage);
        var pu = _session.HandleKey(KeyDown(ImeKey.PageUp));
        Assert.Equal(0, pu.CurrentPage);

        // Down moves across page boundary cleanly (5 steps from index 0 -> page 1, index 0)
        InputResult nav = pu;
        for (var i = 0; i < 5; i++)
        {
            nav = _session.HandleKey(KeyDown(ImeKey.Down));
        }
        Assert.Equal(1, nav.CurrentPage);
        Assert.Equal(0, nav.SelectedIndexOnPage);

        // Right advances within page 1; Up from page 0 index 0 wraps to last item on last page
        var right = _session.HandleKey(KeyDown(ImeKey.Right));
        Assert.Equal(1, right.CurrentPage);
        Assert.Equal(1, right.SelectedIndexOnPage);

        var left = _session.HandleKey(KeyDown(ImeKey.Left));
        Assert.Equal(1, left.CurrentPage);
        Assert.Equal(0, left.SelectedIndexOnPage);

        // Reset to page 0 index 0 via PreviousPage, then Up wraps to page 1 index 4
        _session.PreviousPage();
        var wrapUp = _session.HandleKey(KeyDown(ImeKey.Up));
        Assert.Equal(1, wrapUp.CurrentPage);
        Assert.Equal(4, wrapUp.SelectedIndexOnPage);

        // Down from last item wraps back to page 0 index 0
        var wrapDown = _session.HandleKey(KeyDown(ImeKey.Down));
        Assert.Equal(0, wrapDown.CurrentPage);
        Assert.Equal(0, wrapDown.SelectedIndexOnPage);
    }

    [Fact]
    public void DecimalRuleAndSmartPunctuation_DigitDotPassesThrough_DigitSlashDotProducesChinesePeriod()
    {
        // 3 -> . passes ASCII '.' through (for decimals like 3.14)
        var d3 = _session.HandleKey(KeyDown(ImeKey.D3, '3'));
        Assert.False(d3.Handled);

        var dotAfterDigit = _session.HandleKey(KeyDown(ImeKey.Period, '.'));
        Assert.False(dotAfterDigit.Handled);
        Assert.Null(dotAfterDigit.CommitText);

        // 3 -> / -> . produces full-width Chinese period "。"
        var d3Again = _session.HandleKey(KeyDown(ImeKey.D3, '3'));
        Assert.False(d3Again.Handled);

        var slash = _session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        Assert.False(slash.Handled);

        var dotAfterSlash = _session.HandleKey(KeyDown(ImeKey.Period, '.'));
        Assert.True(dotAfterSlash.Handled);
        Assert.Equal("。", dotAfterSlash.CommitText);

        // Alternating smart quotes when idle
        var openQuote = _session.HandleKey(KeyDown(ImeKey.Apostrophe, '"', shift: true));
        var closeQuote = _session.HandleKey(KeyDown(ImeKey.Apostrophe, '"', shift: true));
        Assert.Equal("\u201C", openQuote.CommitText);
        Assert.Equal("\u201D", closeQuote.CommitText);
    }

    [Fact]
    public void CustomWordShortcut_Pyv_CommitsCustomPhraseInSession()
    {
        _userLexicon.AddCustomWord(new CustomWord(0, "pyv", "拼音越", "bính âm việt", "Pinyin Việt IME", Priority: 100));

        var typing = TypeLetters("pyv");
        Assert.True(typing.ShowPopup);
        Assert.Equal("pyv", typing.CompositionDisplay);
        Assert.Single(typing.PageCandidates);
        Assert.Equal("拼音越", typing.PageCandidates[0].DisplayText);

        var committed = _session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.True(committed.Handled);
        Assert.Equal("拼音越", committed.CommitText);
        Assert.False(committed.ShowPopup);
        Assert.False(_session.IsComposing);
    }

    [Fact]
    public void ApostropheSeparatorAndShiftAutoCommitPunctuationWhileComposing_WorkCleanly()
    {
        var typed = TypeLetters("xi'an");
        Assert.Equal("xi'an", typed.CompositionDisplay);
        Assert.Equal("西安", typed.PageCandidates[0].DisplayText);
        var committed = _session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.Equal("西安", committed.CommitText);

        // Shift+Minus ('_') auto-commits with Chinese em-dash "——" (not pagination)
        TypeLetters("nihao");
        var dashCommit = _session.HandleKey(KeyDown(ImeKey.Minus, '_', shift: true));
        Assert.True(dashCommit.Handled);
        Assert.Equal("你好——", dashCommit.CommitText);
        Assert.False(dashCommit.ShowPopup);

        // Shift+Apostrophe ('"') auto-commits with alternating smart quote "“" (not syllable separator)
        TypeLetters("nihao");
        var quoteCommit = _session.HandleKey(KeyDown(ImeKey.Apostrophe, '"', shift: true));
        Assert.True(quoteCommit.Handled);
        Assert.Equal("你好\u201C", quoteCommit.CommitText);
        Assert.False(quoteCommit.ShowPopup);
    }

    [Fact]
    public void PartialCommit_TypedSuffixUndo_ScriptToggleMidPartial_AndLearningDisabled()
    {
        // Multi-step partial commit + typed extra char undo
        var typed = TypeLetters("woxiangqubeijing");
        var woXiangIdx = typed.PageCandidates
            .Select((c, i) => (c, i))
            .First(x => x.c.DisplayText == "我想").i;

        _session.SelectCandidateOnPage(woXiangIdx);
        Assert.Equal("我想", _session.PendingCommittedText);
        Assert.Equal("qubeijing", _session.RawPinyin);

        // Typing an extra char after partial commit: first Backspace deletes that char, second undoes partial commit
        _session.HandleKey(KeyDown(ImeKey.A, 'a'));
        Assert.Equal("qubeijinga", _session.RawPinyin);

        _session.HandleKey(KeyDown(ImeKey.Backspace));
        Assert.Equal("我想", _session.PendingCommittedText);
        Assert.Equal("qubeijing", _session.RawPinyin);

        _session.HandleKey(KeyDown(ImeKey.Backspace));
        Assert.Equal(string.Empty, _session.PendingCommittedText);
        Assert.Equal("woxiangqubeijing", _session.RawPinyin);

        _session.CancelComposition();

        // Toggling Simplified -> Traditional mid-partial-commit converts PendingCommittedText too
        var toufaWo = TypeLetters("toufawo");
        var toufaIdx = toufaWo.PageCandidates
            .Select((c, i) => (c, i))
            .First(x => x.c.DisplayText == "头发").i;
        _session.SelectCandidateOnPage(toufaIdx);
        Assert.Equal("头发", _session.PendingCommittedText);
        Assert.Equal("wo", _session.RawPinyin);

        var toggled = _session.ToggleScriptMode();
        Assert.Equal(ChineseScriptMode.Traditional, toggled.ScriptMode);
        Assert.Equal("頭髮", _session.PendingCommittedText);
        Assert.Equal("頭髮", toggled.PendingCommittedText);
        _session.CancelComposition();

        // EnableLearning = false emits LearnedItems = null on commit
        var noLearn = _session.Settings.Clone();
        noLearn.EnableLearning = false;
        noLearn.ScriptMode = ChineseScriptMode.Simplified;
        _session.UpdateSettings(noLearn);

        TypeLetters("nihao");
        var commitNoLearn = _session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.Equal("你好", commitNoLearn.CommitText);
        Assert.Null(commitNoLearn.LearnedItems);
    }

    [Fact]
    public void IdleDigitContextClearedByBackspaceNavigationChordsAndModeToggles()
    {
        // 1. Digit -> idle Backspace -> '.' produces Chinese period "。"
        Assert.False(_session.HandleKey(KeyDown(ImeKey.D3, '3')).Handled);
        Assert.False(_session.HandleKey(KeyDown(ImeKey.Backspace)).Handled);
        var dotAfterBs = _session.HandleKey(KeyDown(ImeKey.Period, '.'));
        Assert.True(dotAfterBs.Handled);
        Assert.Equal("。", dotAfterBs.CommitText);

        // 2. Digit -> idle Right arrow -> '.' produces "。"
        Assert.False(_session.HandleKey(KeyDown(ImeKey.D5, '5')).Handled);
        Assert.False(_session.HandleKey(KeyDown(ImeKey.Right)).Handled);
        var dotAfterArrow = _session.HandleKey(KeyDown(ImeKey.Period, '.'));
        Assert.True(dotAfterArrow.Handled);
        Assert.Equal("。", dotAfterArrow.CommitText);

        // 3. Digit -> idle Ctrl+V passthrough chord -> '.' produces "。"
        Assert.False(_session.HandleKey(KeyDown(ImeKey.D7, '7')).Handled);
        Assert.False(_session.HandleKey(KeyDown(ImeKey.V, 'v', ctrl: true)).Handled);
        var dotAfterPaste = _session.HandleKey(KeyDown(ImeKey.Period, '.'));
        Assert.True(dotAfterPaste.Handled);
        Assert.Equal("。", dotAfterPaste.CommitText);

        // 4. Digit -> CN -> EN -> CN toggle (Ctrl+Space) -> '.' produces "。"
        Assert.False(_session.HandleKey(KeyDown(ImeKey.D9, '9')).Handled);
        Assert.True(_session.HandleKey(KeyDown(ImeKey.Space, ' ', ctrl: true)).StateFlagsChanged);
        Assert.Equal(InputLanguageMode.English, _session.LanguageMode);
        Assert.True(_session.HandleKey(KeyDown(ImeKey.Space, ' ', ctrl: true)).StateFlagsChanged);
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);
        var dotAfterToggle = _session.HandleKey(KeyDown(ImeKey.Period, '.'));
        Assert.True(dotAfterToggle.Handled);
        Assert.Equal("。", dotAfterToggle.CommitText);

        // 5. Digit -> Shift tap CN->EN -> English keystroke -> Shift tap EN->CN -> '.' produces "。"
        Assert.False(_session.HandleKey(KeyDown(ImeKey.D2, '2')).Handled);
        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 10_000));
        _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 10_100));
        Assert.Equal(InputLanguageMode.English, _session.LanguageMode);
        Assert.False(_session.HandleKey(KeyDown(ImeKey.D4, '4', timestampMs: 10_200)).Handled);
        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 10_300));
        _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 10_400));
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);
        var dotAfterEnDigit = _session.HandleKey(KeyDown(ImeKey.Period, '.', timestampMs: 10_500));
        Assert.True(dotAfterEnDigit.Handled);
        Assert.Equal("。", dotAfterEnDigit.CommitText);
    }

    [Fact]
    public void PartialCommit_AssembledPhraseExceeding8Runes_EmitsSegmentsOnlyWithoutAssembledPhrase()
    {
        // 10 syllables: wo xiang (2) + qu bei jing (3) + wo xiang (2) + qu bei jing (3) = 10 runes (> 8)
        var step0 = TypeLetters("woxiangqubeijingwoxiangqubeijing");
        var idx1 = step0.PageCandidates.Select((c, i) => (c, i)).First(x => x.c.DisplayText == "我想").i;
        var step1 = _session.SelectCandidateOnPage(idx1);
        Assert.Equal("我想", step1.PendingCommittedText);

        var idx2 = step1.PageCandidates.Select((c, i) => (c, i)).First(x => x.c.DisplayText == "去北京").i;
        var step2 = _session.SelectCandidateOnPage(idx2);
        Assert.Equal("我想去北京", step2.PendingCommittedText);

        var idx3 = step2.PageCandidates.Select((c, i) => (c, i)).First(x => x.c.DisplayText == "我想").i;
        var step3 = _session.SelectCandidateOnPage(idx3);
        Assert.Equal("我想去北京我想", step3.PendingCommittedText);
        Assert.Equal("qubeijing", _session.RawPinyin);

        // Final selection completes the 10-rune sentence
        var finalCommit = _session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.True(finalCommit.Handled);
        Assert.Equal("我想去北京我想去北京", finalCommit.CommitText);
        Assert.NotNull(finalCommit.LearnedItems);
        Assert.Equal(4, finalCommit.LearnedItems.Count);
        Assert.Contains(("我想", "wo xiang"), finalCommit.LearnedItems);
        Assert.Contains(("去北京", "qu bei jing"), finalCommit.LearnedItems);
        Assert.DoesNotContain(finalCommit.LearnedItems, item => item.Phrase == "我想去北京我想去北京");
    }

    [Fact]
    public void PassThroughDuringComposition_PreservesShowPopupTrueAndHandledFalseOnKeyUpAndShiftDown()
    {
        var downN = _session.HandleKey(KeyDown(ImeKey.N, 'n'));
        Assert.True(downN.Handled);
        Assert.True(downN.ShowPopup);
        Assert.True(_session.IsComposing);

        // Letter KeyUp during composition must pass through (Handled = false) while keeping popup visible
        var upN = _session.HandleKey(KeyUp(ImeKey.N, 'n'));
        Assert.False(upN.Handled);
        Assert.True(upN.ShowPopup);
        Assert.NotEmpty(upN.PageCandidates);
        Assert.Equal("n", upN.CompositionDisplay);

        // KeyDown(Shift) during composition must also pass through while keeping popup visible
        var shiftDown = _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 2_000));
        Assert.False(shiftDown.Handled);
        Assert.True(shiftDown.ShowPopup);
        Assert.NotEmpty(shiftDown.PageCandidates);
        Assert.Equal("n", shiftDown.CompositionDisplay);
    }

    [Fact]
    public void CustomWordAndLongDirectViterbiSentence_EmitNoLearnedItems()
    {
        // 1. Selecting a CustomWord must emit no LearnedItems so deleting it leaves no ghost candidate
        var customId = _userLexicon.AddCustomWord(new CustomWord(0, "pyv", "拼音越", "bính âm việt", "Pinyin Việt IME", Priority: 100));

        TypeLetters("pyv");
        var customCommit = _session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.True(customCommit.Handled);
        Assert.Equal("拼音越", customCommit.CommitText);
        Assert.Null(customCommit.LearnedItems);

        _userLexicon.DeleteCustomWord(customId);
        var (_, afterDelete) = _engine.GenerateCandidates("pyv", _session.Settings, nowUtc: 1_700_000_000L);
        Assert.Empty(afterDelete);

        // 2. Direct commit of a > 8-rune ViterbiSentence must emit no LearnedItems
        var longTyped = TypeLetters("woxiangqubeijingwoxiangqubeijing");
        Assert.NotEmpty(longTyped.PageCandidates);
        Assert.Equal("我想去北京我想去北京", longTyped.PageCandidates[0].DisplayText);
        Assert.Equal(MatchKind.ViterbiSentence, longTyped.PageCandidates[0].Kind);

        var longCommit = _session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.True(longCommit.Handled);
        Assert.Equal("我想去北京我想去北京", longCommit.CommitText);
        Assert.Null(longCommit.LearnedItems);
    }

    [Fact]
    public void CancelCompositionAndToggleLanguageMode_DisarmShiftTapEligible_AndSettingsReturnsDefensiveClone()
    {
        // 1. CancelComposition disarms _shiftTapEligible
        TypeLetters("ni");
        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 1_000));
        _session.CancelComposition();
        var shiftUpAfterCancel = _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 1_100));
        Assert.False(shiftUpAfterCancel.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.Chinese, _session.LanguageMode);

        // 2. ToggleLanguageMode disarms _shiftTapEligible (so releasing Shift right after doesn't toggle back)
        _session.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 2_000));
        var toggled = _session.ToggleLanguageMode();
        Assert.True(toggled.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.English, _session.LanguageMode);

        var shiftUpAfterToggle = _session.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 2_100));
        Assert.False(shiftUpAfterToggle.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.English, _session.LanguageMode);

        // 3. Mutating session.Settings must not mutate internal state
        var leaked = _session.Settings;
        leaked.PageSize = 9;
        leaked.ScriptMode = ChineseScriptMode.Traditional;
        leaked.DisplayMode = CandidateDisplayMode.Compact;
        leaked.ChinesePunctuation = false;
        leaked.EnableLearning = false;
        leaked.ShiftToggleEnabled = false;

        var current = _session.Settings;
        Assert.Equal(5, current.PageSize);
        Assert.Equal(ChineseScriptMode.Simplified, current.ScriptMode);
        Assert.Equal(CandidateDisplayMode.Learning, current.DisplayMode);
        Assert.True(current.ChinesePunctuation);
        Assert.True(current.EnableLearning);
        Assert.True(current.ShiftToggleEnabled);
    }
}

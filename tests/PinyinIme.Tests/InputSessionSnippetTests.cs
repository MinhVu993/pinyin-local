using PinyinIme.Core.Engine;
using PinyinIme.Core.Models;
using PinyinIme.Core.Pinyin;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class InputSessionSnippetTests : IClassFixture<TestDictionaryFixture>, IDisposable
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 14, 30, 0, TimeSpan.FromHours(7));

    private readonly string _tempDir;
    private readonly DictionaryRepository _dictionary;
    private readonly UserLexiconStore _userLexicon;
    private readonly ScriptConverter _scriptConverter;
    private readonly CandidateEngine _engine;

    private long _clockMs = 1_000L;

    public InputSessionSnippetTests(TestDictionaryFixture fixture)
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_snippet_session_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _dictionary = new DictionaryRepository(fixture.DbPath);
        _userLexicon = new UserLexiconStore(Path.Combine(_tempDir, "user_data.db"));
        _scriptConverter = new ScriptConverter();
        _engine = new CandidateEngine(_dictionary, _userLexicon, _scriptConverter, new SyllableSegmenter());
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

    private JsonSnippetStore CreateEmptyStore()
    {
        var path = Path.Combine(_tempDir, $"snippets_{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """{"version":1,"seeded":true,"items":[]}""");
        return new JsonSnippetStore(path);
    }

    private InputSession CreateSession(
        ISnippetStore? store,
        UserSettings? settings = null,
        InputLanguageMode initialLanguage = InputLanguageMode.Chinese,
        Func<string?>? clipboardTextProvider = null,
        Func<DateTimeOffset>? clock = null,
        PunctuationMapper? punctuationMapper = null)
        => new(
            _engine,
            punctuationMapper ?? new PunctuationMapper(),
            settings ?? new UserSettings(),
            initialLanguage,
            snippetStore: store,
            clipboardTextProvider: clipboardTextProvider,
            clock: clock ?? (() => FixedNow));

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

    private InputResult PressKey(InputSession session, ImeKey key, char? ch = null, bool shift = false, bool ctrl = false, bool alt = false, bool win = false, bool caps = false)
    {
        var down = session.HandleKey(KeyDown(key, ch, shift, ctrl, alt, win, caps));
        session.HandleKey(KeyUp(key, ch, shift, ctrl, alt, win, caps));
        return down;
    }

    private InputResult TypeAscii(InputSession session, string text, bool includeCharacter = true)
    {
        InputResult? last = null;
        foreach (var ch in text)
        {
            var (key, shift) = MapCharToKey(ch);
            last = PressKey(session, key, includeCharacter ? ch : null, shift: shift);
        }

        return last ?? throw new InvalidOperationException("Text cannot be empty.");
    }

    private static (ImeKey Key, bool Shift) MapCharToKey(char ch) => ch switch
    {
        >= 'a' and <= 'z' => ((ImeKey)((int)ImeKey.A + (ch - 'a')), false),
        >= 'A' and <= 'Z' => ((ImeKey)((int)ImeKey.A + (ch - 'A')), true),
        >= '0' and <= '9' => ((ImeKey)((int)ImeKey.D0 + (ch - '0')), false),
        '/' => (ImeKey.Slash, false),
        '?' => (ImeKey.Slash, true),
        ':' => (ImeKey.Semicolon, true),
        ';' => (ImeKey.Semicolon, false),
        '.' => (ImeKey.Period, false),
        ',' => (ImeKey.Comma, false),
        '-' => (ImeKey.Minus, false),
        '_' => (ImeKey.Minus, true),
        '=' => (ImeKey.Equals, false),
        ' ' => (ImeKey.Space, false),
        _ => (ImeKey.Other, false)
    };

    [Fact]
    public void SlashInChineseMode_OpensSnippetPopupWithUtilityCandidatesAndMetadata()
    {
        var store = CreateEmptyStore();
        var hi = store.Upsert(new SnippetEntry(string.Empty, "hi", "Lời chào", "您好，请问有什么可以帮您？", "Giao tiếp", UseCount: 10, UpdatedUtc: 200));
        var sig = store.Upsert(new SnippetEntry(string.Empty, "sig", "Chữ ký", "此致\n敬礼！\n{cursor}", "Công việc", UseCount: 5, UpdatedUtc: 100));

        var session = CreateSession(store);
        var result = PressKey(session, ImeKey.Slash, '/');

        Assert.True(result.Handled);
        Assert.True(result.ShowPopup);
        Assert.True(session.IsComposing);
        Assert.Null(result.CommitText);
        Assert.Null(result.UsedSnippetId);
        Assert.Equal("/", result.CompositionDisplay);
        Assert.Equal(string.Empty, result.PendingCommittedText);
        Assert.Equal(2, result.PageCandidates.Count);

        var first = result.PageCandidates[0];
        Assert.Equal(hi.Id, first.SimplifiedText);
        Assert.Equal("您好，请问有什么可以帮您？", first.DisplayText);
        Assert.Equal("hi", first.PinyinPlain);
        Assert.Equal("/hi", first.PinyinTone);
        Assert.Equal("Giao tiếp", first.HanViet);
        Assert.Equal("Lời chào", first.MeaningVi);
        Assert.Equal(1, first.ConsumedSyllables);
        Assert.Equal(1000.0, first.Score);
        Assert.Equal(MatchKind.Utility, first.Kind);

        var second = result.PageCandidates[1];
        Assert.Equal(sig.Id, second.SimplifiedText);
        Assert.Equal("此致 ↵ 敬礼！ ↵", second.DisplayText);
        Assert.Equal("sig", second.PinyinPlain);
        Assert.Equal("/sig", second.PinyinTone);
        Assert.Equal("Công việc", second.HanViet);
        Assert.Equal("Chữ ký", second.MeaningVi);
        Assert.Equal(999.0, second.Score);
        Assert.Equal(MatchKind.Utility, second.Kind);
    }

    [Fact]
    public void FilterByTriggerAndSpace_CommitsExpandedMultilineTextCursorLeftStepsAndUsedSnippetId()
    {
        var store = CreateEmptyStore();
        store.Upsert(new SnippetEntry(string.Empty, "hi", "Chào", "你好！", "Giao tiếp"));
        var meet = store.Upsert(new SnippetEntry(
            string.Empty,
            "meet",
            "Mời họp",
            "会议通知 ({date} {time})\n议题：{cursor}，请准时参加！",
            "Công việc"));

        var session = CreateSession(store);

        var filtered = TypeAscii(session, "/meet");
        Assert.True(filtered.Handled);
        Assert.True(filtered.ShowPopup);
        Assert.Equal("/meet", filtered.CompositionDisplay);
        Assert.Single(filtered.PageCandidates);
        Assert.Equal(meet.Id, filtered.PageCandidates[0].SimplifiedText);

        var commit = PressKey(session, ImeKey.Space, ' ');

        Assert.True(commit.Handled);
        Assert.False(commit.ShowPopup);
        Assert.False(session.IsComposing);
        Assert.Equal("会议通知 (2026-12-02 14:30)\n议题：，请准时参加！", commit.CommitText);
        Assert.Equal(7, commit.CursorLeftSteps);
        Assert.Equal(meet.Id, commit.UsedSnippetId);
        Assert.Null(commit.LearnedItems);
    }

    [Fact]
    public void TraditionalScriptMode_ConvertsPreviewAndExpandedCommitWithExactCursorLeftSteps()
    {
        var store = CreateEmptyStore();
        var entry = store.Upsert(new SnippetEntry(
            string.Empty,
            "trad",
            "Phồn thể",
            "头发通知：{cursor}头发会议！",
            "Chung"));

        var settings = new UserSettings { ScriptMode = ChineseScriptMode.Traditional };
        var session = CreateSession(store, settings);

        var open = TypeAscii(session, "/trad");
        Assert.Single(open.PageCandidates);
        Assert.Equal("頭髮通知：頭髮會議！", open.PageCandidates[0].DisplayText);

        var commit = PressKey(session, ImeKey.Space, ' ');
        Assert.True(commit.Handled);
        Assert.Equal("頭髮通知：頭髮會議！", commit.CommitText);
        Assert.Equal(5, commit.CursorLeftSteps);
        Assert.Equal(entry.Id, commit.UsedSnippetId);
        Assert.Null(commit.LearnedItems);
    }

    [Fact]
    public void ToggleScriptModeAndUpdateSettingsWhileInSnippetCommand_RefreshesPreviewsLive()
    {
        var store = CreateEmptyStore();
        store.Upsert(new SnippetEntry(string.Empty, "hair", "Tóc", "头发和会议", "Chung"));
        var session = CreateSession(store);

        var opened = TypeAscii(session, "/hair");
        Assert.Equal("头发和会议", opened.PageCandidates[0].DisplayText);

        var toggled = session.ToggleScriptMode();
        Assert.True(toggled.Handled);
        Assert.True(toggled.StateFlagsChanged);
        Assert.True(toggled.ShowPopup);
        Assert.Equal(ChineseScriptMode.Traditional, toggled.ScriptMode);
        Assert.Equal("/hair", toggled.CompositionDisplay);
        Assert.Equal("頭髮和會議", toggled.PageCandidates[0].DisplayText);

        // UpdateSettings back to Simplified refreshes snippet candidates immediately while staying in SnippetCommand
        var backToSimp = session.Settings;
        backToSimp.ScriptMode = ChineseScriptMode.Simplified;
        session.UpdateSettings(backToSimp);

        var togglePunct = session.ToggleChinesePunctuation();
        Assert.True(togglePunct.ShowPopup);
        Assert.Equal("/hair", togglePunct.CompositionDisplay);
        Assert.Equal("头发和会议", togglePunct.PageCandidates[0].DisplayText);
    }

    [Fact]
    public void EscapeSequences_DoubleSlash_SlashSpace_EnterRaw_AndSpaceWithNoMatches()
    {
        var store = CreateEmptyStore();
        store.Upsert(new SnippetEntry(string.Empty, "hi", "Chào", "你好！", "Giao tiếp"));
        var session = CreateSession(store);

        // 1. "//" commits literal "//"
        Assert.True(PressKey(session, ImeKey.Slash, '/').ShowPopup);
        var doubleSlash = PressKey(session, ImeKey.Slash, '/');
        Assert.True(doubleSlash.Handled);
        Assert.False(doubleSlash.ShowPopup);
        Assert.False(session.IsComposing);
        Assert.Equal("//", doubleSlash.CommitText);
        Assert.Null(doubleSlash.UsedSnippetId);
        Assert.Null(doubleSlash.LearnedItems);

        // 2. "/" + Space commits literal "/ "
        Assert.True(PressKey(session, ImeKey.Slash, '/').ShowPopup);
        var slashSpace = PressKey(session, ImeKey.Space, ' ');
        Assert.True(slashSpace.Handled);
        Assert.False(slashSpace.ShowPopup);
        Assert.False(session.IsComposing);
        Assert.Equal("/ ", slashSpace.CommitText);
        Assert.Null(slashSpace.UsedSnippetId);
        Assert.Null(slashSpace.LearnedItems);

        // 3. "/xyz" + Enter commits raw "/xyz"
        TypeAscii(session, "/xyz");
        var enterRaw = PressKey(session, ImeKey.Enter, '\r');
        Assert.True(enterRaw.Handled);
        Assert.False(enterRaw.ShowPopup);
        Assert.False(session.IsComposing);
        Assert.Equal("/xyz", enterRaw.CommitText);
        Assert.Null(enterRaw.UsedSnippetId);
        Assert.Null(enterRaw.LearnedItems);

        // 4. "/hi" (even with match) + Enter commits raw "/hi" without expanding
        TypeAscii(session, "/hi");
        var enterMatched = PressKey(session, ImeKey.Enter, '\r');
        Assert.True(enterMatched.Handled);
        Assert.Equal("/hi", enterMatched.CommitText);
        Assert.Null(enterMatched.UsedSnippetId);

        // 5. "/zzz" (zero matches) + Space commits raw "/zzz"
        var noMatch = TypeAscii(session, "/zzz");
        Assert.True(noMatch.ShowPopup);
        Assert.Empty(noMatch.PageCandidates);
        var spaceNoMatch = PressKey(session, ImeKey.Space, ' ');
        Assert.True(spaceNoMatch.Handled);
        Assert.False(spaceNoMatch.ShowPopup);
        Assert.Equal("/zzz", spaceNoMatch.CommitText);
        Assert.Null(spaceNoMatch.UsedSnippetId);
    }

    [Fact]
    public void ContextBypassInChineseMode_DigitsUrlsAndWindowsPaths_DoNotTriggerSnippetMode()
    {
        var store = CreateEmptyStore();
        store.Upsert(new SnippetEntry(string.Empty, "hi", "Chào", "你好！", "Giao tiếp"));
        var mapper = new PunctuationMapper();
        var session = CreateSession(store, punctuationMapper: mapper);

        // 1. Date: 02/12/2026
        Assert.False(PressKey(session, ImeKey.D0, '0').Handled);
        Assert.False(PressKey(session, ImeKey.D2, '2').Handled);
        Assert.True(mapper.LastWasDigit);

        var slash1 = PressKey(session, ImeKey.Slash, '/');
        Assert.False(slash1.Handled);
        Assert.False(slash1.ShowPopup);
        Assert.False(session.IsComposing);
        Assert.False(mapper.LastWasDigit);

        Assert.False(PressKey(session, ImeKey.D1, '1').Handled);
        Assert.False(PressKey(session, ImeKey.D2, '2').Handled);
        var slash2 = PressKey(session, ImeKey.Slash, '/');
        Assert.False(slash2.Handled);
        Assert.False(session.IsComposing);

        // 2. Fraction: 3/4
        PressKey(session, ImeKey.Space, ' ');
        Assert.False(PressKey(session, ImeKey.D3, '3').Handled);
        var fracSlash = PressKey(session, ImeKey.Slash, '/');
        Assert.False(fracSlash.Handled);
        Assert.False(session.IsComposing);
        Assert.False(PressKey(session, ImeKey.D4, '4').Handled);

        // 3. URL: https://example.com/a (in CN mode: Enter commits "https", then "://", etc.)
        PressKey(session, ImeKey.Space, ' ');
        TypeAscii(session, "https");
        Assert.Equal("https", PressKey(session, ImeKey.Enter, '\r').CommitText);
        Assert.False(PressKey(session, ImeKey.Semicolon, ':', shift: true).Handled);
        Assert.True(mapper.IsSlashAsciiContext);
        Assert.False(PressKey(session, ImeKey.Slash, '/').Handled);
        Assert.False(PressKey(session, ImeKey.Slash, '/').Handled);
        TypeAscii(session, "example");
        PressKey(session, ImeKey.Enter, '\r');
        Assert.False(PressKey(session, ImeKey.Period, '.').Handled);
        TypeAscii(session, "com");
        PressKey(session, ImeKey.Enter, '\r');
        var urlPathSlash = PressKey(session, ImeKey.Slash, '/');
        Assert.False(urlPathSlash.Handled);
        Assert.False(session.IsComposing);

        // Whitespace clears URL context -> next '/' triggers snippet mode
        PressKey(session, ImeKey.Space, ' ');
        Assert.True(PressKey(session, ImeKey.Slash, '/').ShowPopup);
        session.CancelComposition();

        // 4. Windows path: D:/code
        Assert.False(PressKey(session, ImeKey.D, 'D', shift: true).Handled);
        Assert.False(PressKey(session, ImeKey.Semicolon, ':', shift: true).Handled);
        Assert.True(mapper.IsSlashAsciiContext);
        var winSlash = PressKey(session, ImeKey.Slash, '/');
        Assert.False(winSlash.Handled);
        Assert.False(session.IsComposing);
        Assert.False(PressKey(session, ImeKey.C, 'C', shift: true).Handled);
        Assert.False(PressKey(session, ImeKey.Slash, '/').Handled);
    }

    [Fact]
    public void ContextBypassInEnglishMode_WithSnippetsInEnglishModeEnabled_DigitsUrlsAndWindowsPaths()
    {
        var store = CreateEmptyStore();
        store.Upsert(new SnippetEntry(string.Empty, "hi", "Chào", "你好！", "Giao tiếp"));
        var mapper = new PunctuationMapper();
        var settings = new UserSettings { SnippetsInEnglishMode = true };
        var session = CreateSession(store, settings, InputLanguageMode.English, punctuationMapper: mapper);

        // 1. Date: 02/12/2026 (even with Character == null)
        foreach (var ch in "02/12/2026")
        {
            var (key, shift) = MapCharToKey(ch);
            var res = PressKey(session, key, ch: null, shift: shift);
            Assert.False(res.Handled);
            Assert.False(session.IsComposing);
        }

        // 2. Fraction: 3/4
        PressKey(session, ImeKey.Space, ch: null);
        foreach (var ch in "3/4")
        {
            var (key, shift) = MapCharToKey(ch);
            var res = PressKey(session, key, ch: null, shift: shift);
            Assert.False(res.Handled);
            Assert.False(session.IsComposing);
        }

        // 3. URL: https://example.com/a (with Character == null to verify A..Z resolution!)
        PressKey(session, ImeKey.Space, ch: null);
        foreach (var ch in "https://example.com/a")
        {
            var (key, shift) = MapCharToKey(ch);
            var res = PressKey(session, key, ch: null, shift: shift);
            Assert.False(res.Handled);
            Assert.False(session.IsComposing);
        }

        Assert.True(mapper.IsSlashAsciiContext);

        // Space clears ASCII context -> '/' now triggers snippet mode in EN
        PressKey(session, ImeKey.Space, ch: null);
        Assert.False(mapper.IsSlashAsciiContext);
        var triggered = PressKey(session, ImeKey.Slash, '/');
        Assert.True(triggered.Handled);
        Assert.True(triggered.ShowPopup);
        session.CancelComposition();

        // 4. Windows path: D:/code/sub
        foreach (var ch in "D:/code/sub")
        {
            var (key, shift) = MapCharToKey(ch);
            var res = PressKey(session, key, ch: null, shift: shift);
            Assert.False(res.Handled);
            Assert.False(session.IsComposing);
        }
    }

    [Fact]
    public void EnglishMode_RespectsSnippetsInEnglishModeSetting_AndFlushesOnLanguageToggle()
    {
        var store = CreateEmptyStore();
        var meet = store.Upsert(new SnippetEntry(string.Empty, "meet", "Họp", "我们开会吧！", "Công việc"));

        // 1. Disabled by default in English mode -> '/' passes through
        var disabledSession = CreateSession(
            store,
            new UserSettings { SnippetsInEnglishMode = false },
            InputLanguageMode.English);
        var passed = PressKey(disabledSession, ImeKey.Slash, '/');
        Assert.False(passed.Handled);
        Assert.False(passed.ShowPopup);
        Assert.False(disabledSession.IsComposing);

        // 2. Enabled in English mode -> triggers, filters, commits
        var enabledSession = CreateSession(
            store,
            new UserSettings { SnippetsInEnglishMode = true },
            InputLanguageMode.English);
        var filtered = TypeAscii(enabledSession, "/meet");
        Assert.True(filtered.ShowPopup);
        Assert.Equal("/meet", filtered.CompositionDisplay);

        var committed = PressKey(enabledSession, ImeKey.Space, ' ');
        Assert.True(committed.Handled);
        Assert.Equal("我们开会吧！", committed.CommitText);
        Assert.Equal(meet.Id, committed.UsedSnippetId);
        Assert.Equal(InputLanguageMode.English, committed.LanguageMode);

        // 3. ToggleLanguageMode while in SnippetCommand in English mode flushes "/me" cleanly
        TypeAscii(enabledSession, "/me");
        var enToCnFlush = enabledSession.ToggleLanguageMode();
        Assert.True(enToCnFlush.Handled);
        Assert.True(enToCnFlush.StateFlagsChanged);
        Assert.False(enToCnFlush.ShowPopup);
        Assert.False(enabledSession.IsComposing);
        Assert.Equal(InputLanguageMode.Chinese, enToCnFlush.LanguageMode);
        Assert.Equal("/me", enToCnFlush.CommitText);
        Assert.Null(enToCnFlush.UsedSnippetId);

        // 4. ToggleLanguageMode while in SnippetCommand in Chinese mode flushes "/me" cleanly
        TypeAscii(enabledSession, "/me");
        var cnToEnFlush = enabledSession.ToggleLanguageMode();
        Assert.True(cnToEnFlush.Handled);
        Assert.True(cnToEnFlush.StateFlagsChanged);
        Assert.False(cnToEnFlush.ShowPopup);
        Assert.False(enabledSession.IsComposing);
        Assert.Equal(InputLanguageMode.English, cnToEnFlush.LanguageMode);
        Assert.Equal("/me", cnToEnFlush.CommitText);
        Assert.Null(cnToEnFlush.UsedSnippetId);

        // 5. Fast Shift tap while in SnippetCommand in English mode flushes "/me" and toggles language
        TypeAscii(enabledSession, "/me");
        var shiftDown = enabledSession.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 20_000));
        Assert.False(shiftDown.Handled);
        Assert.True(shiftDown.ShowPopup);
        var shiftUp = enabledSession.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 20_120));
        Assert.False(shiftUp.Handled);
        Assert.True(shiftUp.StateFlagsChanged);
        Assert.False(shiftUp.ShowPopup);
        Assert.False(enabledSession.IsComposing);
        Assert.Equal(InputLanguageMode.Chinese, shiftUp.LanguageMode);
        Assert.Equal("/me", shiftUp.CommitText);
        Assert.Null(shiftUp.UsedSnippetId);

        // 6. Real Shift+Minus chord for '_' inside SnippetCommand must NOT trigger Shift-tap toggle
        TypeAscii(enabledSession, "/a");
        enabledSession.HandleKey(KeyDown(ImeKey.Shift, shift: true, timestampMs: 21_000));
        var underscoreDown = enabledSession.HandleKey(KeyDown(ImeKey.Minus, '_', shift: true, timestampMs: 21_040));
        enabledSession.HandleKey(KeyUp(ImeKey.Minus, '_', shift: true, timestampMs: 21_070));
        var shiftRelease = enabledSession.HandleKey(KeyUp(ImeKey.Shift, shift: false, timestampMs: 21_100));
        Assert.True(underscoreDown.Handled);
        Assert.Equal("/a_", underscoreDown.CompositionDisplay);
        Assert.False(shiftRelease.StateFlagsChanged);
        Assert.True(shiftRelease.ShowPopup);
        Assert.Equal(InputLanguageMode.Chinese, enabledSession.LanguageMode);
        enabledSession.CancelComposition();
    }

    [Fact]
    public void TriggerChars_HyphenUnderscoreZeroOutOfPageDigit_DirectDigitSelect_AndMouseClickSelect()
    {
        var store = CreateEmptyStore();
        var hyphen = store.Upsert(new SnippetEntry(string.Empty, "a-b", "Hyphen", "短横线模板", "General"));
        var underscore = store.Upsert(new SnippetEntry(string.Empty, "a_b", "Underbar", "下划线模板", "General"));
        var zero = store.Upsert(new SnippetEntry(string.Empty, "s0", "Zero", "零号模板", "General"));
        var c1 = store.Upsert(new SnippetEntry(string.Empty, "c1", "Item1", "模板一", "General", UseCount: 3));
        var c2 = store.Upsert(new SnippetEntry(string.Empty, "c2", "Item2", "模板二{cursor}！", "General", UseCount: 2));
        var c4 = store.Upsert(new SnippetEntry(string.Empty, "c4", "Item4", "模板四", "General", UseCount: 1));
        var c9 = store.Upsert(new SnippetEntry(string.Empty, "c9", "Item9", "模板九", "General", UseCount: 0));

        var session = CreateSession(store, new UserSettings { PageSize = 5 });

        // Hyphen '-'
        TypeAscii(session, "/a-b");
        var hCommit = PressKey(session, ImeKey.Space, ' ');
        Assert.Equal("短横线模板", hCommit.CommitText);
        Assert.Equal(hyphen.Id, hCommit.UsedSnippetId);

        // Underscore '_' (Shift+Minus without Character set)
        TypeAscii(session, "/a");
        PressKey(session, ImeKey.Minus, ch: null, shift: true);
        PressKey(session, ImeKey.B, 'b');
        var uCommit = PressKey(session, ImeKey.Space, ' ');
        Assert.Equal("下划线模板", uCommit.CommitText);
        Assert.Equal(underscore.Id, uCommit.UsedSnippetId);

        // Digit '0'
        TypeAscii(session, "/s0");
        var zCommit = PressKey(session, ImeKey.Space, ' ');
        Assert.Equal("零号模板", zCommit.CommitText);
        Assert.Equal(zero.Id, zCommit.UsedSnippetId);

        // Digit '9' beyond PageSize appends '9' so trigger "c9" is reachable
        var cList = TypeAscii(session, "/c");
        Assert.Equal(4, cList.PageCandidates.Count);
        var c9Filtered = PressKey(session, ImeKey.D9, '9');
        Assert.True(c9Filtered.ShowPopup);
        Assert.Equal("/c9", c9Filtered.CompositionDisplay);
        Assert.Single(c9Filtered.PageCandidates);
        var c9Commit = PressKey(session, ImeKey.Space, ' ');
        Assert.Equal("模板九", c9Commit.CommitText);
        Assert.Equal(c9.Id, c9Commit.UsedSnippetId);

        // Digit <= PageSize (5) but > pageCandidates.Count (4) appends '5' to query instead of committing
        TypeAscii(session, "/c");
        var c5Filtered = PressKey(session, ImeKey.D5, '5');
        Assert.True(c5Filtered.ShowPopup);
        Assert.Equal("/c5", c5Filtered.CompositionDisplay);
        Assert.Empty(c5Filtered.PageCandidates);
        session.CancelComposition();

        // Direct 1..9 digit selection when within PageSize and pageCandidates.Count
        TypeAscii(session, "/c");
        var digit1Commit = PressKey(session, ImeKey.D1, '1');
        Assert.True(digit1Commit.Handled);
        Assert.False(digit1Commit.ShowPopup);
        Assert.Equal("模板一", digit1Commit.CommitText);
        Assert.Equal(c1.Id, digit1Commit.UsedSnippetId);

        // Direct digit '3' selects 3rd candidate (c4)
        TypeAscii(session, "/c");
        var digit3Commit = PressKey(session, ImeKey.D3, '3');
        Assert.True(digit3Commit.Handled);
        Assert.False(digit3Commit.ShowPopup);
        Assert.Equal("模板四", digit3Commit.CommitText);
        Assert.Equal(c4.Id, digit3Commit.UsedSnippetId);

        // Mouse click via SelectCandidateOnPage(1) commits 2nd candidate with CursorLeftSteps and UsedSnippetId
        TypeAscii(session, "/c");
        var clickCommit = session.SelectCandidateOnPage(1);
        Assert.True(clickCommit.Handled);
        Assert.False(clickCommit.ShowPopup);
        Assert.Equal("模板二！", clickCommit.CommitText);
        Assert.Equal(1, clickCommit.CursorLeftSteps);
        Assert.Equal(c2.Id, clickCommit.UsedSnippetId);

        // Concurrently deleted snippet falls back cleanly to raw "/a-b"
        TypeAscii(session, "/a-b");
        Assert.True(store.Delete(hyphen.Id));
        var fallbackCommit = session.SelectCandidateOnPage(0);
        Assert.True(fallbackCommit.Handled);
        Assert.False(fallbackCommit.ShowPopup);
        Assert.Equal("/a-b", fallbackCommit.CommitText);
        Assert.Null(fallbackCommit.UsedSnippetId);
    }

    [Fact]
    public void NavigationPaginationBackspaceEscapeAndOtherKeys_WorkCleanlyInSnippetCommand()
    {
        var store = CreateEmptyStore();
        for (var i = 1; i <= 7; i++)
        {
            store.Upsert(new SnippetEntry(string.Empty, $"item{i}", $"Item {i}", $"内容{i}", "Chung", UseCount: 10 - i));
        }

        var session = CreateSession(store, new UserSettings { PageSize = 5 });

        var open = PressKey(session, ImeKey.Slash, '/');
        Assert.Equal(2, open.TotalPages);
        Assert.Equal(0, open.CurrentPage);
        Assert.Equal(0, open.SelectedIndexOnPage);
        Assert.Equal(5, open.PageCandidates.Count);

        // Down & Right advance selection; Up wraps to last item on page 2
        var down = PressKey(session, ImeKey.Down);
        Assert.Equal(1, down.SelectedIndexOnPage);
        var left = PressKey(session, ImeKey.Left);
        Assert.Equal(0, left.SelectedIndexOnPage);
        var wrapUp = PressKey(session, ImeKey.Up);
        Assert.Equal(1, wrapUp.CurrentPage);
        Assert.Equal(1, wrapUp.SelectedIndexOnPage);

        // PageUp / PageDown paginate cleanly
        var pu = PressKey(session, ImeKey.PageUp);
        Assert.Equal(0, pu.CurrentPage);
        Assert.Equal(0, pu.SelectedIndexOnPage);
        var pd = PressKey(session, ImeKey.PageDown);
        Assert.Equal(1, pd.CurrentPage);
        Assert.Equal(2, pd.PageCandidates.Count);

        // Right wraps from last item back to page 0 index 0
        PressKey(session, ImeKey.Right);
        var wrapRight = PressKey(session, ImeKey.Right);
        Assert.Equal(0, wrapRight.CurrentPage);
        Assert.Equal(0, wrapRight.SelectedIndexOnPage);

        // Backspace shrinks query down to "/", then cancels on empty query
        TypeAscii(session, "it");
        var bs1 = PressKey(session, ImeKey.Backspace);
        Assert.True(bs1.ShowPopup);
        Assert.Equal("/i", bs1.CompositionDisplay);

        var bs2 = PressKey(session, ImeKey.Backspace);
        Assert.True(bs2.ShowPopup);
        Assert.Equal("/", bs2.CompositionDisplay);

        var bs3 = PressKey(session, ImeKey.Backspace);
        Assert.True(bs3.Handled);
        Assert.False(bs3.ShowPopup);
        Assert.False(session.IsComposing);
        Assert.Null(bs3.CommitText);

        // Escape cancels composition cleanly
        TypeAscii(session, "/it");
        var esc = PressKey(session, ImeKey.Escape);
        Assert.True(esc.Handled);
        Assert.False(esc.ShowPopup);
        Assert.False(session.IsComposing);
        Assert.Null(esc.CommitText);

        // Unmapped non-printable key passes through while keeping popup open; other printable key is absorbed
        TypeAscii(session, "/it");
        var unmapped = PressKey(session, ImeKey.Other, ch: null);
        Assert.False(unmapped.Handled);
        Assert.True(unmapped.ShowPopup);
        Assert.Equal("/it", unmapped.CompositionDisplay);

        var absorbed = PressKey(session, ImeKey.Comma, ',');
        Assert.True(absorbed.Handled);
        Assert.True(absorbed.ShowPopup);
        Assert.Equal("/it", absorbed.CompositionDisplay);

        // '/' when query is non-empty is absorbed cleanly (not treated as "//")
        var slashNonEmpty = PressKey(session, ImeKey.Slash, '/');
        Assert.True(slashNonEmpty.Handled);
        Assert.True(slashNonEmpty.ShowPopup);
        Assert.Equal("/it", slashNonEmpty.CompositionDisplay);

        // Query length is capped at SnippetEntry.MaxTriggerLength (32)
        session.CancelComposition();
        var longQuery = TypeAscii(session, "/" + new string('z', SnippetEntry.MaxTriggerLength + 5));
        Assert.True(longQuery.ShowPopup);
        Assert.Equal("/" + new string('z', SnippetEntry.MaxTriggerLength), longQuery.CompositionDisplay);
        session.CancelComposition();
    }

    [Fact]
    public void ClipboardProvider_IsNotCalledWhileBrowsingOrFiltering_OnlyOnActualCommit()
    {
        var store = CreateEmptyStore();
        var clip = store.Upsert(new SnippetEntry(
            string.Empty,
            "clip",
            "Dán link",
            "Link: {clipboard} ({cursor})",
            "Công việc"));

        var clipboardCalls = 0;
        var session = CreateSession(
            store,
            clipboardTextProvider: () =>
            {
                clipboardCalls++;
                return "https://example.com";
            });

        // Open, filter, navigate, toggle script, cancel -> ZERO clipboard calls
        TypeAscii(session, "/clip");
        PressKey(session, ImeKey.Down);
        session.ToggleScriptMode();
        PressKey(session, ImeKey.Escape);
        Assert.Equal(0, clipboardCalls);

        // Commit -> clipboard invoked exactly ONCE
        TypeAscii(session, "/clip");
        Assert.Equal(0, clipboardCalls);

        var commit = PressKey(session, ImeKey.Space, ' ');
        Assert.Equal(1, clipboardCalls);
        Assert.Equal("Link: https://example.com ()", commit.CommitText);
        Assert.Equal(1, commit.CursorLeftSteps);
        Assert.Equal(clip.Id, commit.UsedSnippetId);
    }

    [Fact]
    public void NullSnippetStore_AndModifierSlashChords_DoNotTriggerSnippetMode()
    {
        // Null store in CN and EN modes
        var nullCn = CreateSession(store: null, new UserSettings { SnippetsInEnglishMode = true }, InputLanguageMode.Chinese);
        Assert.False(PressKey(nullCn, ImeKey.Slash, '/').Handled);
        Assert.False(nullCn.IsComposing);

        var nullEn = CreateSession(store: null, new UserSettings { SnippetsInEnglishMode = true }, InputLanguageMode.English);
        Assert.False(PressKey(nullEn, ImeKey.Slash, '/').Handled);
        Assert.False(nullEn.IsComposing);

        // Shift+/ ('?') in CN mode maps to full-width '？', not snippet mode
        var store = CreateEmptyStore();
        store.Upsert(new SnippetEntry(string.Empty, "hi", "Chào", "你好！", "Giao tiếp"));
        var session = CreateSession(store);

        var qMark = PressKey(session, ImeKey.Slash, '?', shift: true);
        Assert.True(qMark.Handled);
        Assert.False(qMark.ShowPopup);
        Assert.False(session.IsComposing);
        Assert.Equal("？", qMark.CommitText);

        // Ctrl+/ passes through
        var ctrlSlash = PressKey(session, ImeKey.Slash, '/', ctrl: true);
        Assert.False(ctrlSlash.Handled);
        Assert.False(session.IsComposing);

        // InputResult.PassThrough exposes UsedSnippetId == null
        var pass = InputResult.PassThrough(
            InputLanguageMode.Chinese,
            ChineseScriptMode.Simplified,
            CandidateDisplayMode.Learning,
            cnPunct: true);
        Assert.Null(pass.UsedSnippetId);
    }
}

using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class PunctuationMapperSmartTests
{
    [Fact]
    public void ColonAfterDigit_PreservesAsciiColonForTime()
    {
        var mapper = new PunctuationMapper();
        mapper.NotifyDigitOrAsciiChar('1');
        mapper.NotifyDigitOrAsciiChar('2');

        var firstColon = mapper.TryMapWithCursor(':', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false);
        Assert.NotNull(firstColon);
        Assert.Equal(":", firstColon.Value.Text);
        Assert.Equal(0, firstColon.Value.CursorLeftSteps);

        mapper.NotifyDigitOrAsciiChar('3');
        mapper.NotifyDigitOrAsciiChar('0');

        var secondColon = mapper.TryMapWithCursor(':', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false);
        Assert.NotNull(secondColon);
        Assert.Equal(":", secondColon.Value.Text);
        Assert.Equal(0, secondColon.Value.CursorLeftSteps);

        // Immediately following ':' without a digit, colon maps to full-width Chinese colon.
        var chineseColon = mapper.TryMapWithCursor(':', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false);
        Assert.NotNull(chineseColon);
        Assert.Equal("：", chineseColon.Value.Text);
        Assert.Equal(0, chineseColon.Value.CursorLeftSteps);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    [InlineData("FTP")]
    public void UrlContext_ActivatesImmediatelyAfterSchemeColonAndPreservesInteractiveSlashes(string scheme)
    {
        var mapper = new PunctuationMapper();
        foreach (var ch in scheme)
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.False(mapper.IsAsciiContextActive);
        Assert.False(mapper.IsSlashAsciiContext);

        Assert.Equal(":", mapper.TryMapWithCursor(':', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.True(mapper.IsAsciiContextActive);
        Assert.True(mapper.IsSlashAsciiContext);

        // Interactive '/' keystrokes immediately following scheme: pass through as ASCII '/'.
        Assert.Equal("/", mapper.TryMapWithCursor('/', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.Equal("/", mapper.TryMapWithCursor('/', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.True(mapper.IsAsciiContextActive);

        foreach (var ch in "example")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.Equal(".", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        foreach (var ch in "com")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.Equal("/", mapper.TryMapWithCursor('/', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        mapper.NotifyDigitOrAsciiChar('a');
        Assert.Equal("?", mapper.TryMapWithCursor('?', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        mapper.NotifyDigitOrAsciiChar('b');
        mapper.NotifyDigitOrAsciiChar('=');
        mapper.NotifyDigitOrAsciiChar('1');
        Assert.Equal("_", mapper.TryMapWithCursor('_', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        // Even after exceeding 32 characters in the URL, ASCII context stays active until whitespace.
        foreach (var ch in "very_long_query_parameter_value_exceeding_limit")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.True(mapper.IsAsciiContextActive);
        Assert.Equal(".", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        // Whitespace terminates ASCII URL context.
        mapper.NotifyDigitOrAsciiChar(' ');
        Assert.False(mapper.IsAsciiContextActive);
        Assert.False(mapper.IsSlashAsciiContext);
        Assert.Equal("。", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
    }

    [Theory]
    [InlineData("www")]
    [InlineData("WWW")]
    public void WwwContext_PreservesAsciiDotsUntilWhitespace(string prefix)
    {
        var mapper = new PunctuationMapper();
        foreach (var ch in prefix)
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.False(mapper.IsAsciiContextActive);
        Assert.Equal(".", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.True(mapper.IsAsciiContextActive);

        foreach (var ch in "google")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.Equal(".", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        foreach (var ch in "com")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        mapper.NotifyDigitOrAsciiChar(' ');
        Assert.False(mapper.IsAsciiContextActive);
        Assert.Equal("。", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
    }

    [Fact]
    public void EmailContext_PreservesAsciiDotAndRequiresCharacterBeforeAt()
    {
        var mapper = new PunctuationMapper();

        // '@' at index 0 is not an email address.
        foreach (var ch in "@alice")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.False(mapper.IsAsciiContextActive);
        Assert.Equal("。", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        // Email with prefix before '@' activates ASCII context.
        foreach (var ch in "user@mail")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.True(mapper.IsAsciiContextActive);
        Assert.Equal(".", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        foreach (var ch in "com")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        mapper.NotifyDigitOrAsciiChar('\0');
        Assert.False(mapper.IsAsciiContextActive);
        Assert.Equal("。", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
    }

    [Fact]
    public void WindowsPathContext_PreservesColonBackslashSlashAndDotInteractively()
    {
        var mapper = new PunctuationMapper();
        mapper.NotifyDigitOrAsciiChar('C');

        Assert.Equal(":", mapper.TryMapWithCursor(':', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.False(mapper.IsAsciiContextActive);
        Assert.True(mapper.IsSlashAsciiContext);

        Assert.Equal("\\", mapper.TryMapWithCursor('\\', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.True(mapper.IsAsciiContextActive);
        Assert.True(mapper.IsSlashAsciiContext);

        foreach (var ch in "Users")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.Equal("\\", mapper.TryMapWithCursor('\\', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        foreach (var ch in "test")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.Equal(".", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        foreach (var ch in "txt")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        // Non-ASCII character clears rolling ASCII context.
        mapper.NotifyCommittedText("文件");
        Assert.False(mapper.IsAsciiContextActive);
        Assert.False(mapper.IsSlashAsciiContext);
        Assert.Equal("。", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        // Interactive forward-slash Windows path: D: enables IsSlashAsciiContext without widening IsAsciiContextActive.
        mapper.ResetState();
        Assert.False(mapper.IsAsciiContextActive);
        Assert.False(mapper.IsSlashAsciiContext);

        mapper.NotifyDigitOrAsciiChar('D');
        Assert.Equal(":", mapper.TryMapWithCursor(':', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.False(mapper.IsAsciiContextActive);
        Assert.True(mapper.IsSlashAsciiContext);

        // Next '/' passes through as ASCII '/' and latches IsAsciiContextActive.
        Assert.Equal("/", mapper.TryMapWithCursor('/', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.True(mapper.IsAsciiContextActive);
        Assert.True(mapper.IsSlashAsciiContext);

        foreach (var ch in "work")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.Equal("/", mapper.TryMapWithCursor('/', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        foreach (var ch in "app")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.Equal(".", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);

        // ResetState immediately clears IsAsciiContextActive and IsSlashAsciiContext.
        mapper.ResetState();
        Assert.False(mapper.IsAsciiContextActive);
        Assert.False(mapper.IsSlashAsciiContext);

        // Unrelated single-letter prose "A:" does not widen IsAsciiContextActive for '.' or ','.
        mapper.NotifyDigitOrAsciiChar('A');
        Assert.Equal(":", mapper.TryMapWithCursor(':', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.False(mapper.IsAsciiContextActive);
        Assert.True(mapper.IsSlashAsciiContext);
        Assert.Equal("。", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false)?.Text);
        Assert.False(mapper.IsSlashAsciiContext);
    }

    [Fact]
    public void TruncatedRollingToken_DoesNotFalselyMatchStartOfTokenPatterns()
    {
        var mapper = new PunctuationMapper();

        // Feed >32 chars so "www.x..." slides to index 0 after truncation.
        foreach (var ch in new string('a', 32) + "www." + new string('b', 28))
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.False(mapper.IsAsciiContextActive);

        mapper.ResetState();
        foreach (var ch in new string('a', 32) + "C:\\" + new string('b', 29))
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.False(mapper.IsAsciiContextActive);
    }

    [Theory]
    [InlineData('(', "（）", 1)]
    [InlineData('[', "【】", 1)]
    [InlineData('<', "《》", 1)]
    [InlineData('"', "“”", 1)]
    [InlineData('\'', "‘’", 1)]
    public void AutoPairEnabled_EmitsPairedChinesePunctuationWithCursorLeftOne(char input, string expected, int expectedLeft)
    {
        var mapper = new PunctuationMapper();
        mapper.NotifyDigitOrAsciiChar('9');

        var output = mapper.TryMapWithCursor(input, chinesePunctuationEnabled: true, autoPairEnabled: true, isComposing: false);

        Assert.NotNull(output);
        Assert.Equal(expected, output.Value.Text);
        Assert.Equal(expectedLeft, output.Value.CursorLeftSteps);

        // Emitting Chinese punctuation clears digit context.
        Assert.Equal("。", mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: true, isComposing: false)?.Text);
    }

    [Fact]
    public void AutoPairEnabled_WhileComposing_ClearsActiveAsciiContextAndPreservesApostrophe()
    {
        var mapper = new PunctuationMapper();

        // While composing, apostrophe still returns null even with auto-pair enabled, without clearing context.
        foreach (var ch in "https://example")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.True(mapper.IsAsciiContextActive);
        Assert.Null(mapper.TryMapWithCursor('\'', chinesePunctuationEnabled: true, autoPairEnabled: true, isComposing: true));
        Assert.True(mapper.IsAsciiContextActive);

        // While composing, auto-pair brackets/double-quote still pair and clear active ASCII context.
        var paired = mapper.TryMapWithCursor('(', chinesePunctuationEnabled: true, autoPairEnabled: true, isComposing: true);
        Assert.Equal(new PunctuationOutput("（）", 1), paired);
        Assert.False(mapper.IsAsciiContextActive);

        // While composing, regular punctuation clears active ASCII context instead of preserving ASCII.
        foreach (var ch in "user@mail")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.True(mapper.IsAsciiContextActive);
        var period = mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: true);
        Assert.Equal(new PunctuationOutput("。", 0), period);
        Assert.False(mapper.IsAsciiContextActive);
    }

    [Fact]
    public void ChinesePunctuationDisabled_WithAutoPairEnabled_ReturnsNullWithoutMutatingState()
    {
        var mapper = new PunctuationMapper();
        mapper.NotifyDigitOrAsciiChar('3');

        Assert.Null(mapper.TryMapWithCursor('(', chinesePunctuationEnabled: false, autoPairEnabled: true, isComposing: false));
        Assert.Null(mapper.TryMapWithCursor('[', chinesePunctuationEnabled: false, autoPairEnabled: true, isComposing: false));
        Assert.Null(mapper.TryMapWithCursor('<', chinesePunctuationEnabled: false, autoPairEnabled: true, isComposing: false));
        Assert.Null(mapper.TryMapWithCursor('"', chinesePunctuationEnabled: false, autoPairEnabled: true, isComposing: false));
        Assert.Null(mapper.TryMapWithCursor('\'', chinesePunctuationEnabled: false, autoPairEnabled: true, isComposing: false));
        Assert.Null(mapper.TryMapWithCursor('.', chinesePunctuationEnabled: false, autoPairEnabled: true, isComposing: false));

        // Digit and quote states were preserved while Chinese punctuation was disabled.
        Assert.Equal(new PunctuationOutput(".", 0), mapper.TryMapWithCursor('.', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false));
        Assert.Equal(new PunctuationOutput("\u201C", 0), mapper.TryMapWithCursor('"', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false));
    }

    [Fact]
    public void AutoPairDisabled_PreservesAlternatingQuotesAndSingleBrackets()
    {
        var mapper = new PunctuationMapper();

        Assert.Equal(new PunctuationOutput("（", 0), mapper.TryMapWithCursor('(', true, autoPairEnabled: false, isComposing: false));
        Assert.Equal(new PunctuationOutput("【", 0), mapper.TryMapWithCursor('[', true, autoPairEnabled: false, isComposing: false));
        Assert.Equal(new PunctuationOutput("《", 0), mapper.TryMapWithCursor('<', true, autoPairEnabled: false, isComposing: false));

        Assert.Equal(new PunctuationOutput("\u201C", 0), mapper.TryMapWithCursor('"', true, autoPairEnabled: false, isComposing: false));
        Assert.Equal(new PunctuationOutput("\u201D", 0), mapper.TryMapWithCursor('"', true, autoPairEnabled: false, isComposing: false));

        Assert.Null(mapper.TryMapWithCursor('\'', true, autoPairEnabled: false, isComposing: true));
        Assert.Equal(new PunctuationOutput("\u2018", 0), mapper.TryMapWithCursor('\'', true, autoPairEnabled: false, isComposing: false));
        Assert.Equal(new PunctuationOutput("\u2019", 0), mapper.TryMapWithCursor('\'', true, autoPairEnabled: false, isComposing: false));
    }

    [Fact]
    public void UserSettings_ClampsRecentSymbolsAndClonesNewFields()
    {
        var defaults = new UserSettings();
        Assert.False(defaults.AutoPairPunctuation);
        Assert.False(defaults.SnippetsInEnglishMode);
        Assert.NotNull(defaults.RecentSymbols);
        Assert.Empty(defaults.RecentSymbols);
        Assert.Equal(24, UserSettings.MaxRecentSymbols);

        // Null RecentSymbols is initialized safely on Clone and Clamp.
        var nullListSettings = new UserSettings { RecentSymbols = null! };
        var clonedFromNull = nullListSettings.Clone();
        Assert.NotNull(clonedFromNull.RecentSymbols);
        Assert.Empty(clonedFromNull.RecentSymbols);

        nullListSettings.Clamp();
        Assert.NotNull(nullListSettings.RecentSymbols);
        Assert.Empty(nullListSettings.RecentSymbols);

        // Deduplicates, strips null/whitespace/empty elements, preserves order, and truncates to MaxRecentSymbols.
        var rawSymbols = new List<string> { null!, "★", "", "   ", null!, "★", "→", "☆", "→" };
        rawSymbols.AddRange(Enumerable.Range(0, 35).Select(i => $"S{i}"));

        var settings = new UserSettings
        {
            AutoPairPunctuation = true,
            SnippetsInEnglishMode = true,
            RecentSymbols = rawSymbols
        };

        settings.Clamp();
        var clone = settings.Clone();

        Assert.Equal(UserSettings.MaxRecentSymbols, settings.RecentSymbols.Count);
        Assert.Equal("★", settings.RecentSymbols[0]);
        Assert.Equal("→", settings.RecentSymbols[1]);
        Assert.Equal("☆", settings.RecentSymbols[2]);
        Assert.Equal("S0", settings.RecentSymbols[3]);
        Assert.Equal(settings.RecentSymbols.Count, settings.RecentSymbols.Distinct(StringComparer.Ordinal).Count());

        Assert.True(clone.AutoPairPunctuation);
        Assert.True(clone.SnippetsInEnglishMode);
        Assert.Equal(settings.RecentSymbols, clone.RecentSymbols);
        Assert.NotSame(settings.RecentSymbols, clone.RecentSymbols);
    }

    [Fact]
    public void InputResult_DefaultsCursorLeftStepsToZeroAndPreservesCustomValues()
    {
        Assert.True(Enum.IsDefined(MatchKind.Utility));

        var passThroughDefault = InputResult.PassThrough(
            InputLanguageMode.Chinese,
            ChineseScriptMode.Simplified,
            CandidateDisplayMode.Learning,
            cnPunct: true);
        Assert.Equal(0, passThroughDefault.CursorLeftSteps);

        var passThroughCustom = InputResult.PassThrough(
            InputLanguageMode.Chinese,
            ChineseScriptMode.Simplified,
            CandidateDisplayMode.Learning,
            cnPunct: true,
            cursorLeftSteps: 3);
        Assert.Equal(3, passThroughCustom.CursorLeftSteps);

        var defaultResult = new InputResult(
            Handled: true,
            CommitText: "（）",
            ShowPopup: false,
            CompositionDisplay: string.Empty,
            PendingCommittedText: string.Empty,
            PageCandidates: Array.Empty<Candidate>(),
            SelectedIndexOnPage: 0,
            CurrentPage: 0,
            TotalPages: 0,
            StateFlagsChanged: false,
            LanguageMode: InputLanguageMode.Chinese,
            ScriptMode: ChineseScriptMode.Simplified,
            DisplayMode: CandidateDisplayMode.Learning,
            ChinesePunctuation: true);
        Assert.Equal(0, defaultResult.CursorLeftSteps);

        var cursorResult = defaultResult with { CursorLeftSteps = 1 };
        Assert.Equal(1, cursorResult.CursorLeftSteps);
    }
}

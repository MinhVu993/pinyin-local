using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class SnippetExpanderTests
{
    private static readonly DateTimeOffset SampleNow = new(2026, 3, 5, 8, 7, 0, TimeSpan.FromHours(7));

    // -------------------------------------------------------------------------
    // Date / Time tokens & Case-insensitivity
    // -------------------------------------------------------------------------

    [Fact]
    public void Expand_ReplacesAllDateAndTimeTokensCaseInsensitively()
    {
        var template = "{date} | {DATE_VN} | {Date_Cn} | {TiMe}";

        var result = SnippetExpander.Expand(template, SampleNow, ChineseScriptMode.Simplified);

        Assert.Equal("2026-03-05 | 05/03/2026 | 2026年3月5日 | 08:07", result.Text);
        Assert.Equal(0, result.CursorLeftSteps);
    }

    [Fact]
    public void Expand_DateCnHandlesDoubleDigitMonthAndDayAnd24HourTime()
    {
        var now = new DateTimeOffset(2026, 12, 25, 19, 45, 0, TimeSpan.Zero);

        var result = SnippetExpander.Expand("{date_cn} {time}", now, ChineseScriptMode.Simplified);

        Assert.Equal("2026年12月25日 19:45", result.Text);
    }

    [Fact]
    public void Expand_EmptyOrNullTemplate_ReturnsEmptyWithoutCallingClipboard()
    {
        var calls = 0;
        Func<string?> provider = () => { calls++; return "clip"; };

        var empty = SnippetExpander.Expand(string.Empty, SampleNow, ChineseScriptMode.Simplified, clipboardProvider: provider);
        var nullResult = SnippetExpander.Expand(null!, SampleNow, ChineseScriptMode.Simplified, clipboardProvider: provider);

        Assert.Equal(string.Empty, empty.Text);
        Assert.Equal(0, empty.CursorLeftSteps);
        Assert.Equal(string.Empty, nullResult.Text);
        Assert.Equal(0, nullResult.CursorLeftSteps);
        Assert.Equal(0, calls);
    }

    // -------------------------------------------------------------------------
    // Line endings, Unknown tokens & Nested braces
    // -------------------------------------------------------------------------

    [Fact]
    public void Expand_NormalizesCrLfAndCrToLf()
    {
        var result = SnippetExpander.Expand("A\r\nB\rC\nD", SampleNow, ChineseScriptMode.Simplified);

        Assert.Equal("A\nB\nC\nD", result.Text);
    }

    [Fact]
    public void Expand_PreservesUnknownTokensAndHandlesNestedAndUnclosedBraces()
    {
        var template = "Keep {foo} and {} and {unclosed and {{date}} and {abc{time}";

        var result = SnippetExpander.Expand(template, SampleNow, ChineseScriptMode.Simplified);

        Assert.Equal("Keep {foo} and {} and {unclosed and {2026-03-05} and {abc08:07", result.Text);
    }

    // -------------------------------------------------------------------------
    // Clipboard: lazy, single-call, single-pass, exception-safe, surrogate-safe cap
    // -------------------------------------------------------------------------

    [Fact]
    public void Expand_ClipboardProviderIsNotCalledWhenTokenAbsent()
    {
        var calls = 0;
        var result = SnippetExpander.Expand(
            "Hello {date}",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => { calls++; return "secret"; });

        Assert.Equal("Hello 2026-03-05", result.Text);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Expand_ClipboardProviderCalledOnceForMultipleTokensAndNormalizesLineEndings()
    {
        var calls = 0;
        var result = SnippetExpander.Expand(
            "[{clipboard}]-[{CLIPBOARD}]",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => { calls++; return "a\r\nb\rc"; });

        Assert.Equal("[a\nb\nc]-[a\nb\nc]", result.Text);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Expand_ClipboardTextIsNeverReScannedForTokens()
    {
        var result = SnippetExpander.Expand(
            "Paste: {clipboard}",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => "{date} {time} {cursor} {clipboard}");

        Assert.Equal("Paste: {date} {time} {cursor} {clipboard}", result.Text);
        Assert.Equal(0, result.CursorLeftSteps);
    }

    [Fact]
    public void Expand_ClipboardProviderThrowingOrReturningNull_SubstitutesEmptyString()
    {
        var fromThrow = SnippetExpander.Expand(
            "A{clipboard}B",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => throw new InvalidOperationException("clipboard busy"));

        var fromNull = SnippetExpander.Expand(
            "A{clipboard}B",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => null);

        var fromNoProvider = SnippetExpander.Expand(
            "A{clipboard}B",
            SampleNow,
            ChineseScriptMode.Simplified);

        Assert.Equal("AB", fromThrow.Text);
        Assert.Equal("AB", fromNull.Text);
        Assert.Equal("AB", fromNoProvider.Text);
    }

    [Fact]
    public void Expand_ClipboardTruncatesAtMaxLengthWithoutSplittingSurrogatePair()
    {
        Assert.Equal(2000, SnippetExpander.MaxClipboardLength);

        var plainLong = new string('x', 2500);
        var plainResult = SnippetExpander.Expand(
            "{clipboard}",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => plainLong);
        Assert.Equal(2000, plainResult.Text.Length);

        // 'a' (1 char) + 1000 emoji (2000 chars) = 2001 chars -> index 1999 is a high surrogate!
        var surrogateBoundary = "a" + string.Concat(Enumerable.Repeat("😀", 1000));
        var surrogateResult = SnippetExpander.Expand(
            "{clipboard}",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => surrogateBoundary);

        Assert.Equal(1999, surrogateResult.Text.Length);
        Assert.False(char.IsHighSurrogate(surrogateResult.Text[^1]));
        Assert.True(char.IsLowSurrogate(surrogateResult.Text[^1]));
    }

    // -------------------------------------------------------------------------
    // Cursor placement & grapheme counting
    // -------------------------------------------------------------------------

    [Fact]
    public void Expand_CursorSplitsAtFirstOccurrenceRemovesSubsequentAndCountsTextElements()
    {
        var atEnd = SnippetExpander.Expand("Hello {cursor}", SampleNow, ChineseScriptMode.Simplified);
        Assert.Equal("Hello ", atEnd.Text);
        Assert.Equal(0, atEnd.CursorLeftSteps);

        var inMiddle = SnippetExpander.Expand("A{cursor}B{CURSOR}C", SampleNow, ChineseScriptMode.Simplified);
        Assert.Equal("ABC", inMiddle.Text);
        Assert.Equal(2, inMiddle.CursorLeftSteps);

        // Surrogate pairs (emoji + CJK Ext-B) and combining accent each count as 1 text element
        var graphemes = SnippetExpander.Expand("Hi {cursor}😀𠀀e\u0302中", SampleNow, ChineseScriptMode.Simplified);
        Assert.Equal("Hi 😀𠀀e\u0302中", graphemes.Text);
        Assert.Equal(4, graphemes.CursorLeftSteps);

        // Cursor at very start and cursor alone
        var atStart = SnippetExpander.Expand("{cursor}abc", SampleNow, ChineseScriptMode.Simplified);
        Assert.Equal("abc", atStart.Text);
        Assert.Equal(3, atStart.CursorLeftSteps);

        var alone = SnippetExpander.Expand("{cursor}", SampleNow, ChineseScriptMode.Simplified);
        Assert.Equal(string.Empty, alone.Text);
        Assert.Equal(0, alone.CursorLeftSteps);
    }

    [Fact]
    public void Expand_TokensAfterCursorExpandIntoSuffixAndAreCountedInCursorLeftSteps()
    {
        var result = SnippetExpander.Expand(
            "Prefix:{cursor} {date} {time} {clipboard}",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => "OK😀");

        // Suffix is " 2026-03-05 08:07 OK😀" -> 1 + 10 + 1 + 5 + 1 + 2 + 1 (emoji) = 21 text elements
        Assert.Equal("Prefix: 2026-03-05 08:07 OK😀", result.Text);
        Assert.Equal(21, result.CursorLeftSteps);
    }

    [Fact]
    public void Expand_ClipboardWithCrLfAndSurrogateAtCapBoundary_NormalizesAndClampsBoundedly()
    {
        // "a\r\n" -> 2 chars ("a\n"), + 1997 'x' -> 1999 chars, + "😀" -> index 1999 is high surrogate, must clamp to 1999
        var raw = "a\r\n" + new string('x', 1997) + "😀" + new string('z', 5000);
        var result = SnippetExpander.Expand(
            "{clipboard}",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => raw);

        Assert.Equal(1999, result.Text.Length);
        Assert.StartsWith("a\nx", result.Text, StringComparison.Ordinal);
        Assert.Equal('x', result.Text[^1]);
    }

    // -------------------------------------------------------------------------
    // Script conversion (Traditional / Simplified / Custom converter)
    // -------------------------------------------------------------------------

    [Fact]
    public void Expand_ConvertsBeforeAndAfterCursorIndependentlyWithScriptConverter()
    {
        var realConverter = new ScriptConverter();
        var template = "会议时间：{date_cn} {time}\n会议主题：{cursor}产品报价";

        var trad = SnippetExpander.Expand(template, SampleNow, ChineseScriptMode.Traditional, realConverter);

        Assert.Equal("會議時間：2026年3月5日 08:07\n會議主題：產品報價", trad.Text);
        Assert.Equal(4, trad.CursorLeftSteps);

        var simp = SnippetExpander.Expand(template, SampleNow, ChineseScriptMode.Simplified, realConverter);
        Assert.Equal("会议时间：2026年3月5日 08:07\n会议主题：产品报价", simp.Text);
        Assert.Equal(4, simp.CursorLeftSteps);
    }

    [Fact]
    public void Expand_ComputesCursorLeftStepsFromConvertedAfterPart()
    {
        var converter = new TrackingStubConverter(part => part == "ab" ? "xyz" : part);

        var result = SnippetExpander.Expand("pre{cursor}ab", SampleNow, ChineseScriptMode.Traditional, converter);

        Assert.Equal("prexyz", result.Text);
        Assert.Equal(3, result.CursorLeftSteps);
        Assert.Equal(new[] { "pre", "ab" }, converter.ConvertedParts);
    }

    // -------------------------------------------------------------------------
    // FormatPreview
    // -------------------------------------------------------------------------

    [Fact]
    public void FormatPreview_InsertsCursorMarkerAtFirstCursorAfterExpansionAndScriptConversion()
    {
        var realConverter = new ScriptConverter();

        var withCursor = SnippetExpander.FormatPreview(
            "会议主题：{cursor}测试{cursor}内容",
            SampleNow,
            ChineseScriptMode.Traditional,
            realConverter);
        Assert.Equal("會議主題：│測試內容", withCursor);

        var customMarker = SnippetExpander.FormatPreview(
            "Hi {cursor}there",
            SampleNow,
            ChineseScriptMode.Simplified,
            cursorMarker: "|");
        Assert.Equal("Hi |there", customMarker);

        var withoutCursor = SnippetExpander.FormatPreview(
            "日期：{date}",
            SampleNow,
            ChineseScriptMode.Simplified);
        Assert.Equal("日期：2026-03-05", withoutCursor);

        // Clipboard containing {cursor} must NOT inject a cursor marker
        var fromClipboard = SnippetExpander.FormatPreview(
            "Clip: {clipboard}",
            SampleNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => "a{cursor}b");
        Assert.Equal("Clip: a{cursor}b", fromClipboard);
    }

    // -------------------------------------------------------------------------
    // BuildSingleLineSnippetPreview
    // -------------------------------------------------------------------------

    [Fact]
    public void BuildSingleLineSnippetPreview_RemovesCursorReplacesNewlinesTrimsAndTruncatesSafely()
    {
        Assert.Equal(string.Empty, SnippetExpander.BuildSingleLineSnippetPreview(""));
        Assert.Equal(string.Empty, SnippetExpander.BuildSingleLineSnippetPreview("  {cursor}  "));

        var multiline = "  会议时间：{date_cn}\r\n会议主题：{CURSOR}\r备注：{cursor}说明  ";
        var single = SnippetExpander.BuildSingleLineSnippetPreview(multiline, maxChars: 100);
        Assert.Equal("会议时间：{date_cn} ↵ 会议主题： ↵ 备注：说明", single);

        // Exact length / truncation with ellipsis
        var truncated = SnippetExpander.BuildSingleLineSnippetPreview("0123456789ABCDEF", maxChars: 10);
        Assert.Equal("012345678…", truncated);
        Assert.Equal(10, truncated.Length);

        // Surrogate pair at truncation boundary must not split
        // "a" (1) + "😀" (2) + "😀" (2) + "😀" (2) = 7 chars. maxChars=5 -> prefix budget 4 -> index 3 is high surrogate -> cut to 3 ("a😀") + "…" = 4 chars
        var emojiPreview = SnippetExpander.BuildSingleLineSnippetPreview("a😀😀😀", maxChars: 5);
        Assert.Equal("a😀…", emojiPreview);
        Assert.False(char.IsHighSurrogate(emojiPreview[^2]));

        // Edge cases: null content, tiny maxChars, leading surrogate pair
        Assert.Equal(string.Empty, SnippetExpander.BuildSingleLineSnippetPreview(null!));
        Assert.Equal(string.Empty, SnippetExpander.BuildSingleLineSnippetPreview("hello", maxChars: 0));
        Assert.Equal("…", SnippetExpander.BuildSingleLineSnippetPreview("hello", maxChars: 1));
        Assert.Equal("…", SnippetExpander.BuildSingleLineSnippetPreview("😀xyz", maxChars: 2));
    }

    private sealed class TrackingStubConverter(Func<string, string> transform) : IScriptConverter
    {
        public List<string> ConvertedParts { get; } = new();

        public string Convert(string text, ChineseScriptMode mode)
        {
            ConvertedParts.Add(text);
            return transform(text);
        }

        public string ConvertFromAny(string text, ChineseScriptMode targetMode) => transform(text);
    }
}

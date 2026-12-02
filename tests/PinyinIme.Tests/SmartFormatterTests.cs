using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class SmartFormatterTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 8, 30, 15, TimeSpan.FromHours(7));
    private readonly SmartFormatter _formatter = new();

    [Fact]
    public void FormatDefaultHints_ReturnsConciseDateAndTimeHintsForBothScripts()
    {
        var simplified = _formatter.FormatDefaultHints(FixedNow, ChineseScriptMode.Simplified);
        var simplifiedTexts = simplified.Select(c => c.DisplayText).ToList();

        Assert.Contains("2026年12月2日", simplifiedTexts);
        Assert.Contains("2026-12-02", simplifiedTexts);
        Assert.Contains("08:30", simplifiedTexts);
        Assert.Contains("08时30分", simplifiedTexts);
        AssertUtilityCandidateInvariants(simplified);

        var traditional = _formatter.FormatDefaultHints(FixedNow, ChineseScriptMode.Traditional);
        var traditionalTexts = traditional.Select(c => c.DisplayText).ToList();

        Assert.Contains("2026年12月2日", traditionalTexts);
        Assert.Contains("2026-12-02", traditionalTexts);
        Assert.Contains("08:30", traditionalTexts);
        Assert.Contains("08時30分", traditionalTexts);
        AssertUtilityCandidateInvariants(traditional);
    }

    [Theory]
    [InlineData("rq")]
    [InlineData("date")]
    [InlineData("ngay")]
    [InlineData("today")]
    [InlineData("RQ")]
    [InlineData(" Date ")]
    public void DateKeywords_ProduceChineseHanziWeekdayIsoAndVietnameseDates(string keyword)
    {
        var results = _formatter.Format(keyword, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains("2026年12月2日", texts);
        Assert.Contains("二〇二六年十二月二日", texts);
        Assert.Contains("2026年12月2日 星期三", texts);
        Assert.Contains("2026-12-02", texts);
        Assert.Contains("02/12/2026", texts);
        AssertUtilityCandidateInvariants(results, expectedPinyinPlain: keyword.Trim().ToLowerInvariant());
    }

    [Theory]
    [InlineData("sj")]
    [InlineData("time")]
    [InlineData("gio")]
    [InlineData("now")]
    [InlineData("SJ")]
    [InlineData(" Time ")]
    public void TimeKeywords_ProduceFormattedTimesInSimplifiedAndTraditional(string keyword)
    {
        var simplified = _formatter.Format(keyword, FixedNow, ChineseScriptMode.Simplified);
        var simplifiedTexts = simplified.Select(c => c.DisplayText).ToList();

        Assert.Contains("08:30", simplifiedTexts);
        Assert.Contains("08:30:15", simplifiedTexts);
        Assert.Contains("08时30分", simplifiedTexts);
        Assert.Contains("上午8点30分", simplifiedTexts);
        AssertUtilityCandidateInvariants(simplified, expectedPinyinPlain: keyword.Trim().ToLowerInvariant());

        var traditional = _formatter.Format(keyword, FixedNow, ChineseScriptMode.Traditional);
        var traditionalTexts = traditional.Select(c => c.DisplayText).ToList();

        Assert.Contains("08:30", traditionalTexts);
        Assert.Contains("08:30:15", traditionalTexts);
        Assert.Contains("08時30分", traditionalTexts);
        Assert.Contains("上午8點30分", traditionalTexts);
        AssertUtilityCandidateInvariants(traditional, expectedPinyinPlain: keyword.Trim().ToLowerInvariant());
    }

    [Theory]
    [InlineData(0, 5, "上午12点05分", "上午12點05分")]
    [InlineData(11, 59, "上午11点59分", "上午11點59分")]
    [InlineData(12, 0, "下午12点00分", "下午12點00分")]
    [InlineData(14, 30, "下午2点30分", "下午2點30分")]
    [InlineData(23, 45, "下午11点45分", "下午11點45分")]
    public void TimeKeywords_Format12HourClockAcrossMidnightNoonAndAfternoon(
        int hour, int minute, string expectedSimplified, string expectedTraditional)
    {
        var moment = new DateTimeOffset(2026, 12, 2, hour, minute, 0, TimeSpan.FromHours(7));

        var simplified = _formatter.Format("sj", moment, ChineseScriptMode.Simplified);
        Assert.Contains(simplified, c => c.DisplayText == expectedSimplified);

        var traditional = _formatter.Format("sj", moment, ChineseScriptMode.Traditional);
        Assert.Contains(traditional, c => c.DisplayText == expectedTraditional);
    }

    [Theory]
    [InlineData("2026.12.2", "2026年12月2日", "二〇二六年十二月二日", "2026年12月2日 星期三", "02/12/2026")]
    [InlineData("2026-12-2", "2026年12月2日", "二〇二六年十二月二日", "2026年12月2日 星期三", "02/12/2026")]
    [InlineData("2026/12/2", "2026年12月2日", "二〇二六年十二月二日", "2026年12月2日 星期三", "02/12/2026")]
    [InlineData("2024.2.29", "2024年2月29日", "二〇二四年二月二十九日", "2024年2月29日 星期四", "29/02/2024")]
    [InlineData("2026.01.10", "2026年1月10日", "二〇二六年一月十日", "2026年1月10日 星期六", "10/01/2026")]
    [InlineData("2000.10.20", "2000年10月20日", "二〇〇〇年十月二十日", "2000年10月20日 星期五", "20/10/2000")]
    [InlineData("2026.08.31", "2026年8月31日", "二〇二六年八月三十一日", "2026年8月31日 星期一", "31/08/2026")]
    public void ExplicitDate_ValidDatesEmitAllFormattedVariants(
        string input, string expectedCn, string expectedHanzi, string expectedWeekday, string expectedVn)
    {
        var results = _formatter.Format(input, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains(expectedCn, texts);
        Assert.Contains(expectedHanzi, texts);
        Assert.Contains(expectedWeekday, texts);
        Assert.Contains(expectedVn, texts);
        AssertUtilityCandidateInvariants(results, expectedPinyinPlain: input);
    }

    [Fact]
    public void ExplicitDate_WithHyphenOrSlash_AlsoOffersArithmeticCandidates()
    {
        var hyphenResults = _formatter.Format("2026-12-2", FixedNow, ChineseScriptMode.Simplified);
        var hyphenTexts = hyphenResults.Select(c => c.DisplayText).ToList();
        Assert.Contains("2026年12月2日", hyphenTexts);
        Assert.Contains("2012", hyphenTexts);
        Assert.Contains("2026-12-2=2012", hyphenTexts);

        var slashResults = _formatter.Format("2026/12/2", FixedNow, ChineseScriptMode.Simplified);
        var slashTexts = slashResults.Select(c => c.DisplayText).ToList();
        Assert.Contains("2026年12月2日", slashTexts);
        Assert.Contains("84.416667", slashTexts);
        Assert.Contains("2026/12/2=84.416667", slashTexts);
    }

    [Theory]
    [InlineData("2026.2.30")]
    [InlineData("2026.2.29")]
    [InlineData("2026.13.1")]
    [InlineData("2026.0.10")]
    [InlineData("2026.1.0")]
    [InlineData("0999.1.1")]
    public void ExplicitDate_InvalidCalendarDatesSafelyReturnEmpty(string input)
    {
        var results = _formatter.Format(input, FixedNow, ChineseScriptMode.Simplified);
        Assert.Empty(results);
    }

    [Fact]
    public void ExplicitDate_InvalidHyphenDateStillEvaluatesArithmeticWithoutBogusDate()
    {
        var results = _formatter.Format("2026-2-30", FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.DoesNotContain(texts, t => t.Contains("年2月30日", StringComparison.Ordinal));
        Assert.Contains("1994", texts);
        Assert.Contains("2026-2-30=1994", texts);
    }

    [Fact]
    public void ExplicitDate_MixedSeparatorsAreNotTreatedAsDate()
    {
        var results = _formatter.Format("2026-12/2", FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.DoesNotContain(texts, t => t.Contains("2026年12月2日", StringComparison.Ordinal));
        Assert.Contains("2020", texts);
        Assert.Contains("2026-12/2=2020", texts);
    }

    [Theory]
    [InlineData("0", "零", "零元整")]
    [InlineData("10", "十", "壹拾元整")]
    [InlineData("15", "十五", "壹拾伍元整")]
    [InlineData("105", "一百零五", "壹佰零伍元整")]
    [InlineData("110", "一百一十", "壹佰壹拾元整")]
    [InlineData("1005", "一千零五", "壹仟零伍元整")]
    [InlineData("1010", "一千零一十", "壹仟零壹拾元整")]
    [InlineData("1234", "一千二百三十四", "壹仟贰佰叁拾肆元整")]
    [InlineData("10000", "一万", "壹万元整")]
    [InlineData("10005", "一万零五", "壹万零伍元整")]
    [InlineData("100000", "十万", "壹拾万元整")]
    [InlineData("100010", "十万零一十", "壹拾万零壹拾元整")]
    [InlineData("100000000", "一亿", "壹亿元整")]
    [InlineData("100000005", "一亿零五", "壹亿零伍元整")]
    [InlineData("100001000", "一亿零一千", "壹亿零壹仟元整")]
    [InlineData("100010005", "一亿零一万零五", "壹亿零壹万零伍元整")]
    [InlineData("100100000", "一亿零一十万", "壹亿零壹拾万元整")]
    [InlineData("1000000000", "十亿", "壹拾亿元整")]
    [InlineData("123456789", "一亿二千三百四十五万六千七百八十九", "壹亿贰仟叁佰肆拾伍万陆仟柒佰捌拾玖元整")]
    [InlineData("1234.56", "一千二百三十四点五六", "壹仟贰佰叁拾肆元伍角陆分")]
    [InlineData("10.05", "十点零五", "壹拾元零伍分")]
    [InlineData("1234.5", "一千二百三十四点五", "壹仟贰佰叁拾肆元伍角整")]
    [InlineData("0.5", "零点五", "伍角整")]
    [InlineData("0.05", "零点零五", "伍分")]
    [InlineData("0.56", "零点五六", "伍角陆分")]
    [InlineData("0.00", "零点零零", "零元整")]
    public void Numbers_ProduceLowercaseChineseAndSimplifiedFinancialUppercase(
        string input, string expectedLower, string expectedUpper)
    {
        var results = _formatter.Format(input, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains(expectedLower, texts);
        Assert.Contains(expectedUpper, texts);
        AssertUtilityCandidateInvariants(results, expectedPinyinPlain: input);
    }

    [Theory]
    [InlineData("0", "零", "零圓整")]
    [InlineData("10000", "一萬", "壹萬圓整")]
    [InlineData("100000000", "一億", "壹億圓整")]
    [InlineData("10.05", "十點零五", "壹拾圓零伍分")]
    [InlineData("1234.56", "一千二百三十四點五六", "壹仟貳佰參拾肆圓伍角陸分")]
    public void Numbers_TraditionalModeUsesTraditionalUnitsAndFinancialDigits(
        string input, string expectedLower, string expectedUpper)
    {
        var results = _formatter.Format(input, FixedNow, ChineseScriptMode.Traditional);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains(expectedLower, texts);
        Assert.Contains(expectedUpper, texts);
        AssertUtilityCandidateInvariants(results, expectedPinyinPlain: input);
    }

    [Theory]
    [InlineData("1234", "1,234", "¥1,234", "1.234 ₫")]
    [InlineData("1234.5", "1,234.5", "¥1,234.50", "1.234,5 ₫")]
    [InlineData("1234.56", "1,234.56", "¥1,234.56", "1.234,56 ₫")]
    [InlineData("100000000", "100,000,000", "¥100,000,000", "100.000.000 ₫")]
    public void CurrencyAndGroupedFormatting_IncludesGroupedRmbAndVndFormats(
        string input, string expectedGrouped, string expectedRmb, string expectedVnd)
    {
        var results = _formatter.Format(input, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains(expectedGrouped, texts);
        Assert.Contains(expectedRmb, texts);
        Assert.Contains(expectedVnd, texts);
    }

    [Theory]
    [InlineData("2026", "二〇二六")]
    [InlineData("1234", "一二三四")]
    [InlineData("0007", "〇〇〇七")]
    public void FourDigitInteger_IncludesDigitByDigitChineseReading(string input, string expectedDigits)
    {
        var results = _formatter.Format(input, FixedNow, ChineseScriptMode.Simplified);
        Assert.Contains(results, c => c.DisplayText == expectedDigits);
    }

    [Fact]
    public void NonFourDigitInteger_DoesNotEmitFourDigitCodeReading()
    {
        var results = _formatter.Format("123", FixedNow, ChineseScriptMode.Simplified);
        Assert.DoesNotContain(results, c => c.DisplayText == "一二三");
    }

    [Fact]
    public void NumberBoundaries_MaxIntegerAndRoundingEdgeHandledSafely()
    {
        var maxInt = _formatter.Format("999999999999", FixedNow, ChineseScriptMode.Simplified);
        Assert.Contains(maxInt, c => c.DisplayText == "九千九百九十九亿九千九百九十九万九千九百九十九");
        Assert.Contains(maxInt, c => c.DisplayText == "999,999,999,999");

        // Integer part is within bound, but rounding to 2 decimals overflows into 1_000_000_000_000: must not throw.
        var roundingEdge = _formatter.Format("999999999999.999", FixedNow, ChineseScriptMode.Simplified);
        Assert.Contains(roundingEdge, c => c.DisplayText == "九千九百九十九亿九千九百九十九万九千九百九十九点九九九");

        // Above max integer or above 6 fractional digits -> safely empty.
        Assert.Empty(_formatter.Format("1000000000000", FixedNow, ChineseScriptMode.Simplified));
        Assert.Empty(_formatter.Format("1.1234567", FixedNow, ChineseScriptMode.Simplified));
    }

    [Theory]
    [InlineData("2+3*4", "14", "2+3*4=14", "十四")]
    [InlineData("(12+8)/5", "4", "(12+8)/5=4", "四")]
    [InlineData("10-3.5", "6.5", "10-3.5=6.5", "六点五")]
    [InlineData(" 2 + 3 * 4 ", "14", "2+3*4=14", "十四")]
    [InlineData("10/3", "3.333333", "10/3=3.333333", "三点三三三三三三")]
    [InlineData("1.50+2.50", "4", "1.50+2.50=4", "四")]
    [InlineData("10+(-3)", "7", "10+(-3)=7", "七")]
    [InlineData("10-(-3)", "13", "10-(-3)=13", "十三")]
    [InlineData("-0+0", "0", "-0+0=0", "零")]
    public void ArithmeticExpressions_RespectPrecedenceParenthesesAndEmitChineseReading(
        string expr, string expectedVal, string expectedEq, string expectedChinese)
    {
        var results = _formatter.Format(expr, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains(expectedVal, texts);
        Assert.Contains(expectedEq, texts);
        Assert.Contains(expectedChinese, texts);
        AssertUtilityCandidateInvariants(results, expectedPinyinPlain: expr.Trim().ToLowerInvariant());
    }

    [Theory]
    [InlineData("-5+3", "-2", "-5+3=-2")]
    [InlineData("-(2+3)", "-5", "-(2+3)=-5")]
    [InlineData("(-5)*2", "-10", "(-5)*2=-10")]
    [InlineData("2*(-3)", "-6", "2*(-3)=-6")]
    public void ArithmeticExpressions_SupportUnaryMinusAndSkipChineseReadingForNegativeResults(
        string expr, string expectedVal, string expectedEq)
    {
        var results = _formatter.Format(expr, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Equal(2, results.Count);
        Assert.Equal(expectedVal, texts[0]);
        Assert.Equal(expectedEq, texts[1]);
        AssertUtilityCandidateInvariants(results, expectedPinyinPlain: expr);
    }

    [Fact]
    public void ArithmeticExpressions_TraditionalModeUsesTraditionalChineseReading()
    {
        var results = _formatter.Format("10-3.5", FixedNow, ChineseScriptMode.Traditional);
        Assert.Contains(results, c => c.DisplayText == "六點五");
    }

    [Fact]
    public void ArithmeticExpressions_ResultAboveChineseRangeSkipsChineseReadingSafely()
    {
        var results = _formatter.Format("2000000000000*2", FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Equal(2, results.Count);
        Assert.Equal("4000000000000", texts[0]);
        Assert.Equal("2000000000000*2=4000000000000", texts[1]);
        AssertUtilityCandidateInvariants(results, expectedPinyinPlain: "2000000000000*2");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("hello")]
    [InlineData("5/0")]
    [InlineData("10/(2-2)")]
    [InlineData("2++3")]
    [InlineData("2--3")]
    [InlineData("2+-3")]
    [InlineData("--5")]
    [InlineData("(1+2")]
    [InlineData("1+2)")]
    [InlineData("()")]
    [InlineData("(1+2)(3+4)")]
    [InlineData("1 2+3")]
    [InlineData("5.+1")]
    [InlineData(".5+1")]
    [InlineData("-5")]
    [InlineData("(5)")]
    [InlineData("999999999999999999")]
    [InlineData("99999999999999999999999999999*99999999999999999999999999999")]
    public void MalformedOverflowOrEmptyInput_NeverThrowsAndReturnsEmpty(string input)
    {
        var results = _formatter.Format(input, FixedNow, ChineseScriptMode.Simplified);
        Assert.NotNull(results);
        Assert.Empty(results);
    }

    [Fact]
    public void NullInputAndExcessiveNestingDepth_NeverThrowAndReturnEmpty()
    {
        Assert.Empty(_formatter.Format(null!, FixedNow, ChineseScriptMode.Simplified));

        var deepExpr = new string('(', 40) + "1+1" + new string(')', 40);
        Assert.Empty(_formatter.Format(deepExpr, FixedNow, ChineseScriptMode.Simplified));
    }

    private static void AssertUtilityCandidateInvariants(
        IReadOnlyList<Candidate> candidates,
        string? expectedPinyinPlain = null)
    {
        Assert.NotEmpty(candidates);

        var seenDisplayTexts = new HashSet<string>(StringComparer.Ordinal);
        var previousScore = double.PositiveInfinity;

        foreach (var candidate in candidates)
        {
            Assert.Equal(MatchKind.Utility, candidate.Kind);
            Assert.Equal(candidate.DisplayText, candidate.SimplifiedText);
            Assert.Equal(string.Empty, candidate.HanViet);
            Assert.Equal(1, candidate.ConsumedSyllables);
            Assert.False(string.IsNullOrWhiteSpace(candidate.DisplayText));
            Assert.False(string.IsNullOrWhiteSpace(candidate.PinyinPlain));
            Assert.False(string.IsNullOrWhiteSpace(candidate.PinyinTone));
            Assert.False(string.IsNullOrWhiteSpace(candidate.MeaningVi));
            Assert.True(seenDisplayTexts.Add(candidate.DisplayText), $"Duplicate DisplayText: {candidate.DisplayText}");
            Assert.True(candidate.Score < previousScore, $"Scores must be strictly descending: {candidate.Score} after {previousScore}");
            previousScore = candidate.Score;

            if (expectedPinyinPlain is not null)
            {
                Assert.Equal(expectedPinyinPlain, candidate.PinyinPlain);
            }
        }
    }
}

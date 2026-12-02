using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class CandidatePresentationTests
{
    private static Candidate MakeCandidate(
        string pinyinTone = "nǐ hǎo",
        string hanViet = "NHĨ HẢO",
        string meaningVi = "xin chào") =>
        new(
            SimplifiedText: "你好",
            DisplayText: "你好",
            PinyinPlain: "nihao",
            PinyinTone: pinyinTone,
            HanViet: hanViet,
            MeaningVi: meaningVi,
            ConsumedSyllables: 2,
            Score: 100.0,
            Kind: MatchKind.ExactFull);

    [Theory]
    [InlineData(true, true, true, "nǐ hǎo · NHĨ HẢO · xin chào")]
    [InlineData(true, true, false, "nǐ hǎo · NHĨ HẢO")]
    [InlineData(true, false, true, "nǐ hǎo · xin chào")]
    [InlineData(false, true, true, "NHĨ HẢO · xin chào")]
    [InlineData(true, false, false, "nǐ hǎo")]
    [InlineData(false, true, false, "NHĨ HẢO")]
    [InlineData(false, false, true, "xin chào")]
    [InlineData(false, false, false, "")]
    public void FormatGloss_RespectsAllToggleCombinations(
        bool showPinyin,
        bool showHanViet,
        bool showMeaning,
        string expected)
    {
        var candidate = MakeCandidate();
        var settings = new UserSettings
        {
            ShowPinyinTone = showPinyin,
            ShowHanViet = showHanViet,
            ShowVietnameseMeaning = showMeaning
        };

        var result = CandidateGlossFormatter.FormatGloss(candidate, settings);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("nǐ hǎo", "", "xin chào", "nǐ hǎo · xin chào")]
    [InlineData("   ", "NHĨ HẢO", "   ", "NHĨ HẢO")]
    [InlineData("", "", "xin chào", "xin chào")]
    [InlineData("nǐ hǎo", "   ", "", "nǐ hǎo")]
    [InlineData("", "  ", "\t", "")]
    [InlineData("  nǐ hǎo ", " NHĨ HẢO  ", " xin chào ", "nǐ hǎo · NHĨ HẢO · xin chào")]
    public void FormatGloss_SkipsEmptyOrWhitespaceFields_WithoutDuplicateOrDanglingSeparators(
        string pinyinTone,
        string hanViet,
        string meaningVi,
        string expected)
    {
        var candidate = MakeCandidate(pinyinTone, hanViet, meaningVi);
        var settings = new UserSettings
        {
            ShowPinyinTone = true,
            ShowHanViet = true,
            ShowVietnameseMeaning = true
        };

        var result = CandidateGlossFormatter.FormatGloss(candidate, settings);

        Assert.Equal(expected, result);
        Assert.DoesNotContain(" · · ", result);
        Assert.False(result.StartsWith(" · ", StringComparison.Ordinal));
        Assert.False(result.EndsWith(" · ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, true, true, "NHĨ HẢO · xin chào")]
    [InlineData(false, true, true, "NHĨ HẢO · xin chào")]
    [InlineData(true, true, false, "NHĨ HẢO")]
    [InlineData(true, false, true, "xin chào")]
    [InlineData(true, false, false, "")]
    [InlineData(false, false, false, "")]
    public void FormatSuffixGloss_ExcludesPinyinAndRespectsHanVietAndMeaningToggles(
        bool showPinyin,
        bool showHanViet,
        bool showMeaning,
        string expected)
    {
        var candidate = MakeCandidate();
        var settings = new UserSettings
        {
            ShowPinyinTone = showPinyin,
            ShowHanViet = showHanViet,
            ShowVietnameseMeaning = showMeaning
        };

        var result = CandidateGlossFormatter.FormatSuffixGloss(candidate, settings);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("", "xin chào", "xin chào")]
    [InlineData("   ", "xin chào", "xin chào")]
    [InlineData("NHĨ HẢO", "", "NHĨ HẢO")]
    [InlineData("NHĨ HẢO", "   ", "NHĨ HẢO")]
    [InlineData("", "  ", "")]
    [InlineData("  NHĨ HẢO ", " xin chào  ", "NHĨ HẢO · xin chào")]
    public void FormatSuffixGloss_HandlesEmptyOrWhitespaceFieldsCleanly(
        string hanViet,
        string meaningVi,
        string expected)
    {
        var candidate = MakeCandidate("nǐ hǎo", hanViet, meaningVi);
        var settings = new UserSettings
        {
            ShowPinyinTone = true,
            ShowHanViet = true,
            ShowVietnameseMeaning = true
        };

        var result = CandidateGlossFormatter.FormatSuffixGloss(candidate, settings);

        Assert.Equal(expected, result);
        Assert.DoesNotContain(" · · ", result);
    }
}

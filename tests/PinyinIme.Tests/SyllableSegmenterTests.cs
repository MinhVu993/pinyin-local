using Microsoft.Data.Sqlite;
using PinyinIme.Core.Models;
using PinyinIme.Core.Pinyin;
using Xunit;

namespace PinyinIme.Tests;

public sealed class SyllableSegmenterTests
{
    private readonly SyllableSegmenter _segmenter = new();

    private static string? TryFindDictionaryDb()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "pinyin.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            return null;
        }

        var dbPath = Path.Combine(dir.FullName, "data", "pinyin_dict.db");
        return File.Exists(dbPath) ? dbPath : null;
    }

    // -------------------------------------------------------------------------
    // SyllableSegmenter — full syllables
    // -------------------------------------------------------------------------

    [Fact]
    public void Segment_Nihao_ReturnsTwoFullSyllables()
    {
        var paths = _segmenter.Segment("nihao");

        Assert.NotEmpty(paths);
        var best = paths[0];
        Assert.Equal(2, best.FullSyllableCount);
        Assert.Equal(2, best.Tokens.Count);
        Assert.Equal(new SyllableToken("ni", false, 0, 2), best.Tokens[0]);
        Assert.Equal(new SyllableToken("hao", false, 2, 3), best.Tokens[1]);
    }

    [Fact]
    public void Segment_LongSentence_Woxiangqubeijing_ReturnsFiveFullSyllables()
    {
        var paths = _segmenter.Segment("woxiangqubeijing");

        Assert.NotEmpty(paths);
        var best = paths[0];
        Assert.Equal(5, best.FullSyllableCount);
        Assert.Equal(
            new[] { "wo", "xiang", "qu", "bei", "jing" },
            best.Tokens.Select(t => t.Text).ToArray());
        Assert.All(best.Tokens, t => Assert.False(t.IsInitialOnly));
        Assert.Equal(0, best.Tokens[0].StartIndex);
        Assert.Equal(2, best.Tokens[1].StartIndex);
        Assert.Equal(7, best.Tokens[2].StartIndex);
        Assert.Equal(9, best.Tokens[3].StartIndex);
        Assert.Equal(12, best.Tokens[4].StartIndex);
    }

    [Theory]
    [InlineData("lvse", new[] { "lv", "se" })]
    [InlineData("nvren", new[] { "nv", "ren" })]
    [InlineData("lüse", new[] { "lv", "se" })]
    [InlineData("nüren", new[] { "nv", "ren" })]
    [InlineData("shua", new[] { "shua" })]
    [InlineData("chuang", new[] { "chuang" })]
    public void Segment_UmlautAndStandardFullSyllables_SegmentsCorrectly(string input, string[] expected)
    {
        var paths = _segmenter.Segment(input);

        Assert.NotEmpty(paths);
        var best = paths[0];
        Assert.Equal(expected, best.Tokens.Select(t => t.Text).ToArray());
        Assert.Equal(expected.Length, best.FullSyllableCount);
        Assert.All(best.Tokens, t => Assert.False(t.IsInitialOnly));
    }

    [Fact]
    public void Segment_ApostropheForcesSyllableBoundary_XianVsXiApostropheAn()
    {
        var xianPaths = _segmenter.Segment("xian");
        Assert.NotEmpty(xianPaths);
        Assert.Equal(new[] { "xian" }, xianPaths[0].Tokens.Select(t => t.Text).ToArray());
        Assert.Equal(1, xianPaths[0].FullSyllableCount);

        var xiAnPaths = _segmenter.Segment("xi'an");
        Assert.NotEmpty(xiAnPaths);
        var best = xiAnPaths[0];
        Assert.Equal(2, best.FullSyllableCount);
        Assert.Equal(new SyllableToken("xi", false, 0, 2), best.Tokens[0]);
        Assert.Equal(new SyllableToken("an", false, 3, 2), best.Tokens[1]);
        Assert.DoesNotContain(xiAnPaths, p => p.Tokens.Count == 1 && p.Tokens[0].Text == "xian");
    }

    [Fact]
    public void Segment_MultipleLeadingAndTrailingApostrophes_HandledSafelyWithoutEmptyTokens()
    {
        var paths = _segmenter.Segment("'xi''an'");
        Assert.NotEmpty(paths);
        Assert.Equal(new[] { "xi", "an" }, paths[0].Tokens.Select(t => t.Text).ToArray());
        Assert.Equal(1, paths[0].Tokens[0].StartIndex);
        Assert.Equal(5, paths[0].Tokens[1].StartIndex);

        Assert.Empty(_segmenter.Segment("'''"));
    }

    [Fact]
    public void Segment_AmbiguousBoundary_PrefersLongerEarlierFullSyllableAndIncludesAlternative()
    {
        var paths = _segmenter.Segment("fangan", maxPaths: 4);

        Assert.True(paths.Count >= 2);
        Assert.Equal(new[] { "fang", "an" }, paths[0].Tokens.Select(t => t.Text).ToArray());
        Assert.Contains(paths, p => p.Tokens.Select(t => t.Text).SequenceEqual(new[] { "fan", "gan" }));
    }

    // -------------------------------------------------------------------------
    // SyllableSegmenter — initials, mixed & trailing partial prefixes
    // -------------------------------------------------------------------------

    [Fact]
    public void Segment_Nh_ReturnsInitialOnlyTokens()
    {
        var paths = _segmenter.Segment("nh");

        Assert.NotEmpty(paths);
        var best = paths[0];
        Assert.Equal(0, best.FullSyllableCount);
        Assert.Equal(2, best.Tokens.Count);
        Assert.Equal(new SyllableToken("n", true, 0, 1), best.Tokens[0]);
        Assert.Equal(new SyllableToken("h", true, 1, 1), best.Tokens[1]);
    }

    [Fact]
    public void Segment_Zg_ReturnsInitialOnlyTokens()
    {
        var paths = _segmenter.Segment("zg");

        Assert.NotEmpty(paths);
        var best = paths[0];
        Assert.Equal(0, best.FullSyllableCount);
        Assert.Equal(2, best.Tokens.Count);
        Assert.Equal(new SyllableToken("z", true, 0, 1), best.Tokens[0]);
        Assert.Equal(new SyllableToken("g", true, 1, 1), best.Tokens[1]);
    }

    [Fact]
    public void Segment_Zhg_PrefersDoubleInitialZhPlusG()
    {
        var paths = _segmenter.Segment("zhg");

        Assert.NotEmpty(paths);
        var best = paths[0];
        Assert.Equal(0, best.FullSyllableCount);
        Assert.Equal(2, best.Tokens.Count);
        Assert.Equal(new SyllableToken("zh", true, 0, 2), best.Tokens[0]);
        Assert.Equal(new SyllableToken("g", true, 2, 1), best.Tokens[1]);
    }

    [Fact]
    public void Segment_Nih_ReturnsMixedFullAndInitialToken()
    {
        var paths = _segmenter.Segment("nih");

        Assert.NotEmpty(paths);
        var best = paths[0];
        Assert.Equal(1, best.FullSyllableCount);
        Assert.Equal(2, best.Tokens.Count);
        Assert.Equal(new SyllableToken("ni", false, 0, 2), best.Tokens[0]);
        Assert.Equal(new SyllableToken("h", true, 2, 1), best.Tokens[1]);
    }

    [Fact]
    public void Segment_MidWordPartialInputs_ProducesSensibleTokens()
    {
        var beij = _segmenter.Segment("beij");
        Assert.NotEmpty(beij);
        Assert.Equal(new SyllableToken("bei", false, 0, 3), beij[0].Tokens[0]);
        Assert.Equal(new SyllableToken("j", true, 3, 1), beij[0].Tokens[1]);

        var qub = _segmenter.Segment("qub");
        Assert.NotEmpty(qub);
        Assert.Equal(new SyllableToken("qu", false, 0, 2), qub[0].Tokens[0]);
        Assert.Equal(new SyllableToken("b", true, 2, 1), qub[0].Tokens[1]);

        var xia = _segmenter.Segment("xi'a");
        Assert.NotEmpty(xia);
        Assert.Equal(new SyllableToken("xi", false, 0, 2), xia[0].Tokens[0]);
        Assert.Equal(new SyllableToken("a", false, 3, 1), xia[0].Tokens[1]);
    }

    [Fact]
    public void Segment_IncompleteSyllablePrefix_Zhon_ReturnsGracefulNonEmptyPath()
    {
        var paths = _segmenter.Segment("zhon");

        Assert.NotEmpty(paths);
        var best = paths[0];
        Assert.NotEmpty(best.Tokens);
        Assert.Equal(4, best.Tokens.Sum(t => t.Length));
        Assert.Contains(
            paths,
            p => p.Tokens.Count == 1
                && p.Tokens[0].IsInitialOnly
                && PinyinTable.MatchesToken("zhong", p.Tokens[0]));
    }

    [Fact]
    public void Segment_FullSyllableDecomposition_OutranksIncompletePrefix()
    {
        var paths = _segmenter.Segment("honge");

        Assert.NotEmpty(paths);
        Assert.Equal(new[] { "hong", "e" }, paths[0].Tokens.Select(t => t.Text).ToArray());
        Assert.Equal(2, paths[0].FullSyllableCount);
    }

    // -------------------------------------------------------------------------
    // SyllableSegmenter — sanitization, truncation, bounds & dedup
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("123456")]
    [InlineData("!@#$%")]
    public void Segment_EmptyOrNonLetterInput_ReturnsEmptyList(string input)
    {
        Assert.Empty(_segmenter.Segment(input));
    }

    [Fact]
    public void Segment_NullInput_ReturnsEmptyList()
    {
        Assert.Empty(_segmenter.Segment(null!));
    }

    [Fact]
    public void Segment_SanitizesDigitsAndSymbols_AndTruncatesOver64Chars()
    {
        var withDigits = _segmenter.Segment("NI123");
        Assert.NotEmpty(withDigits);
        Assert.Equal(new[] { "ni" }, withDigits[0].Tokens.Select(t => t.Text).ToArray());

        var longInput = string.Concat(Enumerable.Repeat("nihao", 20)); // 100 chars
        Assert.Equal(100, longInput.Length);

        var truncatedPaths = _segmenter.Segment(longInput);
        Assert.NotEmpty(truncatedPaths);
        Assert.Equal(SyllableSegmenter.MaxInputLength, truncatedPaths[0].Tokens.Sum(t => t.Length));
        Assert.All(
            truncatedPaths[0].Tokens,
            t => Assert.True(t.StartIndex + t.Length <= SyllableSegmenter.MaxInputLength));
    }

    [Fact]
    public void Segment_RespectsMaxPathsAndDeduplicates()
    {
        var paths = _segmenter.Segment("xian", maxPaths: 2);
        Assert.True(paths.Count <= 2);

        var signatures = paths
            .Select(p => string.Join('|', p.Tokens.Select(t => $"{t.Text}:{t.IsInitialOnly}")))
            .ToList();
        Assert.Equal(signatures.Count, signatures.Distinct(StringComparer.Ordinal).Count());

        Assert.Empty(_segmenter.Segment("nihao", maxPaths: 0));
    }

    // -------------------------------------------------------------------------
    // FormatForDisplay
    // -------------------------------------------------------------------------

    [Fact]
    public void FormatForDisplay_FormatsTokensWithApostropheSeparator()
    {
        var nihaoBest = _segmenter.Segment("nihao")[0];
        Assert.Equal("ni'hao", _segmenter.FormatForDisplay("nihao", nihaoBest));

        var sentenceBest = _segmenter.Segment("woxiangqubeijing")[0];
        Assert.Equal("wo'xiang'qu'bei'jing", _segmenter.FormatForDisplay("woxiangqubeijing", sentenceBest));

        var xianBest = _segmenter.Segment("xi'an")[0];
        Assert.Equal("xi'an", _segmenter.FormatForDisplay("xi'an", xianBest));

        Assert.Equal("ni", _segmenter.FormatForDisplay("NI123", null));
        Assert.Equal("ni", _segmenter.FormatForDisplay("NI123", new SegmentationPath(Array.Empty<SyllableToken>(), 0)));
    }

    // -------------------------------------------------------------------------
    // PinyinTable
    // -------------------------------------------------------------------------

    [Fact]
    public void PinyinTable_ValidSyllables_ContainsCompleteStandardSetAndMatchesDictionary()
    {
        Assert.True(PinyinTable.ValidSyllables.Count >= 410);

        string[] required =
        {
            "ni", "hao", "wo", "xiang", "qu", "bei", "jing",
            "lv", "lve", "nv", "nve", "er",
            "zhei", "shei", "nei", "den", "lo", "yo", "kei", "nun", "tei",
            "hm", "hng", "m", "n", "ng", "r", "biang", "fiao", "sei"
        };

        foreach (var syll in required)
        {
            Assert.True(PinyinTable.IsValidSyllable(syll), $"Expected '{syll}' to be a valid syllable");
        }

        Assert.True(PinyinTable.IsValidSyllable("LÜ"));
        Assert.True(PinyinTable.IsValidSyllable("lu:"));
        Assert.False(PinyinTable.IsValidSyllable(""));
        Assert.False(PinyinTable.IsValidSyllable("xyz"));
        Assert.False(PinyinTable.IsValidSyllable("v"));

        var dbPath = TryFindDictionaryDb();
        if (dbPath is not null)
        {
            using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT pinyin_plain FROM char_readings";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var syllable = reader.GetString(0);
                Assert.True(
                    PinyinTable.IsValidSyllable(syllable),
                    $"Dictionary char_readings syllable '{syllable}' is missing from PinyinTable.ValidSyllables");
            }
        }
    }

    [Fact]
    public void PinyinTable_InitialsAndNormalization_BehaveCorrectly()
    {
        string[] expectedInitials =
        {
            "b", "p", "m", "f", "d", "t", "n", "l", "g", "k", "h",
            "j", "q", "x", "r", "z", "c", "s", "y", "w",
            "zh", "ch", "sh"
        };

        Assert.Equal(expectedInitials.Length, PinyinTable.ValidInitials.Count);
        foreach (var initial in expectedInitials)
        {
            Assert.True(PinyinTable.IsValidInitial(initial));
        }

        Assert.True(PinyinTable.IsValidInitial("ZH"));
        Assert.False(PinyinTable.IsValidInitial("a"));
        Assert.False(PinyinTable.IsValidInitial("e"));
        Assert.False(PinyinTable.IsValidInitial("i"));
        Assert.False(PinyinTable.IsValidInitial("o"));
        Assert.False(PinyinTable.IsValidInitial("u"));
        Assert.False(PinyinTable.IsValidInitial("v"));
        Assert.False(PinyinTable.IsValidInitial(""));

        Assert.Equal("lv", PinyinTable.NormalizeSyllable("  Lü "));
        Assert.Equal("lv", PinyinTable.NormalizeSyllable("LU:"));
        Assert.Equal("nve", PinyinTable.NormalizeSyllable("NÜE"));
        Assert.Equal("ni", PinyinTable.NormalizeSyllable("Ni"));

        Assert.Equal("n", PinyinTable.GetFirstLetterInitial("ni"));
        Assert.Equal("z", PinyinTable.GetFirstLetterInitial("zhong"));
        Assert.Equal("l", PinyinTable.GetFirstLetterInitial("lv"));
        Assert.Equal("a", PinyinTable.GetFirstLetterInitial("an"));
        Assert.Equal(string.Empty, PinyinTable.GetFirstLetterInitial(""));
    }

    [Fact]
    public void PinyinTable_MatchesToken_HandlesFullInitialAndPrefixTokens()
    {
        Assert.True(PinyinTable.MatchesToken("zhong", new SyllableToken("zh", true, 0, 2)));
        Assert.False(PinyinTable.MatchesToken("zu", new SyllableToken("zh", true, 0, 2)));
        Assert.True(PinyinTable.MatchesToken("zhong", new SyllableToken("z", true, 0, 1)));
        Assert.True(PinyinTable.MatchesToken("zu", new SyllableToken("z", true, 0, 1)));
        Assert.True(PinyinTable.MatchesToken("zhong", new SyllableToken("zhon", true, 0, 4)));
        Assert.True(PinyinTable.MatchesToken("ni", new SyllableToken("ni", false, 0, 2)));
        Assert.False(PinyinTable.MatchesToken("ning", new SyllableToken("ni", false, 0, 2)));
        Assert.True(PinyinTable.MatchesToken("lv", new SyllableToken("lü", false, 0, 2)));
    }

    // -------------------------------------------------------------------------
    // ToneConverter
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("ni3", "nǐ")]
    [InlineData("lv4", "lǜ")]
    [InlineData("lu:4", "lǜ")]
    [InlineData("liu2", "liú")]
    [InlineData("guai4", "guài")]
    [InlineData("de5", "de")]
    [InlineData("nve4", "nüè")]
    [InlineData("ma", "ma")]
    [InlineData("hou4", "hòu")]
    [InlineData("gui4", "guì")]
    [InlineData("guo2", "guó")]
    [InlineData("jue2", "jué")]
    [InlineData("lve4", "lüè")]
    [InlineData("lv5", "lü")]
    [InlineData("LV", "lü")]
    [InlineData("NI3", "nǐ")]
    [InlineData("", "")]
    public void ToneConverter_NumberedToTone_AppliesOfficialTonePlacementRules(string input, string expected)
    {
        Assert.Equal(expected, ToneConverter.NumberedToTone(input));
    }

    [Theory]
    [InlineData("ni3 hao3", "nǐ hǎo")]
    [InlineData("wo3 xiang3 qu4 bei3 jing1", "wǒ xiǎng qù běi jīng")]
    [InlineData("lv4 se4", "lǜ sè")]
    [InlineData("   ", "")]
    public void ToneConverter_NumberedPhraseToTone_ConvertsSpaceSeparatedSyllables(string input, string expected)
    {
        Assert.Equal(expected, ToneConverter.NumberedPhraseToTone(input));
    }

    [Theory]
    [InlineData("nǐ hǎo", "ni hao")]
    [InlineData("lǜ sè", "lv se")]
    [InlineData("lu:4", "lv")]
    [InlineData("ni3 hao3", "ni hao")]
    [InlineData("nüè", "nve")]
    [InlineData("de5", "de")]
    [InlineData("xi1'an1", "xi'an")]
    [InlineData("nu\u0308e4", "nve")]
    [InlineData("   ", "")]
    public void ToneConverter_StripToneToPlain_StripsMarksAndDigitsAndNormalizesUmlaut(string input, string expected)
    {
        Assert.Equal(expected, ToneConverter.StripToneToPlain(input));
    }
}

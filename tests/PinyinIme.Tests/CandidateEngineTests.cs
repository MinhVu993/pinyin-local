using System.Diagnostics;
using PinyinIme.Core.Engine;
using PinyinIme.Core.Models;
using PinyinIme.Core.Pinyin;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class CandidateEngineTests : IClassFixture<TestDictionaryFixture>, IDisposable
{
    private readonly string _tempDir;
    private readonly DictionaryRepository _dictionary;
    private readonly UserLexiconStore _userLexicon;
    private readonly ScriptConverter _scriptConverter;
    private readonly SyllableSegmenter _segmenter;
    private readonly CandidateEngine _engine;

    public CandidateEngineTests(TestDictionaryFixture fixture)
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_engine_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _dictionary = new DictionaryRepository(fixture.DbPath);
        _userLexicon = new UserLexiconStore(Path.Combine(_tempDir, "user_data.db"));
        _scriptConverter = new ScriptConverter();
        _segmenter = new SyllableSegmenter();
        _engine = new CandidateEngine(_dictionary, _userLexicon, _scriptConverter, _segmenter);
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

    [Fact]
    public void GenerateCandidates_ExactPhrase_Nihao_RanksNiHaoFirstWithFullVietnameseMetadata()
    {
        var settings = new UserSettings();
        var (bestPath, candidates) = _engine.GenerateCandidates("nihao", settings, nowUtc: 1_700_000_000L);

        Assert.NotNull(bestPath);
        Assert.Equal(new[] { "ni", "hao" }, bestPath.Tokens.Select(t => t.Text).ToArray());

        Assert.NotEmpty(candidates);
        var top = candidates[0];
        Assert.Equal("你好", top.SimplifiedText);
        Assert.Equal("你好", top.DisplayText);
        Assert.Equal("ni hao", top.PinyinPlain);
        Assert.Equal("nǐ hǎo", top.PinyinTone);
        Assert.Equal("nễ hảo", top.HanViet);
        Assert.Equal("xin chào", top.MeaningVi);
        Assert.Equal(2, top.ConsumedSyllables);
        Assert.Equal(MatchKind.ExactFull, top.Kind);

        // Also includes other exact matches and single-char prefix candidates
        Assert.Contains(candidates, c => c.SimplifiedText == "拟好" && c.Kind == MatchKind.ExactFull);
        Assert.Contains(candidates, c => c.SimplifiedText == "你" && c.ConsumedSyllables == 1);
    }

    [Fact]
    public void GenerateCandidates_CustomWordShortcut_Pyv_RanksFirstEvenWhenNotStandardMandarinSyllables()
    {
        _userLexicon.AddCustomWord(new CustomWord(
            Id: 0,
            PinyinPlain: "pyv",
            Phrase: "拼音越",
            HanViet: "bính âm việt",
            MeaningVi: "Pinyin Việt IME",
            Priority: 100));

        var (bestPath, candidates) = _engine.GenerateCandidates("pyv", new UserSettings(), nowUtc: 1_700_000_000L);

        Assert.Null(bestPath);
        Assert.NotEmpty(candidates);
        var top = candidates[0];
        Assert.Equal("拼音越", top.SimplifiedText);
        Assert.Equal("拼音越", top.DisplayText);
        Assert.Equal("bính âm việt", top.HanViet);
        Assert.Equal("Pinyin Việt IME", top.MeaningVi);
        Assert.Equal(MatchKind.CustomWord, top.Kind);
    }

    [Fact]
    public void GenerateCandidates_CustomWordMatchingStandardPinyin_RanksAboveDictionaryAndRespectsPriority()
    {
        _userLexicon.AddCustomWord(new CustomWord(0, "ni hao", "自定义一", "tự định nghĩa 1", "từ 1", Priority: 100));
        _userLexicon.AddCustomWord(new CustomWord(0, "ni hao", "自定义二", "tự định nghĩa 2", "từ 2", Priority: 250));
        _userLexicon.AddCustomWord(new CustomWord(0, "nihao", "紧凑词", "khẩn thấu từ", "từ viết liền", Priority: 150));

        var (_, candidates) = _engine.GenerateCandidates("nihao", new UserSettings(), nowUtc: 1_700_000_000L);

        Assert.True(candidates.Count >= 4);
        Assert.Equal("自定义二", candidates[0].SimplifiedText);
        Assert.Equal(MatchKind.CustomWord, candidates[0].Kind);
        Assert.Equal(2, candidates[0].ConsumedSyllables);

        Assert.Equal("紧凑词", candidates[1].SimplifiedText);
        Assert.Equal(MatchKind.CustomWord, candidates[1].Kind);
        Assert.Equal(2, candidates[1].ConsumedSyllables);

        Assert.Equal("自定义一", candidates[2].SimplifiedText);
        Assert.Equal(MatchKind.CustomWord, candidates[2].Kind);

        Assert.Equal("你好", candidates[3].SimplifiedText);
        Assert.Equal(MatchKind.ExactFull, candidates[3].Kind);
    }

    [Fact]
    public void GenerateCandidates_ViterbiSentence_Woxiangqubeijing_RanksFirstWithSynthesizedToneHanVietAndPrefixes()
    {
        var (bestPath, candidates) = _engine.GenerateCandidates("woxiangqubeijing", new UserSettings(), nowUtc: 1_700_000_000L);

        Assert.NotNull(bestPath);
        Assert.Equal(new[] { "wo", "xiang", "qu", "bei", "jing" }, bestPath.Tokens.Select(t => t.Text).ToArray());

        Assert.NotEmpty(candidates);
        var top = candidates[0];
        Assert.Equal("我想去北京", top.SimplifiedText);
        Assert.Equal("我想去北京", top.DisplayText);
        Assert.Equal("wo xiang qu bei jing", top.PinyinPlain);
        Assert.Equal("wǒ xiǎng qù běi jīng", top.PinyinTone);
        Assert.Equal("ngã tưởng khứ bắc kinh", top.HanViet);
        Assert.Equal(5, top.ConsumedSyllables);
        Assert.Equal(MatchKind.ViterbiSentence, top.Kind);

        // Prefix candidates appear after the full sentence for partial commit
        var woXiang = Assert.Single(candidates, c => c.SimplifiedText == "我想");
        Assert.Equal(2, woXiang.ConsumedSyllables);
        Assert.Equal(MatchKind.Prefix, woXiang.Kind);
        Assert.True(top.Score > woXiang.Score);

        var wo = Assert.Single(candidates, c => c.SimplifiedText == "我");
        Assert.Equal(1, wo.ConsumedSyllables);
        Assert.Equal(MatchKind.SingleChar, wo.Kind);
    }

    [Fact]
    public void SentenceBuilder_ReturnsNullForSingleTokenInitialOnlyOrSingleSpanWholeMatch()
    {
        var builder = new SentenceBuilder(_dictionary, _userLexicon);

        // Single token -> null
        Assert.Null(builder.BuildSentence(new[] { new SyllableToken("ni", false, 0, 2) }, true, 1_700_000_000L));

        // Initial-only tokens -> null
        Assert.Null(builder.BuildSentence(
            new[] { new SyllableToken("n", true, 0, 1), new SyllableToken("h", true, 1, 1) },
            true,
            1_700_000_000L));

        // Single-span whole match ("ni hao" -> "你好" covers [0, 2) in 1 segment) -> null (covered by ExactFull)
        Assert.Null(builder.BuildSentence(
            new[] { new SyllableToken("ni", false, 0, 2), new SyllableToken("hao", false, 2, 3) },
            true,
            1_700_000_000L));
    }

    [Fact]
    public void GenerateCandidates_InitialAbbreviationsMixedAndIncompletePrefix_MatchExpectedEntries()
    {
        var settings = new UserSettings();

        var (_, nhCandidates) = _engine.GenerateCandidates("nh", settings, nowUtc: 1_700_000_000L);
        Assert.NotEmpty(nhCandidates);
        Assert.Equal("你好", nhCandidates[0].SimplifiedText);
        Assert.Equal(MatchKind.ExactAbbreviation, nhCandidates[0].Kind);
        Assert.Equal(2, nhCandidates[0].ConsumedSyllables);

        var (_, zgCandidates) = _engine.GenerateCandidates("zg", settings, nowUtc: 1_700_000_000L);
        Assert.Contains(zgCandidates, c => c.SimplifiedText == "中国");
        Assert.Contains(zgCandidates, c => c.SimplifiedText == "整个");
        Assert.Contains(zgCandidates, c => c.SimplifiedText == "祖国");

        var (_, zhgCandidates) = _engine.GenerateCandidates("zhg", settings, nowUtc: 1_700_000_000L);
        Assert.Contains(zhgCandidates, c => c.SimplifiedText == "中国");
        Assert.Contains(zhgCandidates, c => c.SimplifiedText == "整个");
        Assert.DoesNotContain(zhgCandidates, c => c.SimplifiedText == "祖国");

        var (_, nihCandidates) = _engine.GenerateCandidates("nih", settings, nowUtc: 1_700_000_000L);
        Assert.Contains(nihCandidates, c => c.SimplifiedText == "你好");

        var (_, zhonCandidates) = _engine.GenerateCandidates("zhon", settings, nowUtc: 1_700_000_000L);
        Assert.Contains(zhonCandidates, c => c.SimplifiedText == "中");
    }

    [Theory]
    [InlineData("keneng", "可能", new[] { "ke", "neng" })]
    [InlineData("sange", "三个", new[] { "san", "ge" })]
    [InlineData("dangao", "蛋糕", new[] { "dan", "gao" })]
    public void GenerateCandidates_AmbiguousSegmentation_EvaluatesAllTopKPathsAndSelectsDictionaryPath(
        string rawPinyin,
        string expectedTopPhrase,
        string[] expectedBestTokens)
    {
        var (bestPath, candidates) = _engine.GenerateCandidates(rawPinyin, new UserSettings(), nowUtc: 1_700_000_000L);

        Assert.NotNull(bestPath);
        Assert.Equal(expectedBestTokens, bestPath.Tokens.Select(t => t.Text).ToArray());
        Assert.NotEmpty(candidates);
        Assert.Equal(expectedTopPhrase, candidates[0].SimplifiedText);
        Assert.Equal(MatchKind.ExactFull, candidates[0].Kind);
    }

    [Fact]
    public void GenerateCandidates_ApostropheBoundary_DisambiguatesXiAnFromXian()
    {
        var settings = new UserSettings();

        var (xiAnPath, xiAnCandidates) = _engine.GenerateCandidates("xi'an", settings, nowUtc: 1_700_000_000L);
        Assert.NotNull(xiAnPath);
        Assert.Equal(new[] { "xi", "an" }, xiAnPath.Tokens.Select(t => t.Text).ToArray());
        Assert.NotEmpty(xiAnCandidates);
        Assert.Equal("西安", xiAnCandidates[0].SimplifiedText);
        Assert.DoesNotContain(xiAnCandidates, c => c.SimplifiedText == "先");

        var (_, xianCandidates) = _engine.GenerateCandidates("xian", settings, nowUtc: 1_700_000_000L);
        Assert.NotEmpty(xianCandidates);
        Assert.Equal("先", xianCandidates[0].SimplifiedText);
    }

    [Fact]
    public void GenerateCandidates_UserFrequencyLearning_BoostsLearnedPhraseAndRespectsEnableLearningToggle()
    {
        const long nowUtc = 1_700_000_000L;
        var learningOn = new UserSettings { EnableLearning = true };
        var learningOff = new UserSettings { EnableLearning = false };

        var (_, before) = _engine.GenerateCandidates("nihao", learningOn, nowUtc);
        Assert.Equal("你好", before[0].SimplifiedText);
        Assert.Equal("拟好", before[1].SimplifiedText);

        _userLexicon.RecordUsage("拟好", "ni hao", nowUtc - 60);
        _userLexicon.RecordUsage("拟好", "ni hao", nowUtc - 30);
        _userLexicon.RecordUsage("拟好", "ni hao", nowUtc - 10);

        var (_, afterOn) = _engine.GenerateCandidates("nihao", learningOn, nowUtc);
        Assert.Equal("拟好", afterOn[0].SimplifiedText);
        Assert.Equal("你好", afterOn[1].SimplifiedText);

        var (_, afterOff) = _engine.GenerateCandidates("nihao", learningOff, nowUtc);
        Assert.Equal("你好", afterOff[0].SimplifiedText);
    }

    [Fact]
    public void ComputeScore_ExactFormulaAndRecencyDecay_MatchesSpec()
    {
        const long nowUtc = 1_700_000_000L;
        const int baseFreq = 90_000;
        const double bonus = CandidateEngine.ExactFullBonus;
        double expectedBase = Math.Log10(baseFreq + 10.0);

        // No user history -> no user score or recency bonus
        double noHistory = CandidateEngine.ComputeScore(baseFreq, userCount: 0, lastUsedUtc: 0, nowUtc, bonus);
        Assert.Equal(expectedBase + bonus, noHistory, precision: 6);

        // Used within 24 hours -> full +1.5 recency bonus
        double expectedUserScore = 2.5 * Math.Log10(3 + 1.0);
        double within24h = CandidateEngine.ComputeScore(baseFreq, userCount: 3, lastUsedUtc: nowUtc - 12 * 3600, nowUtc, bonus);
        Assert.Equal(expectedBase + expectedUserScore + 1.5 + bonus, within24h, precision: 6);

        double exactly24h = CandidateEngine.ComputeScore(baseFreq, userCount: 3, lastUsedUtc: nowUtc - 24 * 3600, nowUtc, bonus);
        Assert.Equal(expectedBase + expectedUserScore + 1.5 + bonus, exactly24h, precision: 6);

        // 15 days ago -> linear decay between day 1 (24h) and day 30 (720h)
        double at15Days = CandidateEngine.ComputeScore(baseFreq, userCount: 3, lastUsedUtc: nowUtc - 15 * 24 * 3600, nowUtc, bonus);
        double expected15DayRecency = 1.5 * (1.0 - (15.0 * 24.0 - 24.0) / (29.0 * 24.0));
        Assert.Equal(expectedBase + expectedUserScore + expected15DayRecency + bonus, at15Days, precision: 6);
        Assert.InRange(expected15DayRecency, 0.70, 0.80);

        // Midpoint (15.5 days = 372 hours) -> exact +0.75
        double atMidpoint = CandidateEngine.ComputeScore(baseFreq, userCount: 3, lastUsedUtc: nowUtc - (long)(15.5 * 24 * 3600), nowUtc, bonus);
        Assert.Equal(expectedBase + expectedUserScore + 0.75 + bonus, atMidpoint, precision: 6);

        // 30 days or older -> 0 recency bonus
        double at30Days = CandidateEngine.ComputeScore(baseFreq, userCount: 3, lastUsedUtc: nowUtc - 30 * 24 * 3600, nowUtc, bonus);
        Assert.Equal(expectedBase + expectedUserScore + bonus, at30Days, precision: 6);

        double at60Days = CandidateEngine.ComputeScore(baseFreq, userCount: 3, lastUsedUtc: nowUtc - 60 * 24 * 3600, nowUtc, bonus);
        Assert.Equal(expectedBase + expectedUserScore + bonus, at60Days, precision: 6);
    }

    [Fact]
    public void GenerateCandidates_TraditionalMode_ConvertsContextAwarePhrases()
    {
        var settings = new UserSettings { ScriptMode = ChineseScriptMode.Traditional };

        var (_, toufa) = _engine.GenerateCandidates("toufa", settings, nowUtc: 1_700_000_000L);
        Assert.NotEmpty(toufa);
        Assert.Equal("头发", toufa[0].SimplifiedText);
        Assert.Equal("頭髮", toufa[0].DisplayText);

        var (_, faxian) = _engine.GenerateCandidates("faxian", settings, nowUtc: 1_700_000_000L);
        Assert.NotEmpty(faxian);
        Assert.Equal("发现", faxian[0].SimplifiedText);
        Assert.Equal("發現", faxian[0].DisplayText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("vvv")]
    public void GenerateCandidates_EmptyOrUnmatchedInput_ReturnsEmptySafely(string raw)
    {
        var (bestPath, candidates) = _engine.GenerateCandidates(raw, new UserSettings(), nowUtc: 1_700_000_000L);

        Assert.Null(bestPath);
        Assert.Empty(candidates);
    }

    [Fact]
    public void SentenceBuilder_UsesLearnedFrequencyAndCustomWordsWithAlignedHanVietFallback()
    {
        const long nowUtc = 1_700_000_000L;

        // Boost "拟好" via user learning and verify Viterbi picks it inside "nihaowo"
        _userLexicon.RecordUsage("拟好", "ni hao", nowUtc - 10);
        _userLexicon.RecordUsage("拟好", "ni hao", nowUtc - 5);

        var (_, learnedSentence) = _engine.GenerateCandidates("nihaowo", new UserSettings { EnableLearning = true }, nowUtc);
        Assert.NotEmpty(learnedSentence);
        Assert.Equal("拟好我", learnedSentence[0].SimplifiedText);
        Assert.Equal(MatchKind.ViterbiSentence, learnedSentence[0].Kind);

        // Custom word without Han-Viet composed with known segment aligns missing chars with "-"
        _userLexicon.AddCustomWord(new CustomWord(0, "wo xiang", "自词", HanViet: "", MeaningVi: "", Priority: 100));
        var builder = new SentenceBuilder(_dictionary, _userLexicon);
        var tokens = _segmenter.Segment("woxiangqubeijing")[0].Tokens;
        var built = builder.BuildSentence(tokens, enableLearning: true, nowUtc);

        Assert.NotNull(built);
        Assert.Equal("自词去北京", built.SimplifiedText);
        Assert.Equal("- - khứ bắc kinh", built.HanViet);
    }

    [Fact]
    public void GenerateCandidates_CompactCustomWordOnAmbiguousInput_PreservesDictionaryBestPath()
    {
        _userLexicon.AddCustomWord(new CustomWord(0, "keneng", "可能词", "khả năng từ", "từ khả năng", Priority: 100));

        var (bestPath, candidates) = _engine.GenerateCandidates("keneng", new UserSettings(), nowUtc: 1_700_000_000L);

        Assert.NotNull(bestPath);
        Assert.Equal(new[] { "ke", "neng" }, bestPath.Tokens.Select(t => t.Text).ToArray());
        Assert.True(candidates.Count >= 2);
        Assert.Equal("可能词", candidates[0].SimplifiedText);
        Assert.Equal(MatchKind.CustomWord, candidates[0].Kind);
        Assert.Equal(2, candidates[0].ConsumedSyllables);
        Assert.Equal("可能", candidates[1].SimplifiedText);
    }

    [Fact]
    public void LearnedNonDictionaryUserFreqPhrase_SurfacesInCandidateEngineAndViterbiDag()
    {
        const long nowUtc = 1_700_000_000L;

        // "拟北" is NOT in static entries; record it in user_freq
        _userLexicon.RecordUsage("拟北", "ni bei", nowUtc - 30);
        // Also record a phrase with a char absent from TestDictionaryFixture ("字") to verify "-" alignment
        _userLexicon.RecordUsage("我字", "wo qu", nowUtc - 20);

        // 1. CandidateEngine surfaces learned non-dictionary phrase with synthesized tone & Han-Viet
        var (_, woquCandidates) = _engine.GenerateCandidates("woqu", new UserSettings { EnableLearning = true }, nowUtc);
        var learnedPartialHv = Assert.Single(woquCandidates, c => c.SimplifiedText == "我字");
        Assert.Equal(MatchKind.ExactFull, learnedPartialHv.Kind);
        Assert.Equal("wǒ qu", learnedPartialHv.PinyinTone);
        Assert.Equal("ngã -", learnedPartialHv.HanViet);

        var (_, nibeiCandidates) = _engine.GenerateCandidates("nibei", new UserSettings { EnableLearning = true }, nowUtc);
        var learnedNibei = Assert.Single(nibeiCandidates, c => c.SimplifiedText == "拟北");
        Assert.Equal(MatchKind.ExactFull, learnedNibei.Kind);
        Assert.Equal("nǐ běi", learnedNibei.PinyinTone);
        Assert.Equal("nghĩ bắc", learnedNibei.HanViet);

        // When EnableLearning is false, non-dictionary user_freq phrase must not surface
        var (_, nibeiDisabled) = _engine.GenerateCandidates("nibei", new UserSettings { EnableLearning = false }, nowUtc);
        Assert.DoesNotContain(nibeiDisabled, c => c.SimplifiedText == "拟北");

        // 2. SentenceBuilder includes learned non-dictionary phrase as a DAG span edge
        var builder = new SentenceBuilder(_dictionary, _userLexicon);
        var tokens = _segmenter.Segment("nibeiwo")[0].Tokens;

        var builtWithLearning = builder.BuildSentence(tokens, enableLearning: true, nowUtc);
        Assert.NotNull(builtWithLearning);
        Assert.Equal("拟北我", builtWithLearning.SimplifiedText);
        Assert.Equal("nǐ běi wǒ", builtWithLearning.PinyinTone);
        Assert.Equal("nghĩ bắc ngã", builtWithLearning.HanViet);

        var builtWithoutLearning = builder.BuildSentence(tokens, enableLearning: false, nowUtc);
        Assert.NotNull(builtWithoutLearning);
        Assert.Equal("你北我", builtWithoutLearning.SimplifiedText);
    }

    [Fact]
    public void SentenceBuilder_SynthesizesConciseMeaningAcrossMultiSegmentSentencesAndPrefersLongerCustomWords()
    {
        const long nowUtc = 1_700_000_000L;
        var builder = new SentenceBuilder(_dictionary, _userLexicon);

        // 2-segment sentence: 我想 + 去北京
        var twoSeg = builder.BuildSentence(_segmenter.Segment("woxiangqubeijing")[0].Tokens, enableLearning: true, nowUtc);
        Assert.NotNull(twoSeg);
        Assert.Equal("我想去北京", twoSeg.SimplifiedText);
        Assert.Equal("tôi muốn · đi Bắc Kinh", twoSeg.MeaningVi);
        Assert.True(twoSeg.MeaningVi.Length <= 45);

        // 3-segment sentence: 我 + 上海 + 吃饭
        var threeSeg = builder.BuildSentence(_segmenter.Segment("woshanghaichifan")[0].Tokens, enableLearning: true, nowUtc);
        Assert.NotNull(threeSeg);
        Assert.Equal("我上海吃饭", threeSeg.SimplifiedText);
        Assert.Equal("tôi · Thượng Hải · ăn cơm", threeSeg.MeaningVi);
        Assert.True(threeSeg.MeaningVi.Length <= 45);

        // Long multi-segment sentence whose joined glosses exceed 45 chars truncates cleanly with ellipsis
        var longSeg = builder.BuildSentence(
            _segmenter.Segment("woshanghaichifanzhongguobeijing")[0].Tokens,
            enableLearning: true,
            nowUtc);
        Assert.NotNull(longSeg);
        Assert.False(string.IsNullOrWhiteSpace(longSeg.MeaningVi));
        Assert.True(longSeg.MeaningVi.Length <= 45);
        Assert.EndsWith("…", longSeg.MeaningVi, StringComparison.Ordinal);

        // 2-syllable custom word must beat splitting into two 1-syllable custom words in Viterbi DP
        _userLexicon.AddCustomWord(new CustomWord(0, "wo", "沃", "ốc", "tưới", Priority: 100));
        _userLexicon.AddCustomWord(new CustomWord(0, "xiang", "响", "hưởng", "vang", Priority: 100));
        _userLexicon.AddCustomWord(new CustomWord(0, "wo xiang", "我享", "ngã hưởng", "tôi hưởng", Priority: 100));

        var customSent = builder.BuildSentence(_segmenter.Segment("woxiangqubeijing")[0].Tokens, enableLearning: true, nowUtc);
        Assert.NotNull(customSent);
        Assert.Equal("我享去北京", customSent.SimplifiedText);
    }

    private static string? TryFindCompiledDictionaryPath()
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

        var path = Path.Combine(dir.FullName, "data", "pinyin_dict.db");
        return File.Exists(path) ? path : null;
    }

    [Fact]
    public void RealCorpus_ViterbiSentencesAndCustomWords_StayCohesiveColdAndWithUserFreq_AndRunFastWarm()
    {
        var compiledDbPath = TryFindCompiledDictionaryPath();
        if (compiledDbPath is null)
        {
            // Compiled dictionary is generated offline; skip cleanly when absent.
            return;
        }

        const long nowUtc = 1_700_000_000L;
        var tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_real_viterbi_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            using var realDict = new DictionaryRepository(compiledDbPath);
            using var userLexicon = new UserLexiconStore(Path.Combine(tempDir, "user_data.db"));
            var engine = new CandidateEngine(realDict, userLexicon, new ScriptConverter(), new SyllableSegmenter());
            var settings = new UserSettings { EnableLearning = true };

            void AssertCoreSentences()
            {
                var (_, s1) = engine.GenerateCandidates("woxiangqubeijing", settings, nowUtc);
                Assert.NotEmpty(s1);
                Assert.Equal("我想去北京", s1[0].SimplifiedText);

                var (_, s2) = engine.GenerateCandidates("jintiantianqihenhao", settings, nowUtc);
                Assert.NotEmpty(s2);
                Assert.Equal("今天天气很好", s2[0].SimplifiedText);

                var (_, s3) = engine.GenerateCandidates("wodepengyouzaishanghai", settings, nowUtc);
                Assert.NotEmpty(s3);
                Assert.Equal("我的朋友在上海", s3[0].SimplifiedText);

                var (_, s4) = engine.GenerateCandidates("zhegechengxuhenkuai", settings, nowUtc);
                Assert.NotEmpty(s4);
                Assert.StartsWith("这个", s4[0].SimplifiedText, StringComparison.Ordinal);
            }

            // 1. Cold dictionary (no user_freq)
            AssertCoreSentences();

            // 2. Record recent UseCount = 1 for high-frequency single chars that previously shattered sentences
            var singleCharHistory = new (string Char, string Pinyin)[]
            {
                ("我", "wo"),
                ("的", "de"),
                ("是", "shi"),
                ("在", "zai"),
                ("这", "zhe"),
                ("个", "ge"),
                ("被", "bei"),
                ("经", "jing"),
                ("天", "tian"),
                ("气", "qi"),
                ("朋", "peng"),
                ("友", "you"),
            };

            foreach (var (ch, py) in singleCharHistory)
            {
                userLexicon.RecordUsage(ch, py, nowUtc - 60);
            }

            AssertCoreSentences();

            // 3. 1-syllable and 2-syllable CustomWords must still win in Viterbi after user_freq is recorded
            userLexicon.AddCustomWord(new CustomWord(0, "wo", "沃", "ốc", "tưới", Priority: 100));
            userLexicon.AddCustomWord(new CustomWord(0, "bei jing", "北晶", "bắc tinh", "tinh thể bắc", Priority: 100));

            var (_, customOneAndTwo) = engine.GenerateCandidates("woxiangqubeijing", settings, nowUtc);
            Assert.NotEmpty(customOneAndTwo);
            Assert.Equal(MatchKind.ViterbiSentence, customOneAndTwo[0].Kind);
            Assert.StartsWith("沃", customOneAndTwo[0].SimplifiedText, StringComparison.Ordinal);
            Assert.EndsWith("北晶", customOneAndTwo[0].SimplifiedText, StringComparison.Ordinal);

            // 4. Warm-cache latency sanity check (< 5ms per call)
            _ = engine.GenerateCandidates("jintiantianqihenhao", settings, nowUtc);
            const int iterations = 20;
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < iterations; i++)
            {
                var (_, warm) = engine.GenerateCandidates("jintiantianqihenhao", settings, nowUtc);
                Assert.Equal("今天天气很好", warm[0].SimplifiedText);
            }
            sw.Stop();
            var avgMs = sw.Elapsed.TotalMilliseconds / iterations;
            Assert.True(avgMs < 5.0, $"Expected warm-cache Viterbi GenerateCandidates < 5ms, got {avgMs:F2}ms.");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }
}

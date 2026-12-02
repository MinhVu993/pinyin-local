using PinyinIme.Core.Engine;
using PinyinIme.Core.Models;
using PinyinIme.Core.Pinyin;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class FuzzyAndShuangpinTests : IDisposable
{
    private readonly TestDictionaryFixture _fixture = new();
    private readonly string _tempDir;
    private readonly DictionaryRepository _dict;
    private readonly UserLexiconStore _userStore;
    private readonly CandidateEngine _engine;

    public FuzzyAndShuangpinTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_fs_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dict = new DictionaryRepository(_fixture.DbPath);
        _userStore = new UserLexiconStore(Path.Combine(_tempDir, "user_data.db"));
        _engine = new CandidateEngine(_dict, _userStore, new ScriptConverter());
    }

    public void Dispose()
    {
        _dict.Dispose();
        _userStore.Dispose();
        _fixture.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    [Fact]
    public void FuzzyPinyinExpander_ExpandsEnabledInitialAndFinalPairs()
    {
        var fuzzy = new FuzzyPinyinSettings { Enabled = true, ZhZ = true, AnAng = true, NL = true };

        var zongVariants = FuzzyPinyinExpander.ExpandSyllable("zong", fuzzy);
        Assert.Contains("zhong", zongVariants);

        var zhongVariants = FuzzyPinyinExpander.ExpandSyllable("zhong", fuzzy);
        Assert.Contains("zong", zhongVariants);

        var liVariants = FuzzyPinyinExpander.ExpandSyllable("li", fuzzy);
        Assert.Contains("ni", liVariants);

        var sanVariants = FuzzyPinyinExpander.ExpandSyllable("san", fuzzy);
        Assert.Contains("sang", sanVariants);

        // Disabled pair should not expand
        var fuzzyOff = new FuzzyPinyinSettings { Enabled = false, ZhZ = true };
        Assert.Single(FuzzyPinyinExpander.ExpandSyllable("zong", fuzzyOff));
    }

    [Fact]
    public void CandidateEngine_WithFuzzyEnabled_FindsZhongGuoFromZongGuoAndNiHaoFromLiHao()
    {
        var settings = new UserSettings
        {
            Fuzzy = new FuzzyPinyinSettings { Enabled = true, ZhZ = true, NL = true }
        };

        var (_, zgCandidates) = _engine.GenerateCandidates("zongguo", settings);
        Assert.Contains(zgCandidates, c => c.SimplifiedText == "中国");

        var (_, lhCandidates) = _engine.GenerateCandidates("lihao", settings);
        Assert.Contains(lhCandidates, c => c.SimplifiedText == "你好");

        // Exact match must still outrank fuzzy match
        var (_, exactCandidates) = _engine.GenerateCandidates("zhongguo", settings);
        Assert.Equal("中国", exactCandidates[0].SimplifiedText);
    }

    [Theory]
    [InlineData(PinyinScheme.Xiaohe, "nihc", new[] { "ni", "hao" })]
    [InlineData(PinyinScheme.Xiaohe, "vsgo", new[] { "zhong", "guo" })]
    [InlineData(PinyinScheme.Xiaohe, "bwbk", new[] { "bei", "bing" })]
    [InlineData(PinyinScheme.Xiaohe, "bwjk", new[] { "bei", "jing" })]
    [InlineData(PinyinScheme.Xiaohe, "xian", new[] { "xi", "an" })]
    [InlineData(PinyinScheme.Microsoft, "nihk", new[] { "ni", "hao" })]
    [InlineData(PinyinScheme.Microsoft, "vsgo", new[] { "zhong", "guo" })]
    [InlineData(PinyinScheme.Microsoft, "bzj;", new[] { "bei", "jing" })]
    [InlineData(PinyinScheme.Ziranma, "nihk", new[] { "ni", "hao" })]
    [InlineData(PinyinScheme.Ziranma, "vsgo", new[] { "zhong", "guo" })]
    [InlineData(PinyinScheme.Ziranma, "bzjy", new[] { "bei", "jing" })]
    public void ShuangpinDecoder_DecodesMajorSchemesAccurately(PinyinScheme scheme, string input, string[] expectedSyllables)
    {
        var paths = ShuangpinDecoder.Decode(input, scheme);
        Assert.NotEmpty(paths);
        Assert.Contains(paths, p => p.Tokens.Select(t => t.Text).SequenceEqual(expectedSyllables));
    }

    [Fact]
    public void CandidateEngine_ShuangpinXiaohe_ProducesExpectedHanziCandidates()
    {
        var settings = new UserSettings { Scheme = PinyinScheme.Xiaohe };

        var (_, nihao) = _engine.GenerateCandidates("nihc", settings);
        Assert.NotEmpty(nihao);
        Assert.Equal("你好", nihao[0].SimplifiedText);

        var (_, zhongguo) = _engine.GenerateCandidates("vsgo", settings);
        Assert.NotEmpty(zhongguo);
        Assert.Equal("中国", zhongguo[0].SimplifiedText);

        var (_, beijing) = _engine.GenerateCandidates("bwjk", settings);
        Assert.NotEmpty(beijing);
        Assert.Equal("北京", beijing[0].SimplifiedText);
    }
}

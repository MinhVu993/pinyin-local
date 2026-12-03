using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class HanziLookupServiceTests
{
    private sealed class FakeDictionaryRepository : IDictionaryRepository
    {
        private readonly Dictionary<string, IReadOnlyList<DictEntry>> _entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CharReading> _chars = new(StringComparer.Ordinal);

        public void AddEntry(DictEntry entry)
        {
            if (!_entries.TryGetValue(entry.Simplified, out var existing))
            {
                _entries[entry.Simplified] = new[] { entry };
            }
            else
            {
                _entries[entry.Simplified] = existing.Append(entry).OrderByDescending(e => e.Freq).ToArray();
            }
        }

        public void AddChar(CharReading reading) => _chars[reading.Char] = reading;

        public IReadOnlyList<DictEntry> QueryByPinyin(string pinyinPlain, int limit = 50) => Array.Empty<DictEntry>();
        public IReadOnlyList<DictEntry> QueryByInitials(string initials, int charLen, int limit = 50) => Array.Empty<DictEntry>();
        public IReadOnlyList<DictEntry> QueryByMixedTokens(IReadOnlyList<SyllableToken> tokens, int limit = 40) => Array.Empty<DictEntry>();
        public IReadOnlyList<CharReading> GetCharReadings(string pinyinPlain, int limit = 80) => Array.Empty<CharReading>();

        public IReadOnlyList<DictEntry> QueryBySimplified(string simplified, int limit = 8)
            => _entries.TryGetValue(simplified, out var list) ? list.Take(limit).ToArray() : Array.Empty<DictEntry>();

        public CharReading? GetBestReadingForChar(string ch, string? preferredPinyin = null)
            => _chars.TryGetValue(ch, out var reading) ? reading : null;

        public void Dispose() { }
    }

    private sealed class FakeScriptConverter : IScriptConverter
    {
        private readonly Dictionary<string, string> _t2s = new(StringComparer.Ordinal)
        {
            ["學習"] = "学习",
            ["學"] = "学",
            ["習"] = "习",
            ["為"] = "为",
            ["確保"] = "确保",
            ["簽核"] = "签核",
            ["簽"] = "签",
            ["核決"] = "核决",
            ["權限"] = "权限",
            ["為確保 MPR 簽核主管符合核決權限"] = "为确保 MPR 签核主管符合核决权限"
        };

        public string Convert(string text, ChineseScriptMode mode) => text;

        public string ConvertFromAny(string text, ChineseScriptMode targetMode)
        {
            if (targetMode == ChineseScriptMode.Simplified && _t2s.TryGetValue(text, out var simplified))
            {
                return simplified;
            }

            return text;
        }
    }

    [Fact]
    public void LookupAt_MultiCharLongestMatch_PrefersLongestPhraseAndBuildsBreakdown()
    {
        var repo = new FakeDictionaryRepository();
        repo.AddEntry(new DictEntry("中", "zhong", "zhōng", "z", 1, 5000, "trung", "giữa"));
        repo.AddEntry(new DictEntry("中国", "zhong guo", "zhōng guó", "zg", 2, 9000, "trung quốc", "Trung Quốc"));
        repo.AddEntry(new DictEntry("中国人", "zhong guo ren", "zhōng guó rén", "zgr", 3, 8500, "trung quốc nhân", "người Trung Quốc"));
        repo.AddChar(new CharReading("中", "zhong", "zhōng", "trung", "giữa", 5000));
        repo.AddChar(new CharReading("国", "guo", "guó", "quốc", "nước", 4800));
        repo.AddChar(new CharReading("人", "ren", "rén", "nhân", "người", 4900));

        var service = new HanziLookupService(repo, new FakeScriptConverter());
        var result = service.LookupAt("中国人你好", anchorIndex: 0);

        Assert.NotNull(result);
        Assert.Equal("中国人", result.OriginalText);
        Assert.Equal("中国人", result.SimplifiedText);
        Assert.Equal("zhōng guó rén", result.PinyinTone);
        Assert.Equal("trung quốc nhân", result.HanViet);
        Assert.Equal("người Trung Quốc", result.MeaningVi);
        Assert.Equal(3, result.CharBreakdown.Count);
        Assert.Equal("中", result.CharBreakdown[0].Char);
        Assert.Equal("trung", result.CharBreakdown[0].HanViet);
        Assert.Equal("国", result.CharBreakdown[1].Char);
        Assert.Equal("人", result.CharBreakdown[2].Char);
    }

    [Fact]
    public void LookupAt_TraditionalText_ConvertsToSimplifiedForLookup()
    {
        var repo = new FakeDictionaryRepository();
        repo.AddEntry(new DictEntry("学习", "xue xi", "xué xí", "xx", 2, 7000, "học tập", "học tập, nghiên cứu"));
        repo.AddChar(new CharReading("学", "xue", "xué", "học", "học", 4000));
        repo.AddChar(new CharReading("习", "xi", "xí", "tập", "luyện tập", 3500));

        var service = new HanziLookupService(repo, new FakeScriptConverter());
        var result = service.LookupAt("學習", anchorIndex: 0);

        Assert.NotNull(result);
        Assert.Equal("學習", result.OriginalText);
        Assert.Equal("学习", result.SimplifiedText);
        Assert.Equal("xué xí", result.PinyinTone);
        Assert.Equal("học tập", result.HanViet);
        Assert.Equal("học tập, nghiên cứu", result.MeaningVi);
        Assert.Equal(2, result.CharBreakdown.Count);
        Assert.Equal("學", result.CharBreakdown[0].Char);
        Assert.Equal("học", result.CharBreakdown[0].HanViet);
    }

    [Fact]
    public void LookupAt_AnchorOnSecondCharOfTwoCharWord_MatchesWholeWord()
    {
        var repo = new FakeDictionaryRepository();
        repo.AddEntry(new DictEntry("你好", "ni hao", "nǐ hǎo", "nh", 2, 9500, "nhĩ hảo", "xin chào"));
        repo.AddChar(new CharReading("你", "ni", "nǐ", "nhĩ", "bạn", 5000));
        repo.AddChar(new CharReading("好", "hao", "hǎo", "hảo", "tốt", 5000));

        var service = new HanziLookupService(repo, new FakeScriptConverter());
        var result = service.LookupAt("你好", anchorIndex: 1);

        Assert.NotNull(result);
        Assert.Equal("你好", result.OriginalText);
        Assert.Equal("nǐ hǎo", result.PinyinTone);
        Assert.Equal("xin chào", result.MeaningVi);
    }

    [Fact]
    public void LookupAt_SingleCharFallback_UsesGetBestReadingForChar()
    {
        var repo = new FakeDictionaryRepository();
        repo.AddChar(new CharReading("龙", "long", "lóng", "long", "con rồng", 3200));

        var service = new HanziLookupService(repo, new FakeScriptConverter());
        var result = service.LookupAt("abc龙xyz", anchorIndex: 3);

        Assert.NotNull(result);
        Assert.Equal("龙", result.OriginalText);
        Assert.Equal("lóng", result.PinyinTone);
        Assert.Equal("long", result.HanViet);
        Assert.Equal("con rồng", result.MeaningVi);
        Assert.Single(result.CharBreakdown);
    }

    [Fact]
    public void LookupAt_NonHanziText_ReturnsNull()
    {
        var repo = new FakeDictionaryRepository();
        var service = new HanziLookupService(repo, new FakeScriptConverter());

        Assert.Null(service.LookupAt(null));
        Assert.Null(service.LookupAt(""));
        Assert.Null(service.LookupAt("Hello world 123 !@#"));
    }

    [Fact]
    public void LookupSentence_FullTraditionalSentenceWithAscii_ReturnsSentenceModeWithPinyinAndOfflineGloss()
    {
        var repo = new FakeDictionaryRepository();
        repo.AddEntry(new DictEntry("为", "wei", "wèi", "w", 1, 8000, "vi", "để, vì"));
        repo.AddEntry(new DictEntry("确保", "que bao", "què bǎo", "qb", 2, 7500, "xác bảo", "đảm bảo"));
        repo.AddEntry(new DictEntry("签核", "qian he", "qiān hé", "qh", 2, 6000, "thiêm hạch", "ký duyệt"));
        repo.AddEntry(new DictEntry("主管", "zhu guan", "zhǔ guǎn", "zg", 2, 7200, "chủ quản", "chủ quản, người phụ trách"));
        repo.AddEntry(new DictEntry("符合", "fu he", "fú hé", "fh", 2, 7100, "phù hợp", "phù hợp"));
        repo.AddEntry(new DictEntry("核决", "he jue", "hé jué", "hj", 2, 5500, "hạch quyết", "phê duyệt"));
        repo.AddEntry(new DictEntry("权限", "quan xian", "quán xiàn", "qx", 2, 7000, "quyền hạn", "quyền hạn"));

        var service = new HanziLookupService(repo, new FakeScriptConverter());
        var result = service.LookupSentence("為確保 MPR 簽核主管符合核決權限");

        Assert.NotNull(result);
        Assert.True(result.IsSentenceMode);
        Assert.Equal("為確保 MPR 簽核主管符合核決權限", result.OriginalText);
        Assert.Equal("为确保 MPR 签核主管符合核决权限", result.SimplifiedText);
        Assert.Contains("MPR", result.PinyinTone);
        Assert.Equal("wèi què bǎo MPR qiān hé zhǔ guǎn fú hé hé jué quán xiàn", result.PinyinTone);
        Assert.False(string.IsNullOrWhiteSpace(result.MeaningVi));
        Assert.Contains("確保: đảm bảo", result.MeaningVi);
        Assert.Contains("主管: chủ quản", result.MeaningVi);
        Assert.Contains("權限: quyền hạn", result.MeaningVi);
        Assert.Equal(result.MeaningVi, result.OfflineGlossFallback);
    }

    [Fact]
    public void LookupSentence_ShortWordWithoutSpaces_DelegatesToWordMode()
    {
        var repo = new FakeDictionaryRepository();
        repo.AddEntry(new DictEntry("你好", "ni hao", "nǐ hǎo", "nh", 2, 9500, "nhĩ hảo", "xin chào"));
        repo.AddChar(new CharReading("你", "ni", "nǐ", "nhĩ", "bạn", 5000));
        repo.AddChar(new CharReading("好", "hao", "hǎo", "hảo", "tốt", 5000));

        var service = new HanziLookupService(repo, new FakeScriptConverter());
        var result = service.LookupSentence("你好");

        Assert.NotNull(result);
        Assert.False(result.IsSentenceMode);
        Assert.Equal("nhĩ hảo", result.HanViet);
        Assert.Equal("xin chào", result.MeaningVi);
        Assert.Equal(2, result.CharBreakdown.Count);
    }

    [Fact]
    public void UserSettings_HoverTranslate_CloneClampAndPersistence()
    {
        var settings = new UserSettings
        {
            EnableHoverTranslate = false,
            HoverTranslateModifier = HoverTranslateModifier.Ctrl
        };

        var cloned = settings.Clone();
        Assert.False(cloned.EnableHoverTranslate);
        Assert.Equal(HoverTranslateModifier.Ctrl, cloned.HoverTranslateModifier);

        cloned.HoverTranslateModifier = (HoverTranslateModifier)999;
        cloned.Clamp();
        Assert.Equal(HoverTranslateModifier.Alt, cloned.HoverTranslateModifier);

        var tempFile = Path.Combine(Path.GetTempPath(), $"pinyin-hover-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(tempFile);
            settings.HoverTranslateModifier = HoverTranslateModifier.Shift;
            store.Save(settings);

            var (loaded, recovered, _) = store.Load();
            Assert.False(recovered);
            Assert.False(loaded.EnableHoverTranslate);
            Assert.Equal(HoverTranslateModifier.Shift, loaded.HoverTranslateModifier);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}

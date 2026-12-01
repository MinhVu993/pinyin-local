using System.Collections.Frozen;
using System.Text;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Pinyin;

/// <summary>
/// Authoritative standard Mandarin Pinyin syllable and initial tables plus matching helpers.
/// Uses lowercase ASCII with <c>v</c> representing <c>ü</c> (matching <c>data/pinyin_dict.db</c>).
/// </summary>
public static class PinyinTable
{
    private static readonly string[] AllSyllables =
    {
        "a", "ai", "an", "ang", "ao",
        "ba", "bai", "ban", "bang", "bao", "bei", "ben", "beng", "bi", "bia", "bian", "biang", "biao", "bie", "bin", "bing", "bo", "bu",
        "ca", "cai", "can", "cang", "cao", "ce", "cei", "cen", "ceng", "ci", "cong", "cou", "cu", "cuan", "cui", "cun", "cuo",
        "cha", "chai", "chan", "chang", "chao", "che", "chen", "cheng", "chi", "chong", "chou", "chu", "chua", "chuai", "chuan", "chuang", "chui", "chun", "chuo",
        "da", "dai", "dan", "dang", "dao", "de", "dei", "den", "deng", "di", "dia", "dian", "diao", "die", "ding", "diu", "dong", "dou", "du", "duan", "dui", "dun", "duo",
        "e", "ei", "en", "eng", "er",
        "fa", "fan", "fang", "fei", "fen", "feng", "fiao", "fo", "fou", "fu",
        "ga", "gai", "gan", "gang", "gao", "ge", "gei", "gen", "geng", "gong", "gou", "gu", "gua", "guai", "guan", "guang", "gui", "gun", "guo",
        "ha", "hai", "han", "hang", "hao", "he", "hei", "hen", "heng", "hm", "hng", "hong", "hou", "hu", "hua", "huai", "huan", "huang", "hui", "hun", "huo",
        "ji", "jia", "jian", "jiang", "jiao", "jie", "jin", "jing", "jiong", "jiu", "ju", "juan", "jue", "jun",
        "ka", "kai", "kan", "kang", "kao", "ke", "kei", "ken", "keng", "kong", "kou", "ku", "kua", "kuai", "kuan", "kuang", "kui", "kun", "kuo",
        "la", "lai", "lan", "lang", "lao", "le", "lei", "leng", "li", "lia", "lian", "liang", "liao", "lie", "lin", "ling", "liu", "lo", "long", "lou", "lu", "luan", "lun", "luo", "lv", "lve",
        "m", "ma", "mai", "man", "mang", "mao", "me", "mei", "men", "meng", "mi", "mian", "miao", "mie", "min", "ming", "miu", "mo", "mou", "mu",
        "n", "na", "nai", "nan", "nang", "nao", "ne", "nei", "nen", "neng", "ng", "ni", "nian", "niang", "niao", "nie", "nin", "ning", "niu", "nong", "nou", "nu", "nuan", "nun", "nuo", "nv", "nve",
        "o", "ou",
        "pa", "pai", "pan", "pang", "pao", "pei", "pen", "peng", "pi", "pian", "piao", "pie", "pin", "ping", "po", "pou", "pu",
        "qi", "qia", "qian", "qiang", "qiao", "qie", "qin", "qing", "qiong", "qiu", "qu", "quan", "que", "qun",
        "r", "ran", "rang", "rao", "re", "ren", "reng", "ri", "rong", "rou", "ru", "rua", "ruan", "rui", "run", "ruo",
        "sa", "sai", "san", "sang", "sao", "se", "sei", "sen", "seng", "si", "song", "sou", "su", "suan", "sui", "sun", "suo",
        "sha", "shai", "shan", "shang", "shao", "she", "shei", "shen", "sheng", "shi", "shou", "shu", "shua", "shuai", "shuan", "shuang", "shui", "shun", "shuo",
        "ta", "tai", "tan", "tang", "tao", "te", "tei", "teng", "ti", "tian", "tiao", "tie", "ting", "tong", "tou", "tu", "tuan", "tui", "tun", "tuo",
        "wa", "wai", "wan", "wang", "wei", "wen", "weng", "wo", "wu",
        "xi", "xia", "xian", "xiang", "xiao", "xie", "xin", "xing", "xiong", "xiu", "xu", "xuan", "xue", "xun",
        "ya", "yan", "yang", "yao", "ye", "yi", "yin", "ying", "yo", "yong", "you", "yu", "yuan", "yue", "yun",
        "za", "zai", "zan", "zang", "zao", "ze", "zei", "zen", "zeng", "zi", "zong", "zou", "zu", "zuan", "zui", "zun", "zuo",
        "zha", "zhai", "zhan", "zhang", "zhao", "zhe", "zhei", "zhen", "zheng", "zhi", "zhong", "zhou", "zhu", "zhua", "zhuai", "zhuan", "zhuang", "zhui", "zhun", "zhuo"
    };

    private static readonly string[] AllInitials =
    {
        "b", "p", "m", "f", "d", "t", "n", "l",
        "g", "k", "h", "j", "q", "x", "r",
        "z", "c", "s", "y", "w",
        "zh", "ch", "sh"
    };

    private static readonly FrozenSet<string> ValidSyllablesSet =
        AllSyllables.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> ValidInitialsSet =
        AllInitials.ToFrozenSet(StringComparer.Ordinal);

    // Vowel-bearing syllables used as full tokens during IME segmentation so bare
    // consonant interjections (m, n, r, ng, hm, hng) do not hijack initial abbreviations
    // such as "nh" (ni hao), "ng" (na ge), or "hm" (hao ma).
    private static readonly FrozenSet<string> FullSegmentationSyllablesSet =
        AllSyllables.Where(ContainsVowel).ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> ValidPrefixesSet = BuildPrefixSet();

    /// <summary>Maximum character length of any valid Mandarin Pinyin syllable (6: chuang/shuang/zhuang).</summary>
    public static int MaxSyllableLength { get; } = AllSyllables.Max(static s => s.Length);

    /// <summary>Complete standard Mandarin Pinyin syllable set (lowercase, <c>v</c> for <c>ü</c>).</summary>
    public static IReadOnlySet<string> ValidSyllables => ValidSyllablesSet;

    /// <summary>Valid Mandarin Pinyin initials (single consonants plus <c>zh</c>, <c>ch</c>, <c>sh</c>).</summary>
    public static IReadOnlySet<string> ValidInitials => ValidInitialsSet;

    /// <summary>Normalizes a raw syllable by trimming, lowercasing, and mapping <c>ü</c>/<c>u:</c> to <c>v</c>.</summary>
    public static string NormalizeSyllable(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var normalized = raw.Normalize(NormalizationForm.FormC).Trim().ToLowerInvariant();
        if (normalized.Contains("u:", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("u:", "v", StringComparison.Ordinal);
        }

        if (normalized.Contains('ü'))
        {
            normalized = normalized.Replace('ü', 'v');
        }

        return normalized;
    }

    /// <summary>Checks whether the normalized syllable is in <see cref="ValidSyllables"/>.</summary>
    public static bool IsValidSyllable(string syllable)
    {
        var normalized = NormalizeSyllable(syllable);
        return normalized.Length > 0 && ValidSyllablesSet.Contains(normalized);
    }

    /// <summary>Checks whether the lowercase token is in <see cref="ValidInitials"/>.</summary>
    public static bool IsValidInitial(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        return ValidInitialsSet.Contains(token.Trim().ToLowerInvariant());
    }

    /// <summary>
    /// Checks whether a normalized string is a prefix of at least one standard vowel-bearing syllable
    /// (e.g. <c>zhon</c> for <c>zhong</c>).
    /// </summary>
    public static bool IsValidSyllablePrefix(string prefix)
    {
        var normalized = NormalizeSyllable(prefix);
        return normalized.Length > 0 && ValidPrefixesSet.Contains(normalized);
    }

    /// <summary>
    /// Returns the single first letter of a normalized syllable (e.g., <c>ni</c> → <c>n</c>,
    /// <c>zhong</c> → <c>z</c>, <c>lv</c> → <c>l</c>), matching <c>entries.initials</c> in <c>data/pinyin_dict.db</c>.
    /// </summary>
    public static string GetFirstLetterInitial(string syllable)
    {
        var normalized = NormalizeSyllable(syllable);
        return normalized.Length > 0 ? normalized[0].ToString() : string.Empty;
    }

    /// <summary>
    /// Checks whether a dictionary syllable matches a segmented <see cref="SyllableToken"/>.
    /// Full tokens require exact match; initial/prefix tokens match by prefix (<c>zh</c> matches <c>zhong</c> but not <c>zu</c>).
    /// </summary>
    public static bool MatchesToken(string fullSyllable, SyllableToken token)
    {
        ArgumentNullException.ThrowIfNull(token);

        var normalizedFull = NormalizeSyllable(fullSyllable);
        var normalizedToken = NormalizeSyllable(token.Text);
        if (normalizedFull.Length == 0 || normalizedToken.Length == 0)
        {
            return false;
        }

        return token.IsInitialOnly
            ? normalizedFull.StartsWith(normalizedToken, StringComparison.Ordinal)
            : string.Equals(normalizedFull, normalizedToken, StringComparison.Ordinal);
    }

    internal static bool IsFullSegmentationSyllable(string normalizedLower)
        => FullSegmentationSyllablesSet.Contains(normalizedLower);

    internal static bool IsValidInitialNormalized(string normalizedLower)
        => ValidInitialsSet.Contains(normalizedLower);

    internal static bool IsValidSyllablePrefixNormalized(string normalizedLower)
        => ValidPrefixesSet.Contains(normalizedLower);

    private static bool ContainsVowel(string syllable)
    {
        foreach (var ch in syllable)
        {
            if (ch is 'a' or 'e' or 'i' or 'o' or 'u' or 'v')
            {
                return true;
            }
        }

        return false;
    }

    private static FrozenSet<string> BuildPrefixSet()
    {
        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var syllable in FullSegmentationSyllablesSet)
        {
            for (var len = 1; len <= syllable.Length; len++)
            {
                prefixes.Add(syllable[..len]);
            }
        }

        return prefixes.ToFrozenSet(StringComparer.Ordinal);
    }
}

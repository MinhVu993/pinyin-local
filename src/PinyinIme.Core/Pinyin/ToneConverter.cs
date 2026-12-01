using System.Collections.Frozen;
using System.Text;

namespace PinyinIme.Core.Pinyin;

/// <summary>
/// Converts between numbered Pinyin (<c>ni3</c>, <c>lu:4</c>, <c>lv4</c>), tone-marked Pinyin (<c>nǐ</c>, <c>lǜ</c>),
/// and plain ASCII Pinyin (<c>ni</c>, <c>lv</c>) using official Hanyu Pinyin tone placement rules.
/// </summary>
public static class ToneConverter
{
    private static readonly FrozenDictionary<char, string> VowelToneMarks = new Dictionary<char, string>
    {
        ['a'] = "āáǎà",
        ['e'] = "ēéěè",
        ['i'] = "īíǐì",
        ['o'] = "ōóǒò",
        ['u'] = "ūúǔù",
        ['ü'] = "ǖǘǚǜ"
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<char, char> TonedToBaseUmlaut = BuildTonedToBaseMap(useVForUmlaut: false);
    private static readonly FrozenDictionary<char, char> TonedToPlainAscii = BuildTonedToBaseMap(useVForUmlaut: true);

    /// <summary>
    /// Converts a single numbered Pinyin syllable to tone-marked Pinyin
    /// (e.g., <c>ni3</c> → <c>nǐ</c>, <c>lv4</c>/<c>lu:4</c> → <c>lǜ</c>, <c>liu2</c> → <c>liú</c>,
    /// <c>guai4</c> → <c>guài</c>, <c>de5</c> → <c>de</c>, <c>nve4</c> → <c>nüè</c>).
    /// </summary>
    public static string NumberedToTone(string numberedSyllable)
    {
        if (string.IsNullOrWhiteSpace(numberedSyllable))
        {
            return string.Empty;
        }

        var s = numberedSyllable.Normalize(NormalizationForm.FormC).Trim().ToLowerInvariant();
        if (s.Length == 0)
        {
            return string.Empty;
        }

        var tone = 0;
        var lastChar = s[^1];
        if (lastChar is >= '0' and <= '5')
        {
            tone = lastChar - '0';
            s = s[..^1];
        }

        if (s.Length == 0)
        {
            return string.Empty;
        }

        var baseText = s
            .Replace("u:", "ü", StringComparison.Ordinal)
            .Replace('v', 'ü');

        if (tone is < 1 or > 4)
        {
            return baseText;
        }

        var unmarked = StripMarksToUmlaut(baseText);
        var vowelIndex = FindToneTargetVowelIndex(unmarked);
        if (vowelIndex < 0)
        {
            return unmarked;
        }

        var markedVowel = VowelToneMarks[unmarked[vowelIndex]][tone - 1];
        return string.Create(
            unmarked.Length,
            (unmarked, vowelIndex, markedVowel),
            static (span, state) =>
            {
                state.unmarked.AsSpan().CopyTo(span);
                span[state.vowelIndex] = state.markedVowel;
            });
    }

    /// <summary>
    /// Converts a space-separated numbered Pinyin phrase to tone-marked Pinyin
    /// (e.g., <c>"ni3 hao3"</c> → <c>"nǐ hǎo"</c>).
    /// </summary>
    public static string NumberedPhraseToTone(string numberedPhrase)
    {
        if (string.IsNullOrWhiteSpace(numberedPhrase))
        {
            return string.Empty;
        }

        var parts = numberedPhrase.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(numberedPhrase.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            var converted = NumberedToTone(parts[i]);
            if (converted.Length == 0)
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(converted);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Strips tone marks and trailing tone digits (<c>0</c>–<c>5</c>), converts <c>ü</c>/<c>u:</c> to <c>v</c>,
    /// and lowercases the result (e.g., <c>"nǐ hǎo"</c> → <c>"ni hao"</c>, <c>"lǜ sè"</c> → <c>"lv se"</c>,
    /// <c>"lu:4"</c> → <c>"lv"</c>).
    /// </summary>
    public static string StripToneToPlain(string toneOrNumbered)
    {
        if (string.IsNullOrWhiteSpace(toneOrNumbered))
        {
            return string.Empty;
        }

        var normalized = toneOrNumbered.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        var tokens = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(normalized.Length);
        for (var i = 0; i < tokens.Length; i++)
        {
            var plainToken = StripTokenToPlain(tokens[i]);
            if (plainToken.Length == 0)
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(plainToken);
        }

        return sb.ToString();
    }

    private static int FindToneTargetVowelIndex(string syllable)
    {
        var aIndex = syllable.IndexOf('a');
        if (aIndex >= 0)
        {
            return aIndex;
        }

        var eIndex = syllable.IndexOf('e');
        if (eIndex >= 0)
        {
            return eIndex;
        }

        var ouIndex = syllable.IndexOf("ou", StringComparison.Ordinal);
        if (ouIndex >= 0)
        {
            return ouIndex;
        }

        for (var i = syllable.Length - 1; i >= 0; i--)
        {
            if (VowelToneMarks.ContainsKey(syllable[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static string StripMarksToUmlaut(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            sb.Append(TonedToBaseUmlaut.TryGetValue(ch, out var baseChar) ? baseChar : ch);
        }

        return sb.ToString();
    }

    private static string StripTokenToPlain(string token)
    {
        var replaced = token.Contains("u:", StringComparison.Ordinal)
            ? token.Replace("u:", "v", StringComparison.Ordinal)
            : token;

        var sb = new StringBuilder(replaced.Length);
        for (var i = 0; i < replaced.Length; i++)
        {
            var ch = replaced[i];
            if (ch is >= '0' and <= '5'
                && sb.Length > 0
                && char.IsLetter(sb[^1])
                && (i == replaced.Length - 1 || replaced[i + 1] == '\''))
            {
                continue;
            }

            if (ch == 'ü')
            {
                sb.Append('v');
            }
            else if (TonedToPlainAscii.TryGetValue(ch, out var plainChar))
            {
                sb.Append(plainChar);
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static FrozenDictionary<char, char> BuildTonedToBaseMap(bool useVForUmlaut)
    {
        var map = new Dictionary<char, char>
        {
            ['ê'] = 'e',
            ['ế'] = 'e',
            ['ề'] = 'e'
        };

        foreach (var (vowel, marks) in VowelToneMarks)
        {
            var target = useVForUmlaut && vowel == 'ü' ? 'v' : vowel;
            foreach (var marked in marks)
            {
                map[marked] = target;
            }
        }

        return map.ToFrozenDictionary();
    }
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;

namespace PinyinIme.Core.Text;

/// <summary>
/// Generates short, readable, unique snippet triggers from a snippet's title or content
/// (supporting Vietnamese diacritics, ASCII/English words, and Chinese text via optional dictionary lookup).
/// </summary>
public static partial class SnippetTriggerGenerator
{
    [GeneratedRegex(@"\{[a-zA-Z_]+\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    public static string Suggest(
        string? title,
        string? content,
        Func<string, bool>? isTaken = null,
        IDictionaryRepository? dictionary = null)
    {
        var baseTrigger = BuildBaseTrigger(title, dictionary);
        if (string.IsNullOrEmpty(baseTrigger))
        {
            baseTrigger = BuildBaseTrigger(content, dictionary);
        }

        if (string.IsNullOrEmpty(baseTrigger))
        {
            baseTrigger = "mau";
        }

        var normalized = JsonSnippetStore.NormalizeTrigger(baseTrigger);
        if (string.IsNullOrEmpty(normalized))
        {
            normalized = "mau";
        }

        if (isTaken is null || !isTaken(normalized))
        {
            return normalized;
        }

        for (var suffix = 2; suffix < 10_000; suffix++)
        {
            var suffixStr = suffix.ToString(CultureInfo.InvariantCulture);
            var maxPrefixLen = Math.Max(1, SnippetEntry.MaxTriggerLength - suffixStr.Length);
            var prefix = normalized.Length > maxPrefixLen ? normalized[..maxPrefixLen] : normalized;
            var candidate = prefix + suffixStr;
            if (!isTaken(candidate))
            {
                return candidate;
            }
        }

        return normalized;
    }

    private static string BuildBaseTrigger(string? raw, IDictionaryRepository? dictionary)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cleaned = PlaceholderRegex().Replace(raw, " ").Trim();
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        // 1. Extract ASCII/Vietnamese words (stripping Vietnamese diacritics).
        var asciiWords = ExtractAsciiWords(cleaned);
        if (asciiWords.Count > 0)
        {
            if (asciiWords.Count == 1)
            {
                var single = asciiWords[0];
                return single.Length <= 10 ? single : single[..10];
            }

            // Use initials for 2+ words (e.g., "Báo giá giao hàng" -> "bggh", "Chữ ký" -> "ck").
            var sb = new StringBuilder(Math.Min(asciiWords.Count, 8));
            for (var i = 0; i < asciiWords.Count && sb.Length < 8; i++)
            {
                sb.Append(asciiWords[i][0]);
            }

            return sb.ToString();
        }

        // 2. Fallback for pure Chinese title/content: use Pinyin initials when dictionary is available.
        if (dictionary is not null)
        {
            var sb = new StringBuilder(8);
            foreach (var rune in cleaned.EnumerateRunes())
            {
                if (sb.Length >= 8)
                {
                    break;
                }

                var ch = rune.ToString();
                var reading = dictionary.GetBestReadingForChar(ch);
                if (reading is not null && !string.IsNullOrWhiteSpace(reading.PinyinPlain))
                {
                    var first = char.ToLowerInvariant(reading.PinyinPlain[0]);
                    if (first is >= 'a' and <= 'z')
                    {
                        sb.Append(first);
                    }
                }
            }

            if (sb.Length > 0)
            {
                return sb.ToString();
            }
        }

        return string.Empty;
    }

    private static List<string> ExtractAsciiWords(string text)
    {
        var folded = RemoveVietnameseDiacritics(text);
        var words = new List<string>(8);
        var current = new StringBuilder();

        foreach (var ch in folded)
        {
            var lower = char.ToLowerInvariant(ch);
            if (lower is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                current.Append(lower);
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    private static string RemoveVietnameseDiacritics(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (ch == 'đ')
            {
                sb.Append('d');
            }
            else if (ch == 'Đ')
            {
                sb.Append('D');
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}


using System.Text;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;

namespace PinyinIme.Core.Text;

public sealed record CharBreakdownItem(
    string Char,
    string PinyinTone,
    string HanViet,
    string MeaningVi);

public sealed record HoverLookupResult(
    string OriginalText,
    string SimplifiedText,
    string PinyinTone,
    string HanViet,
    string MeaningVi,
    IReadOnlyList<CharBreakdownItem> CharBreakdown);

/// <summary>
/// 100% offline Hanzi lookup service for Hover Translate.
/// Supports Simplified and Traditional text via <see cref="IScriptConverter"/>,
/// Maximum Forward Matching (up to 6 characters), and single-character fallback.
/// </summary>
public sealed class HanziLookupService
{
    private const int MaxMatchLength = 6;
    private const int MaxLookbackChars = 2;

    private readonly IDictionaryRepository _dictionary;
    private readonly IScriptConverter _scriptConverter;

    public HanziLookupService(IDictionaryRepository dictionary, IScriptConverter scriptConverter)
    {
        _dictionary = dictionary ?? throw new ArgumentNullException(nameof(dictionary));
        _scriptConverter = scriptConverter ?? throw new ArgumentNullException(nameof(scriptConverter));
    }

    public static bool IsHanziRune(Rune rune)
    {
        var v = rune.Value;
        return (v >= 0x4E00 && v <= 0x9FFF)
            || (v >= 0x3400 && v <= 0x4DBF)
            || (v >= 0xF900 && v <= 0xFAFF)
            || (v >= 0x20000 && v <= 0x323AF);
    }

    public HoverLookupResult? LookupAt(string? text, int anchorIndex = 0)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var runes = new List<(Rune Rune, int Utf16Start, bool IsHanzi)>(text.Length);
        var utf16Offset = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            runes.Add((rune, utf16Offset, IsHanziRune(rune)));
            utf16Offset += rune.Utf16SequenceLength;
        }

        var clampedAnchor = Math.Clamp(anchorIndex, 0, Math.Max(0, text.Length - 1));
        var nearestHanziRuneIdx = FindNearestHanziRuneIndex(runes, clampedAnchor);
        if (nearestHanziRuneIdx < 0)
        {
            return null;
        }

        // Extract the contiguous Hanzi run containing nearestHanziRuneIdx.
        var runStart = nearestHanziRuneIdx;
        while (runStart > 0 && runes[runStart - 1].IsHanzi && (nearestHanziRuneIdx - runStart) < MaxLookbackChars)
        {
            runStart--;
        }

        var runEnd = nearestHanziRuneIdx;
        while (runEnd + 1 < runes.Count && runes[runEnd + 1].IsHanzi && (runEnd - nearestHanziRuneIdx) < 7)
        {
            runEnd++;
        }

        var runLength = runEnd - runStart + 1;
        var runRunes = new string[runLength];
        for (var i = 0; i < runLength; i++)
        {
            runRunes[i] = runes[runStart + i].Rune.ToString();
        }

        var anchorInRun = nearestHanziRuneIdx - runStart;

        // 1. Try Maximum Forward Matching starting at anchorInRun, and also 1..2 chars before
        //    in case the cursor landed on the 2nd or 3rd character of a multi-char word.
        DictEntry? bestEntry = null;
        string? bestOriginal = null;
        string? bestSimplified = null;
        var bestLen = 0;
        var bestStartsAtAnchor = false;

        for (var lookback = 0; lookback <= Math.Min(MaxLookbackChars, anchorInRun); lookback++)
        {
            var start = anchorInRun - lookback;
            var minLenToCoverAnchor = Math.Max(2, lookback + 1);
            var maxLen = Math.Min(MaxMatchLength, runLength - start);

            for (var len = maxLen; len >= minLenToCoverAnchor; len--)
            {
                if (len < bestLen)
                {
                    break;
                }

                var originalSlice = string.Join(string.Empty, runRunes, start, len);
                var simplifiedSlice = _scriptConverter.ConvertFromAny(originalSlice, ChineseScriptMode.Simplified);
                var matches = _dictionary.QueryBySimplified(simplifiedSlice, limit: 1);
                if (matches.Count == 0)
                {
                    continue;
                }

                var entry = matches[0];
                var startsAtAnchor = lookback == 0;
                if (len > bestLen
                    || (len == bestLen && startsAtAnchor && !bestStartsAtAnchor)
                    || (len == bestLen && startsAtAnchor == bestStartsAtAnchor && bestEntry is not null && entry.Freq > bestEntry.Freq))
                {
                    bestEntry = entry;
                    bestOriginal = originalSlice;
                    bestSimplified = simplifiedSlice;
                    bestLen = len;
                    bestStartsAtAnchor = startsAtAnchor;
                }

                break; // Longest match for this start offset found
            }
        }

        if (bestEntry is not null && bestOriginal is not null && bestSimplified is not null)
        {
            var breakdown = BuildCharBreakdown(bestOriginal, bestSimplified);
            return new HoverLookupResult(
                OriginalText: bestOriginal,
                SimplifiedText: bestSimplified,
                PinyinTone: bestEntry.PinyinTone,
                HanViet: bestEntry.HanViet,
                MeaningVi: bestEntry.MeaningVi,
                CharBreakdown: breakdown);
        }

        // 2. Fallback to single-character lookup at anchorInRun.
        var singleOriginal = runRunes[anchorInRun];
        var singleSimplified = _scriptConverter.ConvertFromAny(singleOriginal, ChineseScriptMode.Simplified);

        var singleEntries = _dictionary.QueryBySimplified(singleSimplified, limit: 1);
        if (singleEntries.Count > 0)
        {
            var entry = singleEntries[0];
            var breakdown = BuildCharBreakdown(singleOriginal, singleSimplified);
            return new HoverLookupResult(
                OriginalText: singleOriginal,
                SimplifiedText: singleSimplified,
                PinyinTone: entry.PinyinTone,
                HanViet: entry.HanViet,
                MeaningVi: entry.MeaningVi,
                CharBreakdown: breakdown);
        }

        var charReading = _dictionary.GetBestReadingForChar(singleSimplified);
        if (charReading is not null)
        {
            var item = new CharBreakdownItem(
                Char: singleOriginal,
                PinyinTone: charReading.PinyinTone,
                HanViet: charReading.HanViet,
                MeaningVi: charReading.MeaningVi);
            return new HoverLookupResult(
                OriginalText: singleOriginal,
                SimplifiedText: singleSimplified,
                PinyinTone: charReading.PinyinTone,
                HanViet: charReading.HanViet,
                MeaningVi: charReading.MeaningVi,
                CharBreakdown: new[] { item });
        }

        return null;
    }

    private IReadOnlyList<CharBreakdownItem> BuildCharBreakdown(string original, string simplified)
    {
        var origRunes = original.EnumerateRunes().ToList();
        var simpRunes = simplified.EnumerateRunes().ToList();
        var count = Math.Min(Math.Min(origRunes.Count, simpRunes.Count), MaxMatchLength);
        var list = new List<CharBreakdownItem>(count);

        for (var i = 0; i < count; i++)
        {
            var origChar = origRunes[i].ToString();
            var simpChar = simpRunes[i].ToString();
            var reading = _dictionary.GetBestReadingForChar(simpChar);
            list.Add(new CharBreakdownItem(
                Char: origChar,
                PinyinTone: reading?.PinyinTone ?? string.Empty,
                HanViet: reading?.HanViet ?? string.Empty,
                MeaningVi: reading?.MeaningVi ?? string.Empty));
        }

        return list;
    }

    private static int FindNearestHanziRuneIndex(
        List<(Rune Rune, int Utf16Start, bool IsHanzi)> runes,
        int clampedAnchorUtf16)
    {
        var bestIdx = -1;
        var bestDist = int.MaxValue;

        for (var i = 0; i < runes.Count; i++)
        {
            if (!runes[i].IsHanzi)
            {
                continue;
            }

            var start = runes[i].Utf16Start;
            var end = start + runes[i].Rune.Utf16SequenceLength - 1;
            var dist = clampedAnchorUtf16 < start
                ? start - clampedAnchorUtf16
                : clampedAnchorUtf16 > end
                    ? clampedAnchorUtf16 - end
                    : 0;

            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
                if (dist == 0)
                {
                    break;
                }
            }
        }

        return bestIdx;
    }
}

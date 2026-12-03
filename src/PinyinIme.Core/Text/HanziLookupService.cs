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
    IReadOnlyList<CharBreakdownItem> CharBreakdown,
    bool IsSentenceMode = false,
    string? OfflineGlossFallback = null);

/// <summary>
/// 100% offline Hanzi lookup service for Hover Translate.
/// Supports Simplified and Traditional text via <see cref="IScriptConverter"/>,
/// Maximum Forward Matching (up to 6 characters), and single-character fallback.
/// </summary>
public sealed class HanziLookupService
{
    private const int MaxMatchLength = 6;
    private const int MaxLookbackChars = 2;
    private const int MaxSentenceChars = 400;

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

    public HoverLookupResult? LookupSentence(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return null;
        }

        var cleaned = rawText.Trim();
        if (cleaned.Length > MaxSentenceChars)
        {
            cleaned = cleaned[..MaxSentenceChars].TrimEnd();
        }

        var runes = cleaned.EnumerateRunes().ToList();
        var hanziCount = 0;
        var hasSpaceOrAsciiOrSentencePunct = false;

        foreach (var rune in runes)
        {
            if (IsHanziRune(rune))
            {
                hanziCount++;
            }
            else if (Rune.IsWhiteSpace(rune) || IsAsciiWordChar(rune) || IsSentencePunctuation(rune))
            {
                hasSpaceOrAsciiOrSentencePunct = true;
            }
        }

        if (hanziCount == 0)
        {
            return null;
        }

        if (hanziCount <= 4 && !hasSpaceOrAsciiOrSentencePunct)
        {
            return LookupAt(cleaned, 0);
        }

        var simplifiedSentence = _scriptConverter.ConvertFromAny(cleaned, ChineseScriptMode.Simplified);
        var pinyinBuilder = new StringBuilder(cleaned.Length * 4);
        var glossParts = new List<string>();
        var seenGlossKeys = new HashSet<string>(StringComparer.Ordinal);
        var prevWasOpenBracket = false;

        var i = 0;
        while (i < runes.Count)
        {
            var r = runes[i];
            if (Rune.IsWhiteSpace(r))
            {
                i++;
                continue;
            }

            if (IsHanziRune(r))
            {
                // Find contiguous Hanzi run length up to MaxMatchLength
                var maxRun = 1;
                while (maxRun < MaxMatchLength && i + maxRun < runes.Count && IsHanziRune(runes[i + maxRun]))
                {
                    maxRun++;
                }

                DictEntry? matchedEntry = null;
                string? matchedOrig = null;
                var matchedLen = 0;

                for (var len = maxRun; len >= 2; len--)
                {
                    var origSlice = ConcatRunes(runes, i, len);
                    var simpSlice = _scriptConverter.ConvertFromAny(origSlice, ChineseScriptMode.Simplified);
                    var matches = _dictionary.QueryBySimplified(simpSlice, limit: 1);
                    if (matches.Count > 0)
                    {
                        matchedEntry = matches[0];
                        matchedOrig = origSlice;
                        matchedLen = len;
                        break;
                    }
                }

                if (matchedEntry is not null && matchedOrig is not null)
                {
                    AppendToken(pinyinBuilder, matchedEntry.PinyinTone, prevWasOpenBracket);
                    prevWasOpenBracket = false;

                    if (!string.IsNullOrWhiteSpace(matchedEntry.MeaningVi) && seenGlossKeys.Add(matchedOrig))
                    {
                        glossParts.Add($"{matchedOrig}: {ShortenGloss(matchedEntry.MeaningVi)}");
                    }

                    i += matchedLen;
                    continue;
                }

                // Single-character fallback
                var singleOrig = r.ToString();
                var singleSimp = _scriptConverter.ConvertFromAny(singleOrig, ChineseScriptMode.Simplified);
                var singleEntries = _dictionary.QueryBySimplified(singleSimp, limit: 1);
                string? pinyinTone = null;
                string? meaningVi = null;

                if (singleEntries.Count > 0)
                {
                    pinyinTone = singleEntries[0].PinyinTone;
                    meaningVi = singleEntries[0].MeaningVi;
                }
                else
                {
                    var reading = _dictionary.GetBestReadingForChar(singleSimp);
                    if (reading is not null)
                    {
                        pinyinTone = reading.PinyinTone;
                        meaningVi = reading.MeaningVi;
                    }
                }

                AppendToken(pinyinBuilder, string.IsNullOrWhiteSpace(pinyinTone) ? singleOrig : pinyinTone, prevWasOpenBracket);
                prevWasOpenBracket = false;

                if (!string.IsNullOrWhiteSpace(meaningVi) && glossParts.Count < 8 && seenGlossKeys.Add(singleOrig))
                {
                    glossParts.Add($"{singleOrig}: {ShortenGloss(meaningVi)}");
                }

                i++;
                continue;
            }

            if (IsOpenBracket(r))
            {
                AppendToken(pinyinBuilder, r.ToString(), prevWasOpenBracket);
                prevWasOpenBracket = true;
                i++;
                continue;
            }

            if (IsClosingOrAttachedPunctuation(r))
            {
                pinyinBuilder.Append(r.ToString());
                prevWasOpenBracket = false;
                i++;
                continue;
            }

            // Consume contiguous ASCII / non-Hanzi token (e.g., MPR, 12/05, 11:30)
            var tokenStart = i;
            var tokenSb = new StringBuilder();
            while (i < runes.Count
                && !Rune.IsWhiteSpace(runes[i])
                && !IsHanziRune(runes[i])
                && !IsOpenBracket(runes[i])
                && !IsCjkPunctuation(runes[i]))
            {
                tokenSb.Append(runes[i].ToString());
                i++;
            }

            if (i == tokenStart)
            {
                tokenSb.Append(r.ToString());
                i++;
            }

            AppendToken(pinyinBuilder, tokenSb.ToString(), prevWasOpenBracket);
            prevWasOpenBracket = false;
        }

        var offlineGloss = glossParts.Count > 0 ? string.Join(" · ", glossParts) : string.Empty;

        return new HoverLookupResult(
            OriginalText: cleaned,
            SimplifiedText: simplifiedSentence,
            PinyinTone: pinyinBuilder.ToString().Trim(),
            HanViet: string.Empty,
            MeaningVi: offlineGloss,
            CharBreakdown: Array.Empty<CharBreakdownItem>(),
            IsSentenceMode: true,
            OfflineGlossFallback: offlineGloss);
    }

    private static string ConcatRunes(List<Rune> runes, int start, int count)
    {
        var sb = new StringBuilder(count * 2);
        for (var k = 0; k < count; k++)
        {
            sb.Append(runes[start + k].ToString());
        }

        return sb.ToString();
    }

    private static void AppendToken(StringBuilder sb, string token, bool prevWasOpenBracket)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        if (sb.Length > 0 && !prevWasOpenBracket)
        {
            sb.Append(' ');
        }

        sb.Append(token.Trim());
    }

    private static string ShortenGloss(string meaning)
    {
        var trimmed = meaning.Trim();
        var sepIdx = trimmed.IndexOfAny(new[] { ';', '；' });
        if (sepIdx > 0 && sepIdx < trimmed.Length)
        {
            trimmed = trimmed[..sepIdx].Trim();
        }

        return trimmed.Length <= 48 ? trimmed : trimmed[..48].TrimEnd() + "…";
    }

    private static bool IsAsciiWordChar(Rune rune)
    {
        var v = rune.Value;
        return (v >= 'A' && v <= 'Z') || (v >= 'a' && v <= 'z') || (v >= '0' && v <= '9');
    }

    private static bool IsSentencePunctuation(Rune rune)
    {
        var v = rune.Value;
        return v is '。' or '！' or '？' or '，' or '、' or '；' or '：'
            or '.' or ',' or '!' or '?' or ';' or ':' or '\r' or '\n';
    }

    private static bool IsCjkPunctuation(Rune rune)
    {
        var v = rune.Value;
        return (v >= 0x3000 && v <= 0x303F) || (v >= 0xFF00 && v <= 0xFFEF);
    }

    private static bool IsOpenBracket(Rune rune)
    {
        var v = rune.Value;
        return v is '(' or '[' or '{' or '（' or '【' or '「' or '『' or '《' or '〈';
    }

    private static bool IsClosingOrAttachedPunctuation(Rune rune)
    {
        var v = rune.Value;
        return v is '。' or '！' or '？' or '，' or '、' or '；' or '：'
            or '）' or '】' or '」' or '』' or '》' or '〉'
            or '.' or ',' or '!' or '?' or ';' or ':' or ')' or ']' or '}';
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

using System.Text;
using PinyinIme.Core.Models;
using PinyinIme.Core.Pinyin;
using PinyinIme.Core.Storage;

namespace PinyinIme.Core.Engine;

/// <summary>
/// Builds multi-segment Chinese sentences from full Pinyin syllable sequences using a
/// dynamic-programming Viterbi search over a phrase DAG (span lengths 1..6).
/// </summary>
public sealed class SentenceBuilder
{
    private const int MaxSpanLength = 6;
    private const int MaxMeaningLength = 45;

    // Approximate log10 total corpus count (sum of dictionary frequencies ~ 7.4e9 -> log10 ~ 9.87)
    // with headroom so dampened user_freq boosts never turn non-custom edge weights positive.
    // Non-custom DP weights are clamped <= MaxNonCustomDpWeight (-1.0), while custom words sit
    // strictly above them at CustomWordDpWeight (-0.5) and remain negative so longer multi-syllable
    // custom words always beat splitting into shorter custom words.
    private const double SegmentPenalty = 10.5;
    private const double UserBoostDpFactor = 0.35;
    private const double MaxNonCustomDpWeight = -1.0;
    private const double CustomWordDpWeight = -0.5;
    private const double CustomWordQualityScore = 7.5;

    private readonly IDictionaryRepository _dictionary;
    private readonly IUserLexiconStore _userLexicon;

    public SentenceBuilder(IDictionaryRepository dictionary, IUserLexiconStore userLexicon)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        ArgumentNullException.ThrowIfNull(userLexicon);

        _dictionary = dictionary;
        _userLexicon = userLexicon;
    }

    /// <summary>
    /// Computes the optimal multi-segment sentence candidate for a sequence of full Pinyin syllables.
    /// Returns <see langword="null"/> when fewer than 2 tokens are supplied, any token is initial-only,
    /// no complete path exists, or the optimal path is a single full-span match (already handled by ExactFull).
    /// </summary>
    public Candidate? BuildSentence(IReadOnlyList<SyllableToken> tokens, bool enableLearning, long nowUtc)
    {
        if (tokens is null || tokens.Count < 2)
        {
            return null;
        }

        var n = tokens.Count;
        var syllables = new string[n];
        for (var i = 0; i < n; i++)
        {
            var token = tokens[i];
            if (token is null || token.IsInitialOnly)
            {
                return null;
            }

            var normalized = PinyinTable.NormalizeSyllable(token.Text);
            if (normalized.Length == 0)
            {
                return null;
            }

            syllables[i] = normalized;
        }

        var dpScore = new double[n + 1];
        var backPrev = new int[n + 1];
        var backEdge = new SpanEdge?[n + 1];

        Array.Fill(dpScore, double.NegativeInfinity);
        Array.Fill(backPrev, -1);
        dpScore[0] = 0.0;

        var freqCache = enableLearning
            ? new Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>(StringComparer.Ordinal)
            : null;

        for (var i = 0; i < n; i++)
        {
            if (double.IsNegativeInfinity(dpScore[i]))
            {
                continue;
            }

            var maxSpan = Math.Min(MaxSpanLength, n - i);
            for (var spanLen = 1; spanLen <= maxSpan; spanLen++)
            {
                var spanPinyin = JoinSlice(syllables, i, spanLen);
                var edge = FindBestEdge(spanPinyin, syllables, i, spanLen, enableLearning, nowUtc, freqCache);
                if (edge is null)
                {
                    continue;
                }

                var candidateDp = dpScore[i] + edge.DpWeight;
                var nextPos = i + spanLen;
                if (candidateDp > dpScore[nextPos])
                {
                    dpScore[nextPos] = candidateDp;
                    backPrev[nextPos] = i;
                    backEdge[nextPos] = edge;
                }
            }
        }

        if (double.IsNegativeInfinity(dpScore[n]))
        {
            return null;
        }

        var segments = new List<SpanEdge>(n);
        var cursor = n;
        while (cursor > 0)
        {
            var edge = backEdge[cursor];
            var prev = backPrev[cursor];
            if (edge is null || prev < 0)
            {
                return null;
            }

            segments.Add(edge);
            cursor = prev;
        }

        // Single-span matches are already emitted by ExactFull / CustomWord tiers.
        if (segments.Count < 2)
        {
            return null;
        }

        segments.Reverse();

        var textBuilder = new StringBuilder(n * 2);
        var toneParts = new List<string>(segments.Count);
        var hanVietParts = new List<string>(segments.Count);
        var hasAnyHanViet = false;

        var syllableOffset = 0;
        foreach (var seg in segments)
        {
            textBuilder.Append(seg.SimplifiedText);

            var segTone = !string.IsNullOrWhiteSpace(seg.PinyinTone)
                ? seg.PinyinTone
                : SynthesizePinyinTone(seg.SimplifiedText, syllables, syllableOffset, seg.SpanLen);
            if (!string.IsNullOrWhiteSpace(segTone))
            {
                toneParts.Add(segTone);
            }

            var segHv = !string.IsNullOrWhiteSpace(seg.HanViet)
                ? seg.HanViet
                : SynthesizeHanViet(seg.SimplifiedText, syllables, syllableOffset, seg.SpanLen);
            if (!string.IsNullOrWhiteSpace(segHv))
            {
                hasAnyHanViet = true;
                hanVietParts.Add(segHv);
            }
            else
            {
                hanVietParts.Add(RepeatPlaceholder(CountRunes(seg.SimplifiedText)));
            }

            syllableOffset += seg.SpanLen;
        }

        var simplifiedText = textBuilder.ToString();
        var fullPinyin = string.Join(' ', syllables);
        var pinyinTone = string.Join(' ', toneParts);
        var hanViet = hasAnyHanViet ? string.Join(' ', hanVietParts) : string.Empty;
        var meaningVi = BuildConciseMeaning(segments);

        var totalChars = 0;
        for (var i = 0; i < n; i++)
        {
            totalChars += tokens[i].Length;
        }

        // Derive the sentence score directly from the Viterbi joint log-probability normalized by
        // input character length (invariant across competing segmentation paths like "tian qi" vs
        // "ti an qi"), shifted back onto the unigram log10 scale via SegmentPenalty.
        var normalizedDp = dpScore[n] * (3.0 / Math.Max(1, totalChars));
        var finalScore = Math.Max(0.0, SegmentPenalty + normalizedDp) + CandidateEngine.ViterbiSentenceBonus;
        if (enableLearning)
        {
            var wholeFreqs = GetFrequenciesCached(fullPinyin, freqCache);
            if (wholeFreqs.TryGetValue(simplifiedText, out var wholeEntry) && wholeEntry.UseCount > 0)
            {
                finalScore += CandidateEngine.ComputeUserBoost(wholeEntry.UseCount, wholeEntry.LastUsedUtc, nowUtc);
            }
        }

        return new Candidate(
            SimplifiedText: simplifiedText,
            DisplayText: simplifiedText,
            PinyinPlain: fullPinyin,
            PinyinTone: pinyinTone,
            HanViet: hanViet,
            MeaningVi: meaningVi,
            ConsumedSyllables: n,
            Score: finalScore,
            Kind: MatchKind.ViterbiSentence);
    }

    private SpanEdge? FindBestEdge(
        string spanPinyin,
        string[] syllables,
        int startIndex,
        int spanLen,
        bool enableLearning,
        long nowUtc,
        Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>? freqCache)
    {
        // 1. User custom words for this span always win decisively with a negative DP weight
        //    strictly above all non-custom edges (never overwritten by dictionary/user_freq).
        var customWords = _userLexicon.GetCustomWordsByPinyin(spanPinyin);
        if (customWords.Count > 0)
        {
            var topCustom = customWords[0];
            for (var i = 1; i < customWords.Count; i++)
            {
                if (customWords[i].Priority > topCustom.Priority)
                {
                    topCustom = customWords[i];
                }
            }

            var priorityTieBreaker = Math.Clamp(topCustom.Priority, -900, 1_000_000) * 1e-7;
            return new SpanEdge(
                SimplifiedText: topCustom.Phrase,
                PinyinTone: SynthesizePinyinTone(topCustom.Phrase, syllables, startIndex, spanLen),
                HanViet: topCustom.HanViet,
                MeaningVi: topCustom.MeaningVi,
                SpanLen: spanLen,
                DpWeight: CustomWordDpWeight + priorityTieBreaker,
                QualityScore: CustomWordQualityScore);
        }

        SpanEdge? best = null;
        IReadOnlyDictionary<string, UserFreqEntry>? userFreqs = enableLearning
            ? GetFrequenciesCached(spanPinyin, freqCache)
            : null;
        var hasUserFreqs = userFreqs is { Count: > 0 };

        // 2. Dictionary phrase entries (frequency-sorted; uses default limit 50 to share LRU cache).
        //    When userFreqs is empty, only index 0 can win; otherwise check index 0 + user-boosted rows.
        var entries = _dictionary.QueryByPinyin(spanPinyin);
        var entryLimit = hasUserFreqs ? entries.Count : Math.Min(1, entries.Count);
        for (var i = 0; i < entryLimit; i++)
        {
            var entry = entries[i];
            if (i > 0 && !userFreqs!.ContainsKey(entry.Simplified))
            {
                continue;
            }

            var (userCount, lastUsedUtc) = LookupUserFreq(userFreqs, entry.Simplified);
            var (dpWeight, quality) = ComputeNonCustomScores(entry.Freq, userCount, lastUsedUtc, nowUtc);

            if (IsBetterEdge(dpWeight, quality, best))
            {
                best = new SpanEdge(
                    SimplifiedText: entry.Simplified,
                    PinyinTone: entry.PinyinTone,
                    HanViet: entry.HanViet,
                    MeaningVi: entry.MeaningVi,
                    SpanLen: spanLen,
                    DpWeight: dpWeight,
                    QualityScore: quality);
            }
        }

        // 3. Single-character readings (preloaded in RAM, frequency-sorted) for length-1 spans.
        if (spanLen == 1)
        {
            var chars = _dictionary.GetCharReadings(spanPinyin);
            var charLimit = hasUserFreqs ? chars.Count : Math.Min(1, chars.Count);
            for (var i = 0; i < charLimit; i++)
            {
                var cr = chars[i];
                if (i > 0 && !userFreqs!.ContainsKey(cr.Char))
                {
                    continue;
                }

                var (userCount, lastUsedUtc) = LookupUserFreq(userFreqs, cr.Char);
                var (dpWeight, quality) = ComputeNonCustomScores(cr.Freq, userCount, lastUsedUtc, nowUtc);

                if (IsBetterEdge(dpWeight, quality, best))
                {
                    best = new SpanEdge(
                        SimplifiedText: cr.Char,
                        PinyinTone: cr.PinyinTone,
                        HanViet: cr.HanViet,
                        MeaningVi: cr.MeaningVi,
                        SpanLen: 1,
                        DpWeight: dpWeight,
                        QualityScore: quality);
                }
            }
        }

        // 4. Learned user_freq phrases not present in static entries (or beating lower-freq entries)
        if (hasUserFreqs)
        {
            foreach (var entry in userFreqs!.Values)
            {
                if (entry.UseCount <= 0 || string.IsNullOrWhiteSpace(entry.Phrase))
                {
                    continue;
                }

                var (dpWeight, quality) = ComputeNonCustomScores(baseFreq: 0, entry.UseCount, entry.LastUsedUtc, nowUtc);

                if (IsBetterEdge(dpWeight, quality, best))
                {
                    best = new SpanEdge(
                        SimplifiedText: entry.Phrase,
                        PinyinTone: SynthesizePinyinTone(entry.Phrase, syllables, startIndex, spanLen),
                        HanViet: SynthesizeHanViet(entry.Phrase, syllables, startIndex, spanLen),
                        MeaningVi: string.Empty,
                        SpanLen: spanLen,
                        DpWeight: dpWeight,
                        QualityScore: quality);
                }
            }
        }

        return best;
    }

    private static (double DpWeight, double QualityScore) ComputeNonCustomScores(
        int baseFreq,
        int userCount,
        long lastUsedUtc,
        long nowUtc)
    {
        var baseScore = Math.Log10(Math.Max(0, baseFreq) + 10.0);
        var userBoost = CandidateEngine.ComputeUserBoost(userCount, lastUsedUtc, nowUtc);
        var quality = baseScore + userBoost;
        var dpWeight = Math.Min((baseScore + UserBoostDpFactor * userBoost) - SegmentPenalty, MaxNonCustomDpWeight);
        return (dpWeight, quality);
    }

    private static bool IsBetterEdge(double dpWeight, double qualityScore, SpanEdge? currentBest)
    {
        if (currentBest is null)
        {
            return true;
        }

        var dpCmp = dpWeight.CompareTo(currentBest.DpWeight);
        return dpCmp != 0 ? dpCmp > 0 : qualityScore > currentBest.QualityScore;
    }

    private IReadOnlyDictionary<string, UserFreqEntry> GetFrequenciesCached(
        string pinyinPlain,
        Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>? cache)
    {
        if (cache is not null && cache.TryGetValue(pinyinPlain, out var cached))
        {
            return cached;
        }

        var loaded = _userLexicon.GetFrequenciesByPinyin(pinyinPlain);
        if (cache is not null)
        {
            cache[pinyinPlain] = loaded;
        }
        return loaded;
    }

    private string SynthesizePinyinTone(string text, string[] syllables, int offset, int spanLen)
    {
        var runes = ExtractRuneStrings(text);
        var parts = new List<string>(runes.Count);

        for (var i = 0; i < runes.Count; i++)
        {
            var preferred = i < spanLen ? syllables[offset + i] : null;
            var reading = _dictionary.GetBestReadingForChar(runes[i], preferred);
            if (reading is not null && !string.IsNullOrWhiteSpace(reading.PinyinTone))
            {
                parts.Add(reading.PinyinTone);
            }
            else if (preferred is not null)
            {
                parts.Add(preferred);
            }
        }

        return parts.Count > 0 ? string.Join(' ', parts) : JoinSlice(syllables, offset, spanLen);
    }

    private string SynthesizeHanViet(string text, string[] syllables, int offset, int spanLen)
    {
        var runes = ExtractRuneStrings(text);
        if (runes.Count == 0)
        {
            return string.Empty;
        }

        var parts = new string[runes.Count];
        var foundAny = false;

        for (var i = 0; i < runes.Count; i++)
        {
            var preferred = i < spanLen ? syllables[offset + i] : null;
            var reading = _dictionary.GetBestReadingForChar(runes[i], preferred);
            if (reading is not null && !string.IsNullOrWhiteSpace(reading.HanViet))
            {
                parts[i] = reading.HanViet;
                foundAny = true;
            }
            else
            {
                parts[i] = "-";
            }
        }

        return foundAny ? string.Join(' ', parts) : string.Empty;
    }

    private static string BuildConciseMeaning(List<SpanEdge> segments)
    {
        var meanings = new List<string>(segments.Count);
        foreach (var seg in segments)
        {
            if (!string.IsNullOrWhiteSpace(seg.MeaningVi))
            {
                meanings.Add(seg.MeaningVi.Trim());
            }
        }

        if (meanings.Count == 0)
        {
            return string.Empty;
        }

        var combined = string.Join(" · ", meanings);
        if (combined.Length <= MaxMeaningLength)
        {
            return combined;
        }

        var cut = combined.LastIndexOf(' ', MaxMeaningLength - 1);
        if (cut < 12)
        {
            cut = MaxMeaningLength - 1;
        }

        var prefix = combined[..cut].TrimEnd(' ', '·', ';', ',');
        return prefix.Length > 0
            ? prefix + "…"
            : combined[..(MaxMeaningLength - 1)] + "…";
    }

    private static (int UserCount, long LastUsedUtc) LookupUserFreq(
        IReadOnlyDictionary<string, UserFreqEntry>? userFreqs,
        string phrase)
    {
        if (userFreqs is not null && userFreqs.TryGetValue(phrase, out var entry))
        {
            return (entry.UseCount, entry.LastUsedUtc);
        }

        return (0, 0L);
    }

    private static string JoinSlice(string[] syllables, int start, int length)
    {
        if (length == 1)
        {
            return syllables[start];
        }

        return string.Join(' ', syllables, start, length);
    }

    private static List<string> ExtractRuneStrings(string text)
    {
        var list = new List<string>(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            list.Add(rune.ToString());
        }

        return list;
    }

    private static int CountRunes(string text)
    {
        var count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    private static string RepeatPlaceholder(int count)
    {
        if (count <= 1)
        {
            return "-";
        }

        var sb = new StringBuilder(count * 2 - 1);
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append('-');
        }

        return sb.ToString();
    }

    private sealed record SpanEdge(
        string SimplifiedText,
        string PinyinTone,
        string HanViet,
        string MeaningVi,
        int SpanLen,
        double DpWeight,
        double QualityScore);
}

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

    // Approximate log10 total corpus count (sum of dictionary frequencies ~ 7.4e9 -> log10 ~ 9.87).
    // Subtracting a fixed per-segment penalty turns each edge weight into an unigram log-probability,
    // which naturally rewards cohesive multi-character phrases over fragmented single characters
    // while still protecting high-frequency characters from being swallowed by rare phrases.
    // CustomWordDpScore stays strictly below SegmentPenalty so custom-word DP weights remain negative
    // (a 2-syllable custom word at ~-0.5 always beats splitting into two 1-syllable custom words at ~-1.0)
    // while still ranking above standard dictionary entries (~-1.61 max).
    private const double SegmentPenalty = 9.5;
    private const double CustomWordDpScore = 9.0;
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
        var weightedQualitySum = 0.0;

        var syllableOffset = 0;
        foreach (var seg in segments)
        {
            textBuilder.Append(seg.SimplifiedText);
            weightedQualitySum += seg.QualityScore * seg.SpanLen;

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

        var finalScore = (weightedQualitySum / n) + CandidateEngine.ViterbiSentenceBonus;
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
        SpanEdge? best = null;

        // 1. User custom words for this span take precedence within the DAG.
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
            best = new SpanEdge(
                SimplifiedText: topCustom.Phrase,
                PinyinTone: SynthesizePinyinTone(topCustom.Phrase, syllables, startIndex, spanLen),
                HanViet: topCustom.HanViet,
                MeaningVi: topCustom.MeaningVi,
                SpanLen: spanLen,
                DpWeight: (CustomWordDpScore + priorityTieBreaker) - SegmentPenalty,
                QualityScore: CustomWordQualityScore);
        }

        IReadOnlyDictionary<string, UserFreqEntry>? userFreqs = enableLearning
            ? GetFrequenciesCached(spanPinyin, freqCache)
            : null;

        // 2. Dictionary phrase entries (uses default limit 50 to share DictionaryRepository's LRU cache).
        var entries = _dictionary.QueryByPinyin(spanPinyin);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var (userCount, lastUsedUtc) = LookupUserFreq(userFreqs, entry.Simplified);
            var quality = CandidateEngine.ComputeScore(entry.Freq, userCount, lastUsedUtc, nowUtc, matchTypeBonus: 0.0);
            var dpWeight = quality - SegmentPenalty;

            if (best is null || dpWeight > best.DpWeight)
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

        // 3. Single-character readings (preloaded in RAM) ensure full coverage for length-1 spans.
        if (spanLen == 1)
        {
            var chars = _dictionary.GetCharReadings(spanPinyin);
            for (var i = 0; i < chars.Count; i++)
            {
                var cr = chars[i];
                var (userCount, lastUsedUtc) = LookupUserFreq(userFreqs, cr.Char);
                var quality = CandidateEngine.ComputeScore(cr.Freq, userCount, lastUsedUtc, nowUtc, matchTypeBonus: 0.0);
                var dpWeight = quality - SegmentPenalty;

                if (best is null || dpWeight > best.DpWeight)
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
        if (userFreqs is not null && userFreqs.Count > 0)
        {
            foreach (var entry in userFreqs.Values)
            {
                if (entry.UseCount <= 0 || string.IsNullOrWhiteSpace(entry.Phrase))
                {
                    continue;
                }

                var quality = CandidateEngine.ComputeScore(
                    baseFreq: 0,
                    entry.UseCount,
                    entry.LastUsedUtc,
                    nowUtc,
                    matchTypeBonus: 0.0);
                var dpWeight = quality - SegmentPenalty;

                if (best is null || dpWeight > best.DpWeight)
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

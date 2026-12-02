using System.Text;
using PinyinIme.Core.Models;
using PinyinIme.Core.Pinyin;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.Core.Engine;

/// <summary>
/// Generates, merges, ranks, and script-converts Chinese IME candidates across Top-K Pinyin
/// segmentation paths, combining user custom words, exact dictionary matches, Viterbi sentence
/// synthesis, initial/mixed abbreviations, and partial-commit prefix candidates.
/// </summary>
public sealed class CandidateEngine
{
    public const double ExactFullBonus = 4.0;
    public const double ViterbiSentenceBonus = 3.5;
    public const double ExactAbbreviationBonus = 2.0;
    public const double PrefixMaxBonus = 0.5;
    public const double CustomWordBaseScore = 1000.0;

    private const int DefaultMaxPaths = 4;
    private const int MaxPrefixSpanLength = 4;
    private const int MultiCharPrefixLimit = 15;
    private const int SingleCharPrefixLimit = 40;

    private readonly IDictionaryRepository _dictionary;
    private readonly IUserLexiconStore _userLexicon;
    private readonly IScriptConverter _scriptConverter;
    private readonly SyllableSegmenter _segmenter;
    private readonly SentenceBuilder _sentenceBuilder;

    public SyllableSegmenter Segmenter => _segmenter;

    internal IScriptConverter ScriptConverter => _scriptConverter;

    public CandidateEngine(
        IDictionaryRepository dictionary,
        IUserLexiconStore userLexicon,
        IScriptConverter scriptConverter,
        SyllableSegmenter? segmenter = null)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        ArgumentNullException.ThrowIfNull(userLexicon);
        ArgumentNullException.ThrowIfNull(scriptConverter);

        _dictionary = dictionary;
        _userLexicon = userLexicon;
        _scriptConverter = scriptConverter;
        _segmenter = segmenter ?? new SyllableSegmenter();
        _sentenceBuilder = new SentenceBuilder(dictionary, userLexicon);
    }

    /// <summary>
    /// Computes the composite candidate ranking score per Spec §3.2.
    /// </summary>
    public static double ComputeScore(int baseFreq, int userCount, long lastUsedUtc, long nowUtc, double matchTypeBonus)
    {
        double baseScore = Math.Log10(Math.Max(0, baseFreq) + 10.0);
        double userBoost = ComputeUserBoost(userCount, lastUsedUtc, nowUtc);
        return baseScore + userBoost + matchTypeBonus;
    }

    internal static double ComputeUserBoost(int userCount, long lastUsedUtc, long nowUtc)
    {
        double userScore = userCount > 0 ? 2.5 * Math.Log10(userCount + 1.0) : 0.0;
        double recencyBonus = 0.0;
        if (userCount > 0 && lastUsedUtc > 0)
        {
            double ageHours = Math.Max(0.0, (nowUtc - lastUsedUtc) / 3600.0);
            if (ageHours <= 24.0)
            {
                recencyBonus = 1.5;
            }
            else if (ageHours < 30.0 * 24.0)
            {
                recencyBonus = 1.5 * (1.0 - (ageHours - 24.0) / (29.0 * 24.0));
            }
        }

        return userScore + recencyBonus;
    }

    internal string ConvertScript(string text, ChineseScriptMode mode)
        => _scriptConverter.Convert(text, mode);

    /// <summary>
    /// Evaluates Top-K Pinyin segmentations of <paramref name="rawPinyin"/> and returns the winning
    /// <see cref="SegmentationPath"/> together with deduplicated, score-ranked, script-converted candidates.
    /// </summary>
    public (SegmentationPath? BestPath, IReadOnlyList<Candidate> Candidates) GenerateCandidates(
        string rawPinyin,
        UserSettings settings,
        long? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(rawPinyin))
        {
            return (null, Array.Empty<Candidate>());
        }

        var currentUtc = nowUtc ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var enableLearning = settings.EnableLearning;
        var compactRaw = NormalizeCompactKey(rawPinyin);
        var paths = settings.Scheme == PinyinScheme.Quanpin
            ? _segmenter.Segment(rawPinyin, maxPaths: DefaultMaxPaths)
            : ShuangpinDecoder.Decode(rawPinyin, settings.Scheme, maxPaths: DefaultMaxPaths);

        var freqCache = enableLearning
            ? new Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>(StringComparer.Ordinal)
            : null;

        var fullByText = new Dictionary<string, TrackedCandidate>(StringComparer.Ordinal);

        // Compact raw custom words (e.g. "pyv" -> "拼音越", or "nihao" -> "紧凑词") work even when
        // rawPinyin cannot be segmented into standard Mandarin syllables, without distorting BestPath.
        if (compactRaw.Length > 0)
        {
            var defaultConsumed = paths.Count > 0 ? paths[0].Tokens.Count : 1;
            AddCustomWords(compactRaw, defaultConsumed, sourcePath: null, pathIndex: int.MaxValue, fullByText);
        }

        if (paths.Count > 0)
        {
            // Evaluate ALL Top-K segmentation paths so ambiguous inputs ("keneng", "sange", "dangao")
            // discover true dictionary words even when they appear on paths[1..K-1].
            for (var pathIndex = 0; pathIndex < paths.Count; pathIndex++)
            {
                var path = paths[pathIndex];
                var tokens = path.Tokens;
                var n = tokens.Count;
                if (n == 0)
                {
                    continue;
                }

                var fullPinyin = JoinNormalizedTokens(tokens);
                var allFull = path.FullSyllableCount == n;

                // Tier 1: Space-separated custom words matching this segmentation path
                AddCustomWords(fullPinyin, n, path, pathIndex, fullByText);

                // Tier 2: Full-input dictionary, Viterbi sentence, learned user_freq phrases, or abbreviation/mixed matches
                if (allFull)
                {
                    var matchKind = n == 1 ? MatchKind.SingleChar : MatchKind.ExactFull;
                    var dictEntries = _dictionary.QueryByPinyin(fullPinyin);
                    AddDictEntries(dictEntries, n, matchKind, ExactFullBonus, path, pathIndex, isFullInput: true, enableLearning, currentUtc, freqCache, fullByText);

                    if (n == 1)
                    {
                        var charReadings = _dictionary.GetCharReadings(fullPinyin);
                        AddCharReadings(charReadings, consumedSyllables: 1, ExactFullBonus, path, pathIndex, isFullInput: true, enableLearning, currentUtc, freqCache, fullByText);
                    }
                    else
                    {
                        var viterbi = _sentenceBuilder.BuildSentence(tokens, enableLearning, currentUtc);
                        if (viterbi is not null)
                        {
                            UpsertCandidate(fullByText, new TrackedCandidate(viterbi, path, pathIndex, IsFullInput: true));
                        }
                    }

                    if (enableLearning)
                    {
                        AddLearnedPhrases(fullPinyin, n, matchKind, ExactFullBonus, path, pathIndex, isFullInput: true, currentUtc, freqCache, fullByText);
                    }

                    if (settings.Fuzzy is not null && settings.Fuzzy.HasAnyPairEnabled)
                    {
                        const double fuzzyPenalty = 0.6;
                        var syllableTexts = new string[n];
                        for (var si = 0; si < n; si++)
                        {
                            syllableTexts[si] = PinyinTable.NormalizeSyllable(tokens[si].Text);
                        }

                        var fuzzyPhrases = FuzzyPinyinExpander.ExpandPhrase(syllableTexts, settings.Fuzzy);
                        for (var f = 1; f < fuzzyPhrases.Count; f++)
                        {
                            var fuzzyPinyin = fuzzyPhrases[f];
                            var fuzzyEntries = _dictionary.QueryByPinyin(fuzzyPinyin, limit: 25);
                            AddDictEntries(fuzzyEntries, n, matchKind, ExactFullBonus - fuzzyPenalty, path, pathIndex, isFullInput: true, enableLearning, currentUtc, freqCache, fullByText);

                            if (n == 1)
                            {
                                var fuzzyChars = _dictionary.GetCharReadings(fuzzyPinyin, limit: 25);
                                AddCharReadings(fuzzyChars, consumedSyllables: 1, ExactFullBonus - fuzzyPenalty, path, pathIndex, isFullInput: true, enableLearning, currentUtc, freqCache, fullByText);
                            }
                        }
                    }
                }
                else
                {
                    var mixedEntries = _dictionary.QueryByMixedTokens(tokens);
                    AddDictEntries(mixedEntries, n, MatchKind.ExactAbbreviation, ExactAbbreviationBonus, path, pathIndex, isFullInput: true, enableLearning, currentUtc, freqCache, fullByText);
                }
            }
        }

        // Determine BestPath from the highest-scoring segmented full-input match across all evaluated paths.
        SegmentationPath? bestPath = null;
        if (fullByText.Count > 0)
        {
            TrackedCandidate? winnerWithPath = null;
            foreach (var tracked in fullByText.Values)
            {
                if (tracked.SourcePath is null)
                {
                    continue;
                }

                if (!winnerWithPath.HasValue || CompareTrackedPriority(tracked, winnerWithPath.Value) < 0)
                {
                    winnerWithPath = tracked;
                }
            }

            bestPath = winnerWithPath?.SourcePath ?? (paths.Count > 0 ? paths[0] : null);
        }

        var mergedByText = new Dictionary<string, TrackedCandidate>(fullByText.Count + 32, StringComparer.Ordinal);
        foreach (var (key, tracked) in fullByText)
        {
            var candidate = tracked.Candidate;
            // Ensure full-input candidates coming from an alternate segmentation path with a different
            // token count still consume 100% of the active BestPath on selection.
            if (bestPath is not null && tracked.IsFullInput && candidate.ConsumedSyllables != bestPath.Tokens.Count)
            {
                candidate = candidate with { ConsumedSyllables = bestPath.Tokens.Count };
            }

            mergedByText[key] = tracked with { Candidate = candidate };
        }

        // Tier 3: Prefix candidates for partial commit.
        if (paths.Count > 0)
        {
            if (fullByText.Count == 0)
            {
                // No full-input match found on any path: pick the path with the strongest prefix match.
                var bestPrefixPathIndex = 0;
                Dictionary<string, TrackedCandidate>? bestPrefixCandidates = null;
                TrackedCandidate? bestPrefixWinner = null;

                for (var pathIndex = 0; pathIndex < paths.Count; pathIndex++)
                {
                    var path = paths[pathIndex];
                    if (path.Tokens.Count < 2)
                    {
                        continue;
                    }

                    var bucket = new Dictionary<string, TrackedCandidate>(StringComparer.Ordinal);
                    CollectPrefixCandidates(path, pathIndex, enableLearning, currentUtc, freqCache, bucket);

                    TrackedCandidate? localTop = null;
                    foreach (var tc in bucket.Values)
                    {
                        if (!localTop.HasValue || CompareTrackedPriority(tc, localTop.Value) < 0)
                        {
                            localTop = tc;
                        }
                    }

                    if (localTop.HasValue && (!bestPrefixWinner.HasValue || CompareTrackedPriority(localTop.Value, bestPrefixWinner.Value) < 0))
                    {
                        bestPrefixWinner = localTop;
                        bestPrefixPathIndex = pathIndex;
                        bestPrefixCandidates = bucket;
                    }
                }

                bestPath = paths[bestPrefixPathIndex];
                if (bestPrefixCandidates is not null)
                {
                    foreach (var tc in bestPrefixCandidates.Values)
                    {
                        UpsertCandidate(mergedByText, tc);
                    }
                }
            }
            else if (bestPath is not null && bestPath.Tokens.Count >= 2)
            {
                CollectPrefixCandidates(bestPath, pathIndex: 0, enableLearning, currentUtc, freqCache, mergedByText);
            }
        }

        if (mergedByText.Count == 0)
        {
            return (bestPath, Array.Empty<Candidate>());
        }

        var sorted = new List<Candidate>(mergedByText.Count);
        foreach (var tracked in mergedByText.Values)
        {
            sorted.Add(tracked.Candidate);
        }

        sorted.Sort(static (a, b) =>
        {
            var scoreCmp = b.Score.CompareTo(a.Score);
            if (scoreCmp != 0)
            {
                return scoreCmp;
            }

            var consumedCmp = b.ConsumedSyllables.CompareTo(a.ConsumedSyllables);
            if (consumedCmp != 0)
            {
                return consumedCmp;
            }

            return string.CompareOrdinal(a.SimplifiedText, b.SimplifiedText);
        });

        var finalResults = new Candidate[sorted.Count];
        var convertToTraditional = settings.ScriptMode == ChineseScriptMode.Traditional;
        for (var i = 0; i < sorted.Count; i++)
        {
            var c = sorted[i];
            if (convertToTraditional)
            {
                var converted = _scriptConverter.Convert(c.SimplifiedText, ChineseScriptMode.Traditional);
                finalResults[i] = string.Equals(converted, c.DisplayText, StringComparison.Ordinal)
                    ? c
                    : c with { DisplayText = converted };
            }
            else
            {
                finalResults[i] = c;
            }
        }

        return (bestPath, finalResults);
    }

    private void CollectPrefixCandidates(
        SegmentationPath path,
        int pathIndex,
        bool enableLearning,
        long nowUtc,
        Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>? freqCache,
        Dictionary<string, TrackedCandidate> target)
    {
        var tokens = path.Tokens;
        var n = tokens.Count;
        var maxK = Math.Min(n - 1, MaxPrefixSpanLength);

        for (var k = maxK; k >= 1; k--)
        {
            var prefixTokens = new SyllableToken[k];
            var allFull = true;
            for (var i = 0; i < k; i++)
            {
                prefixTokens[i] = tokens[i];
                if (tokens[i].IsInitialOnly)
                {
                    allFull = false;
                }
            }

            var bonus = PrefixMaxBonus * k / n;
            var kind = k == 1 ? MatchKind.SingleChar : MatchKind.Prefix;

            if (allFull)
            {
                var prefixPinyin = JoinNormalizedTokens(prefixTokens);
                var dictEntries = _dictionary.QueryByPinyin(prefixPinyin);
                var maxTake = k == 1 ? SingleCharPrefixLimit : MultiCharPrefixLimit;
                AddDictEntries(dictEntries, k, kind, bonus, path, pathIndex, isFullInput: false, enableLearning, nowUtc, freqCache, target, maxTake);

                if (k == 1)
                {
                    var charReadings = _dictionary.GetCharReadings(prefixPinyin);
                    AddCharReadings(charReadings, consumedSyllables: 1, bonus, path, pathIndex, isFullInput: false, enableLearning, nowUtc, freqCache, target);
                }

                if (enableLearning)
                {
                    AddLearnedPhrases(prefixPinyin, k, kind, bonus, path, pathIndex, isFullInput: false, nowUtc, freqCache, target);
                }
            }
            else
            {
                var limit = k == 1 ? SingleCharPrefixLimit : MultiCharPrefixLimit;
                var mixedEntries = _dictionary.QueryByMixedTokens(prefixTokens, limit);
                AddDictEntries(mixedEntries, k, kind, bonus, path, pathIndex, isFullInput: false, enableLearning, nowUtc, freqCache, target, limit);
            }
        }
    }

    private void AddCustomWords(
        string pinyinKey,
        int consumedSyllables,
        SegmentationPath? sourcePath,
        int pathIndex,
        Dictionary<string, TrackedCandidate> target)
    {
        var customWords = _userLexicon.GetCustomWordsByPinyin(pinyinKey);
        for (var i = 0; i < customWords.Count; i++)
        {
            var word = customWords[i];
            var score = CustomWordBaseScore + Math.Clamp(word.Priority, -900, 1_000_000);
            var tone = SynthesizePhraseTone(word.Phrase, word.PinyinPlain);
            var hanViet = !string.IsNullOrWhiteSpace(word.HanViet)
                ? word.HanViet
                : SynthesizePhraseHanViet(word.Phrase, word.PinyinPlain);

            var candidate = new Candidate(
                SimplifiedText: word.Phrase,
                DisplayText: word.Phrase,
                PinyinPlain: word.PinyinPlain,
                PinyinTone: tone,
                HanViet: hanViet,
                MeaningVi: word.MeaningVi,
                ConsumedSyllables: consumedSyllables,
                Score: score,
                Kind: MatchKind.CustomWord);

            UpsertCandidate(target, new TrackedCandidate(candidate, sourcePath, pathIndex, IsFullInput: true));
        }
    }

    private void AddDictEntries(
        IReadOnlyList<DictEntry> entries,
        int consumedSyllables,
        MatchKind kind,
        double matchTypeBonus,
        SegmentationPath sourcePath,
        int pathIndex,
        bool isFullInput,
        bool enableLearning,
        long nowUtc,
        Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>? freqCache,
        Dictionary<string, TrackedCandidate> target,
        int? maxCount = null)
    {
        var limit = maxCount.HasValue ? Math.Min(entries.Count, maxCount.Value) : entries.Count;
        for (var i = 0; i < limit; i++)
        {
            var entry = entries[i];
            var (userCount, lastUsedUtc) = LookupUserFrequency(entry.PinyinPlain, entry.Simplified, enableLearning, freqCache);
            var score = ComputeScore(entry.Freq, userCount, lastUsedUtc, nowUtc, matchTypeBonus);

            var candidate = new Candidate(
                SimplifiedText: entry.Simplified,
                DisplayText: entry.Simplified,
                PinyinPlain: entry.PinyinPlain,
                PinyinTone: entry.PinyinTone,
                HanViet: entry.HanViet,
                MeaningVi: entry.MeaningVi,
                ConsumedSyllables: consumedSyllables,
                Score: score,
                Kind: kind);

            UpsertCandidate(target, new TrackedCandidate(candidate, sourcePath, pathIndex, isFullInput));
        }
    }

    private void AddCharReadings(
        IReadOnlyList<CharReading> readings,
        int consumedSyllables,
        double matchTypeBonus,
        SegmentationPath sourcePath,
        int pathIndex,
        bool isFullInput,
        bool enableLearning,
        long nowUtc,
        Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>? freqCache,
        Dictionary<string, TrackedCandidate> target)
    {
        for (var i = 0; i < readings.Count; i++)
        {
            var cr = readings[i];
            var (userCount, lastUsedUtc) = LookupUserFrequency(cr.PinyinPlain, cr.Char, enableLearning, freqCache);
            var score = ComputeScore(cr.Freq, userCount, lastUsedUtc, nowUtc, matchTypeBonus);

            var candidate = new Candidate(
                SimplifiedText: cr.Char,
                DisplayText: cr.Char,
                PinyinPlain: cr.PinyinPlain,
                PinyinTone: cr.PinyinTone,
                HanViet: cr.HanViet,
                MeaningVi: cr.MeaningVi,
                ConsumedSyllables: consumedSyllables,
                Score: score,
                Kind: MatchKind.SingleChar);

            UpsertCandidate(target, new TrackedCandidate(candidate, sourcePath, pathIndex, isFullInput));
        }
    }

    private void AddLearnedPhrases(
        string pinyinPlain,
        int consumedSyllables,
        MatchKind kind,
        double matchTypeBonus,
        SegmentationPath sourcePath,
        int pathIndex,
        bool isFullInput,
        long nowUtc,
        Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>? freqCache,
        Dictionary<string, TrackedCandidate> target)
    {
        if (string.IsNullOrEmpty(pinyinPlain))
        {
            return;
        }

        var bucket = GetFrequenciesBucket(pinyinPlain, freqCache);
        if (bucket.Count == 0)
        {
            return;
        }

        foreach (var entry in bucket.Values)
        {
            if (entry.UseCount <= 0 || string.IsNullOrWhiteSpace(entry.Phrase))
            {
                continue;
            }

            var score = ComputeScore(baseFreq: 0, entry.UseCount, entry.LastUsedUtc, nowUtc, matchTypeBonus);
            if (target.TryGetValue(entry.Phrase, out var existing) && existing.Candidate.Score >= score)
            {
                continue;
            }

            var candidate = new Candidate(
                SimplifiedText: entry.Phrase,
                DisplayText: entry.Phrase,
                PinyinPlain: pinyinPlain,
                PinyinTone: SynthesizePhraseTone(entry.Phrase, pinyinPlain),
                HanViet: SynthesizePhraseHanViet(entry.Phrase, pinyinPlain),
                MeaningVi: string.Empty,
                ConsumedSyllables: consumedSyllables,
                Score: score,
                Kind: kind);

            UpsertCandidate(target, new TrackedCandidate(candidate, sourcePath, pathIndex, isFullInput));
        }
    }

    private IReadOnlyDictionary<string, UserFreqEntry> GetFrequenciesBucket(
        string pinyinPlain,
        Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>? freqCache)
    {
        if (freqCache is not null)
        {
            if (!freqCache.TryGetValue(pinyinPlain, out var cached))
            {
                cached = _userLexicon.GetFrequenciesByPinyin(pinyinPlain);
                freqCache[pinyinPlain] = cached;
            }

            return cached;
        }

        return _userLexicon.GetFrequenciesByPinyin(pinyinPlain);
    }

    private (int UserCount, long LastUsedUtc) LookupUserFrequency(
        string pinyinPlain,
        string phrase,
        bool enableLearning,
        Dictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>? freqCache)
    {
        if (!enableLearning || string.IsNullOrEmpty(pinyinPlain))
        {
            return (0, 0L);
        }

        var bucket = GetFrequenciesBucket(pinyinPlain, freqCache);
        return bucket.TryGetValue(phrase, out var entry)
            ? (entry.UseCount, entry.LastUsedUtc)
            : (0, 0L);
    }

    private string SynthesizePhraseTone(string phrase, string pinyinPlain)
    {
        var runes = ExtractRuneStrings(phrase);
        if (runes.Count == 0)
        {
            return pinyinPlain;
        }

        var syllables = pinyinPlain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var aligned = syllables.Length == runes.Count;
        var toneParts = new List<string>(runes.Count);

        for (var i = 0; i < runes.Count; i++)
        {
            var preferred = aligned ? syllables[i] : null;
            var reading = _dictionary.GetBestReadingForChar(runes[i], preferred);
            if (reading is not null && !string.IsNullOrWhiteSpace(reading.PinyinTone))
            {
                toneParts.Add(reading.PinyinTone);
            }
            else if (aligned)
            {
                toneParts.Add(syllables[i]);
            }
            else
            {
                return pinyinPlain;
            }
        }

        return toneParts.Count > 0 ? string.Join(' ', toneParts) : pinyinPlain;
    }

    private string SynthesizePhraseHanViet(string phrase, string pinyinPlain)
    {
        var runes = ExtractRuneStrings(phrase);
        if (runes.Count == 0)
        {
            return string.Empty;
        }

        var syllables = pinyinPlain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var parts = new string[runes.Count];
        var foundAny = false;

        for (var i = 0; i < runes.Count; i++)
        {
            var preferred = syllables.Length == runes.Count ? syllables[i] : null;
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

    private static void UpsertCandidate(Dictionary<string, TrackedCandidate> target, TrackedCandidate incoming)
    {
        var key = incoming.Candidate.SimplifiedText;
        if (!target.TryGetValue(key, out var existing))
        {
            target[key] = incoming;
            return;
        }

        if (IsBetterDuplicate(incoming, existing))
        {
            target[key] = incoming;
        }
    }

    private static bool IsBetterDuplicate(TrackedCandidate incoming, TrackedCandidate existing)
    {
        var scoreCmp = incoming.Candidate.Score.CompareTo(existing.Candidate.Score);
        if (scoreCmp != 0)
        {
            return scoreCmp > 0;
        }

        // When comparing full-input vs partial (or two partials on the same path), prefer more consumed syllables;
        // when both consume 100% of raw input, prefer the higher-ranked segmentation path (smaller PathIndex).
        if (incoming.IsFullInput != existing.IsFullInput)
        {
            return incoming.IsFullInput;
        }

        if (!incoming.IsFullInput)
        {
            var consumedCmp = incoming.Candidate.ConsumedSyllables.CompareTo(existing.Candidate.ConsumedSyllables);
            if (consumedCmp != 0)
            {
                return consumedCmp > 0;
            }
        }

        var incomingRichness = MetadataRichness(incoming.Candidate);
        var existingRichness = MetadataRichness(existing.Candidate);
        if (incomingRichness != existingRichness)
        {
            return incomingRichness > existingRichness;
        }

        return incoming.PathIndex < existing.PathIndex;
    }

    private static int CompareTrackedPriority(TrackedCandidate a, TrackedCandidate b)
    {
        var scoreCmp = b.Candidate.Score.CompareTo(a.Candidate.Score);
        if (scoreCmp != 0)
        {
            return scoreCmp;
        }

        var pathCmp = a.PathIndex.CompareTo(b.PathIndex);
        if (pathCmp != 0)
        {
            return pathCmp;
        }

        var consumedCmp = b.Candidate.ConsumedSyllables.CompareTo(a.Candidate.ConsumedSyllables);
        if (consumedCmp != 0)
        {
            return consumedCmp;
        }

        return string.CompareOrdinal(a.Candidate.SimplifiedText, b.Candidate.SimplifiedText);
    }

    private static int MetadataRichness(Candidate c)
    {
        var score = 0;
        if (!string.IsNullOrWhiteSpace(c.PinyinTone))
        {
            score++;
        }

        if (!string.IsNullOrWhiteSpace(c.HanViet))
        {
            score++;
        }

        if (!string.IsNullOrWhiteSpace(c.MeaningVi))
        {
            score++;
        }

        return score;
    }

    private static string JoinNormalizedTokens(IReadOnlyList<SyllableToken> tokens)
    {
        if (tokens.Count == 1)
        {
            return PinyinTable.NormalizeSyllable(tokens[0].Text);
        }

        var sb = new StringBuilder(tokens.Count * 5);
        for (var i = 0; i < tokens.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(PinyinTable.NormalizeSyllable(tokens[i].Text));
        }

        return sb.ToString();
    }

    private static string NormalizeCompactKey(string rawPinyin)
    {
        var normalized = rawPinyin.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(Math.Min(normalized.Length, SyllableSegmenter.MaxInputLength));

        for (var i = 0; i < normalized.Length && sb.Length < SyllableSegmenter.MaxInputLength; i++)
        {
            var ch = char.ToLowerInvariant(normalized[i]);
            if (ch == 'ü')
            {
                sb.Append('v');
            }
            else if (ch is >= 'a' and <= 'z')
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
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

    private readonly record struct TrackedCandidate(
        Candidate Candidate,
        SegmentationPath? SourcePath,
        int PathIndex,
        bool IsFullInput);
}

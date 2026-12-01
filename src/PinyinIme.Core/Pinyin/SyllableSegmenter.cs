using System.Text;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Pinyin;

/// <summary>
/// Dynamic-programming Top-K Pinyin syllable segmenter supporting full syllables,
/// single/double consonant initials (<c>zh/ch/sh</c>), trailing partial prefixes, and explicit
/// <c>'</c> syllable boundary separators.
/// </summary>
public sealed class SyllableSegmenter
{
    public const int MaxInputLength = 64;

    /// <summary>
    /// Segments raw user Pinyin input into up to <paramref name="maxPaths"/> ranked, deduplicated
    /// <see cref="SegmentationPath"/> candidates covering 100% of the sanitized letter characters.
    /// </summary>
    public IReadOnlyList<SegmentationPath> Segment(string rawInput, int maxPaths = 4)
    {
        if (maxPaths <= 0 || string.IsNullOrWhiteSpace(rawInput))
        {
            return Array.Empty<SegmentationPath>();
        }

        var sanitized = SanitizeInput(rawInput);
        if (sanitized.Length == 0)
        {
            return Array.Empty<SegmentationPath>();
        }

        var spans = ExtractContiguousLetterSpans(sanitized);
        if (spans.Count == 0)
        {
            return Array.Empty<SegmentationPath>();
        }

        List<CandidatePath>? combined = null;
        foreach (var (segmentText, offset) in spans)
        {
            var segmentPaths = SegmentContiguous(segmentText, offset, maxPaths);
            if (segmentPaths.Count == 0)
            {
                return Array.Empty<SegmentationPath>();
            }

            if (combined is null)
            {
                combined = segmentPaths;
                continue;
            }

            var merged = new List<CandidatePath>(combined.Count * segmentPaths.Count);
            foreach (var left in combined)
            {
                foreach (var right in segmentPaths)
                {
                    var tokens = new SyllableToken[left.Tokens.Length + right.Tokens.Length];
                    Array.Copy(left.Tokens, 0, tokens, 0, left.Tokens.Length);
                    Array.Copy(right.Tokens, 0, tokens, left.Tokens.Length, right.Tokens.Length);
                    merged.Add(new CandidatePath(
                        tokens,
                        left.FullSyllableCount + right.FullSyllableCount,
                        left.NonInitialPrefixCount + right.NonInitialPrefixCount));
                }
            }

            combined = PruneAndDeduplicate(merged, maxPaths);
        }

        if (combined is null || combined.Count == 0)
        {
            return Array.Empty<SegmentationPath>();
        }

        var results = new SegmentationPath[combined.Count];
        for (var i = 0; i < combined.Count; i++)
        {
            var path = combined[i];
            results[i] = new SegmentationPath(path.Tokens, path.FullSyllableCount);
        }

        return results;
    }

    /// <summary>
    /// Formats a segmented Pinyin path for display with <c>'</c> syllable separators
    /// (e.g., <c>"nihao"</c> → <c>"ni'hao"</c>). Falls back to sanitized raw input when
    /// <paramref name="bestPath"/> is null or empty.
    /// </summary>
    public string FormatForDisplay(string rawInput, SegmentationPath? bestPath)
    {
        var sanitized = SanitizeInput(rawInput);
        if (bestPath is null || bestPath.Tokens.Count == 0)
        {
            return sanitized;
        }

        var sb = new StringBuilder(sanitized.Length + bestPath.Tokens.Count);
        for (var i = 0; i < bestPath.Tokens.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\'');
            }

            sb.Append(bestPath.Tokens[i].Text);
        }

        if (sanitized.Length > 0 && sanitized[^1] == '\'')
        {
            sb.Append('\'');
        }

        return sb.ToString();
    }

    private static string SanitizeInput(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return string.Empty;
        }

        var normalized = rawInput.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(Math.Min(normalized.Length, MaxInputLength));

        for (var i = 0; i < normalized.Length && sb.Length < MaxInputLength; i++)
        {
            var ch = char.ToLowerInvariant(normalized[i]);
            if (ch == 'ü')
            {
                sb.Append('v');
            }
            else if (ch is (>= 'a' and <= 'z') or '\'')
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static List<(string Text, int Offset)> ExtractContiguousLetterSpans(string sanitized)
    {
        var spans = new List<(string Text, int Offset)>();
        var i = 0;
        while (i < sanitized.Length)
        {
            while (i < sanitized.Length && sanitized[i] == '\'')
            {
                i++;
            }

            if (i >= sanitized.Length)
            {
                break;
            }

            var start = i;
            while (i < sanitized.Length && sanitized[i] != '\'')
            {
                i++;
            }

            spans.Add((sanitized[start..i], start));
        }

        return spans;
    }

    private static List<CandidatePath> SegmentContiguous(string seg, int baseOffset, int maxPaths)
    {
        var n = seg.Length;
        var beamWidth = Math.Max(maxPaths * 2, 8);
        var dp = new List<CandidatePath>?[n + 1];
        dp[0] = new List<CandidatePath> { new(Array.Empty<SyllableToken>(), 0, 0) };

        for (var i = 0; i < n; i++)
        {
            var current = dp[i];
            if (current is null || current.Count == 0)
            {
                continue;
            }

            if (i > 0 && current.Count > beamWidth)
            {
                current = PruneAndDeduplicate(current, beamWidth);
                dp[i] = current;
            }

            var maxLen = Math.Min(PinyinTable.MaxSyllableLength, n - i);
            for (var len = 1; len <= maxLen; len++)
            {
                var sub = seg.Substring(i, len);
                bool isInitialOnly;
                bool isNonInitialPrefix;

                if (PinyinTable.IsFullSegmentationSyllable(sub))
                {
                    isInitialOnly = false;
                    isNonInitialPrefix = false;
                }
                else if (PinyinTable.IsValidInitialNormalized(sub))
                {
                    isInitialOnly = true;
                    isNonInitialPrefix = false;
                }
                else if (i + len == n && PinyinTable.IsValidSyllablePrefixNormalized(sub))
                {
                    isInitialOnly = true;
                    isNonInitialPrefix = true;
                }
                else
                {
                    continue;
                }

                var token = new SyllableToken(sub, isInitialOnly, baseOffset + i, len);
                var nextPos = i + len;
                var target = dp[nextPos] ??= new List<CandidatePath>();

                foreach (var prev in current)
                {
                    var nextTokens = new SyllableToken[prev.Tokens.Length + 1];
                    if (prev.Tokens.Length > 0)
                    {
                        Array.Copy(prev.Tokens, 0, nextTokens, 0, prev.Tokens.Length);
                    }

                    nextTokens[^1] = token;
                    target.Add(new CandidatePath(
                        nextTokens,
                        prev.FullSyllableCount + (isInitialOnly ? 0 : 1),
                        prev.NonInitialPrefixCount + (isNonInitialPrefix ? 1 : 0)));
                }
            }
        }

        var completed = dp[n];
        if (completed is null || completed.Count == 0)
        {
            return new List<CandidatePath>();
        }

        return PruneAndDeduplicate(completed, maxPaths);
    }

    private static List<CandidatePath> PruneAndDeduplicate(List<CandidatePath> candidates, int limit)
    {
        candidates.Sort(CompareCandidatePaths);

        var result = new List<CandidatePath>(Math.Min(limit, candidates.Count));
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var candidate in candidates)
        {
            var signature = BuildSignature(candidate.Tokens);
            if (!seen.Add(signature))
            {
                continue;
            }

            result.Add(candidate);
            if (result.Count >= limit)
            {
                break;
            }
        }

        return result;
    }

    private static string BuildSignature(SyllableToken[] tokens)
    {
        var sb = new StringBuilder(tokens.Length * 6);
        for (var i = 0; i < tokens.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('|');
            }

            sb.Append(tokens[i].Text);
            sb.Append(tokens[i].IsInitialOnly ? ":1" : ":0");
        }

        return sb.ToString();
    }

    private static int CompareCandidatePaths(CandidatePath a, CandidatePath b)
    {
        // 1. Fewest total tokens (all candidates already have 100% character coverage)
        var tokenCountCmp = a.Tokens.Length.CompareTo(b.Tokens.Length);
        if (tokenCountCmp != 0)
        {
            return tokenCountCmp;
        }

        // 2. Most full syllables
        var fullCmp = b.FullSyllableCount.CompareTo(a.FullSyllableCount);
        if (fullCmp != 0)
        {
            return fullCmp;
        }

        // 3. Fewer non-initial prefixes (prefer valid consonant initials over non-initial prefixes)
        var prefixCmp = a.NonInitialPrefixCount.CompareTo(b.NonInitialPrefixCount);
        if (prefixCmp != 0)
        {
            return prefixCmp;
        }

        // 4. Prefer full syllables, valid initials, and longer tokens earlier in the sequence
        var minLen = Math.Min(a.Tokens.Length, b.Tokens.Length);
        for (var i = 0; i < minLen; i++)
        {
            var ta = a.Tokens[i];
            var tb = b.Tokens[i];

            var rankA = GetTokenTier(ta);
            var rankB = GetTokenTier(tb);
            var tierCmp = rankA.CompareTo(rankB);
            if (tierCmp != 0)
            {
                return tierCmp;
            }

            var lenCmp = tb.Length.CompareTo(ta.Length);
            if (lenCmp != 0)
            {
                return lenCmp;
            }

            var textCmp = string.CompareOrdinal(ta.Text, tb.Text);
            if (textCmp != 0)
            {
                return textCmp;
            }
        }

        return 0;
    }

    private static int GetTokenTier(SyllableToken token)
    {
        if (!token.IsInitialOnly)
        {
            return 0; // Full syllable
        }

        return PinyinTable.IsValidInitialNormalized(token.Text) ? 1 : 2; // Consonant initial vs trailing prefix
    }

    private readonly record struct CandidatePath(
        SyllableToken[] Tokens,
        int FullSyllableCount,
        int NonInitialPrefixCount);
}

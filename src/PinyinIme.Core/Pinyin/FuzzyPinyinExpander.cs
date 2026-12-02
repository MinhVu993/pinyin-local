using PinyinIme.Core.Models;

namespace PinyinIme.Core.Pinyin;

public static class FuzzyPinyinExpander
{
    public const int DefaultMaxPhraseVariants = 24;

    public static IReadOnlyList<string> ExpandSyllable(string syllable, FuzzyPinyinSettings? fuzzy)
    {
        var normalized = PinyinTable.NormalizeSyllable(syllable);
        if (string.IsNullOrEmpty(normalized))
        {
            return Array.Empty<string>();
        }

        if (fuzzy is null || !fuzzy.HasAnyPairEnabled)
        {
            return [normalized];
        }

        var initialVariants = new HashSet<string>(StringComparer.Ordinal) { normalized };
        var afterInitials = new List<string>(initialVariants);

        void TrySwapPrefix(string from, string to)
        {
            if (normalized.StartsWith(from, StringComparison.Ordinal) && normalized.Length > from.Length)
            {
                // Avoid swapping "z" inside "zh" when from == "z"
                if (from.Length == 1 && normalized.Length >= 2 && normalized[1] == 'h' && from is "z" or "c" or "s")
                {
                    return;
                }

                var candidate = to + normalized[from.Length..];
                if (initialVariants.Add(candidate))
                {
                    afterInitials.Add(candidate);
                }
            }
        }

        if (fuzzy.ZhZ) { TrySwapPrefix("zh", "z"); TrySwapPrefix("z", "zh"); }
        if (fuzzy.ChC) { TrySwapPrefix("ch", "c"); TrySwapPrefix("c", "ch"); }
        if (fuzzy.ShS) { TrySwapPrefix("sh", "s"); TrySwapPrefix("s", "sh"); }
        if (fuzzy.NL) { TrySwapPrefix("n", "l"); TrySwapPrefix("l", "n"); }
        if (fuzzy.FH) { TrySwapPrefix("f", "h"); TrySwapPrefix("h", "f"); }
        if (fuzzy.RL) { TrySwapPrefix("r", "l"); TrySwapPrefix("l", "r"); }

        var finalSet = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<string>();

        void AddIfValid(string s)
        {
            if (PinyinTable.IsValidSyllable(s) && finalSet.Add(s))
            {
                results.Add(s);
            }
        }

        // Always keep original first
        finalSet.Add(normalized);
        results.Add(normalized);

        foreach (var variant in afterInitials)
        {
            AddIfValid(variant);

            void TrySwapSuffix(string from, string to)
            {
                if (variant.EndsWith(from, StringComparison.Ordinal))
                {
                    // Avoid matching "an" inside "ian"/"uan" when toggling AnAng separately
                    if (from == "an" && (variant.EndsWith("ian", StringComparison.Ordinal) || variant.EndsWith("uan", StringComparison.Ordinal)))
                    {
                        return;
                    }

                    if (from == "ang" && (variant.EndsWith("iang", StringComparison.Ordinal) || variant.EndsWith("uang", StringComparison.Ordinal)))
                    {
                        return;
                    }

                    var candidate = variant[..^from.Length] + to;
                    AddIfValid(candidate);
                }
            }

            if (fuzzy.AnAng) { TrySwapSuffix("an", "ang"); TrySwapSuffix("ang", "an"); }
            if (fuzzy.EnEng) { TrySwapSuffix("en", "eng"); TrySwapSuffix("eng", "en"); }
            if (fuzzy.InIng) { TrySwapSuffix("in", "ing"); TrySwapSuffix("ing", "in"); }
            if (fuzzy.IanIang) { TrySwapSuffix("ian", "iang"); TrySwapSuffix("iang", "ian"); }
            if (fuzzy.UanUang) { TrySwapSuffix("uan", "uang"); TrySwapSuffix("uang", "uan"); }
        }

        return results;
    }

    public static IReadOnlyList<string> ExpandPhrase(
        IReadOnlyList<string> syllables,
        FuzzyPinyinSettings? fuzzy,
        int maxVariants = DefaultMaxPhraseVariants)
    {
        if (syllables.Count == 0)
        {
            return Array.Empty<string>();
        }

        var exact = string.Join(' ', syllables);
        if (fuzzy is null || !fuzzy.HasAnyPairEnabled || maxVariants <= 1)
        {
            return [exact];
        }

        var perPos = new IReadOnlyList<string>[syllables.Count];
        var anyExpanded = false;
        for (var i = 0; i < syllables.Count; i++)
        {
            perPos[i] = ExpandSyllable(syllables[i], fuzzy);
            if (perPos[i].Count > 1)
            {
                anyExpanded = true;
            }
        }

        if (!anyExpanded)
        {
            return [exact];
        }

        var variants = new List<string> { exact };
        var seen = new HashSet<string>(StringComparer.Ordinal) { exact };
        var buffer = new string[syllables.Count];

        // Prioritize 1-syllable edits first, then 2-syllable edits, bounded by maxVariants
        for (var i = 0; i < syllables.Count && variants.Count < maxVariants; i++)
        {
            if (perPos[i].Count <= 1) continue;
            for (var k = 0; k < syllables.Count; k++) buffer[k] = perPos[k][0];

            for (var v = 1; v < perPos[i].Count && variants.Count < maxVariants; v++)
            {
                buffer[i] = perPos[i][v];
                var phrase = string.Join(' ', buffer);
                if (seen.Add(phrase))
                {
                    variants.Add(phrase);
                }
            }
        }

        for (var i = 0; i < syllables.Count && variants.Count < maxVariants; i++)
        {
            if (perPos[i].Count <= 1) continue;
            for (var j = i + 1; j < syllables.Count && variants.Count < maxVariants; j++)
            {
                if (perPos[j].Count <= 1) continue;
                for (var k = 0; k < syllables.Count; k++) buffer[k] = perPos[k][0];

                for (var vi = 1; vi < perPos[i].Count && variants.Count < maxVariants; vi++)
                {
                    buffer[i] = perPos[i][vi];
                    for (var vj = 1; vj < perPos[j].Count && variants.Count < maxVariants; vj++)
                    {
                        buffer[j] = perPos[j][vj];
                        var phrase = string.Join(' ', buffer);
                        if (seen.Add(phrase))
                        {
                            variants.Add(phrase);
                        }
                    }
                }
            }
        }

        return variants;
    }
}


using PinyinIme.Core.Models;

namespace PinyinIme.Core.Pinyin;

public static class ShuangpinDecoder
{
    private sealed record SchemeMap(
        IReadOnlyDictionary<char, string> Initials,
        IReadOnlyDictionary<char, string[]> Finals,
        IReadOnlyDictionary<string, string> ZeroInitialPairs,
        bool UsesSemicolon);

    private static readonly Dictionary<char, string> StandardInitials = new()
    {
        ['b'] = "b", ['p'] = "p", ['m'] = "m", ['f'] = "f",
        ['d'] = "d", ['t'] = "t", ['n'] = "n", ['l'] = "l",
        ['g'] = "g", ['k'] = "k", ['h'] = "h",
        ['j'] = "j", ['q'] = "q", ['x'] = "x",
        ['r'] = "r", ['z'] = "z", ['c'] = "c", ['s'] = "s",
        ['y'] = "y", ['w'] = "w",
        ['u'] = "sh", ['i'] = "ch", ['v'] = "zh"
    };

    private static readonly SchemeMap XiaoheMap = new(
        StandardInitials,
        new Dictionary<char, string[]>
        {
            ['q'] = ["iu"],
            ['w'] = ["ei"],
            ['e'] = ["e"],
            ['r'] = ["uan"],
            ['t'] = ["ue", "ve"],
            ['y'] = ["un"],
            ['u'] = ["u"],
            ['i'] = ["i"],
            ['o'] = ["uo", "o"],
            ['p'] = ["ie"],
            ['a'] = ["a"],
            ['s'] = ["ong", "iong"],
            ['d'] = ["ai"],
            ['f'] = ["en"],
            ['g'] = ["eng"],
            ['h'] = ["ang"],
            ['j'] = ["an"],
            ['k'] = ["ing", "uai"],
            ['l'] = ["uang", "iang"],
            ['z'] = ["ou"],
            ['x'] = ["ia", "ua"],
            ['c'] = ["ao"],
            ['v'] = ["ui", "v"],
            ['b'] = ["in"],
            ['n'] = ["iao"],
            ['m'] = ["ian"]
        },
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["aa"] = "a", ["ai"] = "ai", ["an"] = "an", ["ah"] = "ang", ["ao"] = "ao",
            ["ee"] = "e", ["ei"] = "ei", ["en"] = "en", ["eg"] = "eng", ["er"] = "er",
            ["oo"] = "o", ["ou"] = "ou"
        },
        UsesSemicolon: false);

    private static readonly SchemeMap MicrosoftMap = new(
        StandardInitials,
        new Dictionary<char, string[]>
        {
            ['q'] = ["iu"],
            ['w'] = ["ia", "ua"],
            ['e'] = ["e"],
            ['r'] = ["uan", "er"],
            ['t'] = ["ue", "ve"],
            ['y'] = ["uai", "v"],
            ['u'] = ["u"],
            ['i'] = ["i"],
            ['o'] = ["uo", "o"],
            ['p'] = ["un"],
            ['a'] = ["a"],
            ['s'] = ["ong", "iong"],
            ['d'] = ["uang", "iang"],
            ['f'] = ["en"],
            ['g'] = ["eng"],
            ['h'] = ["ang"],
            ['j'] = ["an"],
            ['k'] = ["ao"],
            ['l'] = ["ai"],
            [';'] = ["ing"],
            ['z'] = ["ei"],
            ['x'] = ["ie"],
            ['c'] = ["iao"],
            ['v'] = ["ui", "ve"],
            ['b'] = ["ou"],
            ['n'] = ["in"],
            ['m'] = ["ian"]
        },
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["oa"] = "a", ["ol"] = "ai", ["oj"] = "an", ["oh"] = "ang", ["ok"] = "ao",
            ["oe"] = "e", ["oz"] = "ei", ["of"] = "en", ["og"] = "eng", ["or"] = "er",
            ["oo"] = "o", ["ob"] = "ou"
        },
        UsesSemicolon: true);

    private static readonly SchemeMap ZiranmaMap = new(
        StandardInitials,
        new Dictionary<char, string[]>
        {
            ['q'] = ["iu"],
            ['w'] = ["ia", "ua"],
            ['e'] = ["e"],
            ['r'] = ["uan", "er"],
            ['t'] = ["ue", "ve"],
            ['y'] = ["ing", "uai"],
            ['u'] = ["u"],
            ['i'] = ["i"],
            ['o'] = ["uo", "o"],
            ['p'] = ["un"],
            ['a'] = ["a"],
            ['s'] = ["ong", "iong"],
            ['d'] = ["uang", "iang"],
            ['f'] = ["en"],
            ['g'] = ["eng"],
            ['h'] = ["ang"],
            ['j'] = ["an"],
            ['k'] = ["ao"],
            ['l'] = ["ai"],
            ['z'] = ["ei"],
            ['x'] = ["ie"],
            ['c'] = ["iao"],
            ['v'] = ["ui", "v"],
            ['b'] = ["ou"],
            ['n'] = ["in"],
            ['m'] = ["ian"]
        },
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["aa"] = "a", ["ai"] = "ai", ["an"] = "an", ["ah"] = "ang", ["ao"] = "ao",
            ["ee"] = "e", ["ei"] = "ei", ["en"] = "en", ["eg"] = "eng", ["er"] = "er",
            ["oo"] = "o", ["ou"] = "ou"
        },
        UsesSemicolon: false);

    public static bool AllowsSemicolonKey(PinyinScheme scheme) => scheme == PinyinScheme.Microsoft;

    public static IReadOnlyList<SegmentationPath> Decode(string rawInput, PinyinScheme scheme, int maxPaths = 4)
    {
        if (string.IsNullOrWhiteSpace(rawInput) || scheme == PinyinScheme.Quanpin)
        {
            return Array.Empty<SegmentationPath>();
        }

        var map = scheme switch
        {
            PinyinScheme.Xiaohe => XiaoheMap,
            PinyinScheme.Microsoft => MicrosoftMap,
            PinyinScheme.Ziranma => ZiranmaMap,
            _ => XiaoheMap
        };

        // Clean input keeping letters, apostrophes, and ';' for Microsoft scheme
        var cleanedChars = new List<char>(Math.Min(rawInput.Length, SyllableSegmenter.MaxInputLength));
        foreach (var ch in rawInput)
        {
            if (cleanedChars.Count >= SyllableSegmenter.MaxInputLength) break;
            var lower = char.ToLowerInvariant(ch);
            if (lower is (>= 'a' and <= 'z') or '\'' || (map.UsesSemicolon && lower == ';'))
            {
                cleanedChars.Add(lower);
            }
        }

        if (cleanedChars.Count == 0)
        {
            return Array.Empty<SegmentationPath>();
        }

        var sanitized = new string(cleanedChars.ToArray());
        var tokens = new List<SyllableToken>();
        var fullCount = 0;
        var pos = 0;

        while (pos < sanitized.Length)
        {
            if (sanitized[pos] == '\'')
            {
                pos++;
                continue;
            }

            // Remaining chunk up to next apostrophe
            var nextSep = sanitized.IndexOf('\'', pos);
            var chunkEnd = nextSep < 0 ? sanitized.Length : nextSep;

            while (pos < chunkEnd)
            {
                if (pos + 1 < chunkEnd)
                {
                    var c1 = sanitized[pos];
                    var c2 = sanitized[pos + 1];
                    var decoded = DecodePair(c1, c2, map);
                    if (decoded is not null)
                    {
                        tokens.Add(new SyllableToken(decoded, IsInitialOnly: false, pos, 2));
                        fullCount++;
                        pos += 2;
                        continue;
                    }
                }

                // Single trailing or unpairable key: treat as initial or standalone vowel if valid
                var single = sanitized[pos];
                if (map.Initials.TryGetValue(single, out var init))
                {
                    tokens.Add(new SyllableToken(init, IsInitialOnly: true, pos, 1));
                }
                else if (single is 'a' or 'e' or 'o')
                {
                    tokens.Add(new SyllableToken(single.ToString(), IsInitialOnly: false, pos, 1));
                    fullCount++;
                }
                else
                {
                    return Array.Empty<SegmentationPath>();
                }

                pos++;
            }
        }

        if (tokens.Count == 0)
        {
            return Array.Empty<SegmentationPath>();
        }

        return [new SegmentationPath(tokens, fullCount)];
    }

    private static string? DecodePair(char c1, char c2, SchemeMap map)
    {
        var pair = string.Create(2, (c1, c2), static (span, state) =>
        {
            span[0] = state.c1;
            span[1] = state.c2;
        });

        if (map.ZeroInitialPairs.TryGetValue(pair, out var zeroSyllable) && PinyinTable.IsValidSyllable(zeroSyllable))
        {
            return zeroSyllable;
        }

        if (map.Initials.TryGetValue(c1, out var initial) && map.Finals.TryGetValue(c2, out var finals))
        {
            foreach (var final in finals)
            {
                // Handle j/q/x/y + v -> j/q/x/y + u, n/l + ue -> n/l + ve
                var candidate = initial + final;
                if (PinyinTable.IsValidSyllable(candidate))
                {
                    return candidate;
                }

                if (final == "v" && initial is "j" or "q" or "x" or "y")
                {
                    var ju = initial + "u";
                    if (PinyinTable.IsValidSyllable(ju)) return ju;
                }

                if (final == "ue" && initial is "n" or "l")
                {
                    var nve = initial + "ve";
                    if (PinyinTable.IsValidSyllable(nve)) return nve;
                }
            }
        }

        return null;
    }
}


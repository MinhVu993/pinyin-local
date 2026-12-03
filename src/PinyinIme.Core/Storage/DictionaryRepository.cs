using System.Collections.Concurrent;
using System.Text;
using Microsoft.Data.Sqlite;
using PinyinIme.Core.Models;
using PinyinIme.Core.Pinyin;

namespace PinyinIme.Core.Storage;

/// <summary>
/// SQLite-backed read-only offline dictionary repository with full RAM preload of
/// <c>char_readings</c> and a bounded thread-safe LRU query cache for sub-5ms lookups.
/// </summary>
public sealed class DictionaryRepository : IDictionaryRepository
{
    private readonly SqliteConnection _connection;
    private readonly object _sync = new();
    private readonly int _cacheCapacity;

    private readonly Dictionary<string, IReadOnlyList<CharReading>> _charsByPinyin;
    private readonly Dictionary<string, IReadOnlyList<CharReading>> _readingsByChar;

    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _cacheMap;
    private readonly LinkedList<CacheEntry> _lruList = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<DictEntry>> _simplifiedCache = new(StringComparer.Ordinal);
    private const int SimplifiedCacheMaxEntries = 512;

    private volatile bool _disposed;

    public DictionaryRepository(string dbPath, int cacheCapacity = 4096)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            throw new FileNotFoundException($"Dictionary database not found: '{dbPath}'.", dbPath);
        }

        if (cacheCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(cacheCapacity), cacheCapacity, "Cache capacity must be at least 1.");
        }

        _cacheCapacity = cacheCapacity;
        _cacheMap = new Dictionary<string, LinkedListNode<CacheEntry>>(
            Math.Min(cacheCapacity, 256),
            StringComparer.Ordinal);

        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        _connection = new SqliteConnection(connStr);
        try
        {
            _connection.Open();
            (_charsByPinyin, _readingsByChar) = PreloadCharReadings(_connection);
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<DictEntry> QueryByPinyin(string pinyinPlain, int limit = 50)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (limit <= 0)
        {
            return Array.Empty<DictEntry>();
        }

        var normalized = NormalizePinyinPhrase(pinyinPlain);
        if (normalized.Length == 0)
        {
            return Array.Empty<DictEntry>();
        }

        var cacheKey = $"p:{limit}:{normalized}";

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (TryGetFromCacheNoLock(cacheKey, out var cached))
            {
                return cached;
            }

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT simplified, pinyin_plain, pinyin_tone, initials, char_len, freq, hanviet, meaning_vi
                FROM entries
                WHERE pinyin_plain = $p
                ORDER BY freq DESC
                LIMIT $limit
                """;
            cmd.Parameters.AddWithValue("$p", normalized);
            cmd.Parameters.AddWithValue("$limit", limit);

            var results = ReadEntries(cmd, limit);
            PutInCacheNoLock(cacheKey, results);
            return results;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<DictEntry> QueryBySimplified(string simplified, int limit = 8)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(simplified) || limit <= 0)
        {
            return Array.Empty<DictEntry>();
        }

        var trimmed = simplified.Trim();
        var cacheKey = $"{limit}:{trimmed}";
        if (_simplifiedCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        IReadOnlyList<DictEntry> results;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_simplifiedCache.TryGetValue(cacheKey, out cached))
            {
                return cached;
            }

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT simplified, pinyin_plain, pinyin_tone, initials, char_len, freq, hanviet, meaning_vi
                FROM entries
                WHERE simplified = $simplified
                ORDER BY freq DESC
                LIMIT $limit
                """;
            cmd.Parameters.AddWithValue("$simplified", trimmed);
            cmd.Parameters.AddWithValue("$limit", limit);

            results = ReadEntries(cmd, limit);
        }

        if (_simplifiedCache.Count >= SimplifiedCacheMaxEntries)
        {
            _simplifiedCache.Clear();
        }

        _simplifiedCache[cacheKey] = results;
        return results;
    }

    /// <inheritdoc />
    public IReadOnlyList<DictEntry> QueryByInitials(string initials, int charLen, int limit = 50)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (charLen <= 0 || limit <= 0)
        {
            return Array.Empty<DictEntry>();
        }

        var normalized = NormalizePinyinPhrase(initials);
        if (normalized.Length == 0)
        {
            return Array.Empty<DictEntry>();
        }

        var cacheKey = $"i:{charLen}:{limit}:{normalized}";

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (TryGetFromCacheNoLock(cacheKey, out var cached))
            {
                return cached;
            }

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT simplified, pinyin_plain, pinyin_tone, initials, char_len, freq, hanviet, meaning_vi
                FROM entries
                WHERE initials = $init AND char_len = $len
                ORDER BY freq DESC
                LIMIT $limit
                """;
            cmd.Parameters.AddWithValue("$init", normalized);
            cmd.Parameters.AddWithValue("$len", charLen);
            cmd.Parameters.AddWithValue("$limit", limit);

            var results = ReadEntries(cmd, limit);
            PutInCacheNoLock(cacheKey, results);
            return results;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<DictEntry> QueryByMixedTokens(IReadOnlyList<SyllableToken> tokens, int limit = 40)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (tokens.Count == 0 || limit <= 0)
        {
            return Array.Empty<DictEntry>();
        }

        var normalizedTexts = new string[tokens.Count];
        var firstLetters = new string[tokens.Count];
        var allFull = true;
        var allSingleLetterInitials = true;

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token is null)
            {
                return Array.Empty<DictEntry>();
            }

            var norm = PinyinTable.NormalizeSyllable(token.Text);
            if (norm.Length == 0)
            {
                return Array.Empty<DictEntry>();
            }

            normalizedTexts[i] = norm;
            firstLetters[i] = PinyinTable.GetFirstLetterInitial(norm);

            if (token.IsInitialOnly)
            {
                allFull = false;
                if (norm.Length != 1)
                {
                    allSingleLetterInitials = false;
                }
            }
            else
            {
                allSingleLetterInitials = false;
            }
        }

        if (allFull)
        {
            return QueryByPinyin(string.Join(' ', normalizedTexts), limit);
        }

        var initialsKey = string.Join(' ', firstLetters);
        if (allSingleLetterInitials)
        {
            return QueryByInitials(initialsKey, tokens.Count, limit);
        }

        var cacheKeyBuilder = new StringBuilder(32 + tokens.Count * 6);
        cacheKeyBuilder.Append("m:").Append(limit).Append(':');
        for (var i = 0; i < tokens.Count; i++)
        {
            if (i > 0)
            {
                cacheKeyBuilder.Append('|');
            }

            cacheKeyBuilder.Append(normalizedTexts[i]);
            cacheKeyBuilder.Append(tokens[i].IsInitialOnly ? ":1" : ":0");
        }

        var cacheKey = cacheKeyBuilder.ToString();
        var fetchLimit = Math.Max((int)Math.Min((long)limit * 15L, 50_000L), 1200);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (TryGetFromCacheNoLock(cacheKey, out var cached))
            {
                return cached;
            }

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT simplified, pinyin_plain, pinyin_tone, initials, char_len, freq, hanviet, meaning_vi
                FROM entries
                WHERE initials = $init AND char_len = $len
                ORDER BY freq DESC
                LIMIT $fetchLimit
                """;
            cmd.Parameters.AddWithValue("$init", initialsKey);
            cmd.Parameters.AddWithValue("$len", tokens.Count);
            cmd.Parameters.AddWithValue("$fetchLimit", fetchLimit);

            var results = new List<DictEntry>(Math.Min(limit, 64));
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    var pinyinPlain = reader.GetString(1);
                    if (!MatchesAllTokens(pinyinPlain, tokens))
                    {
                        continue;
                    }

                    results.Add(ReadEntryRow(reader));
                    if (results.Count >= limit)
                    {
                        break;
                    }
                }
            }

            IReadOnlyList<DictEntry> frozen = results.Count == 0 ? Array.Empty<DictEntry>() : results.ToArray();
            PutInCacheNoLock(cacheKey, frozen);
            return frozen;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<CharReading> GetCharReadings(string pinyinPlain, int limit = 80)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (limit <= 0)
        {
            return Array.Empty<CharReading>();
        }

        var normalized = PinyinTable.NormalizeSyllable(pinyinPlain);
        if (normalized.Length == 0 || !_charsByPinyin.TryGetValue(normalized, out var readings))
        {
            return Array.Empty<CharReading>();
        }

        if (readings.Count <= limit)
        {
            return readings;
        }

        var slice = new CharReading[limit];
        for (var i = 0; i < limit; i++)
        {
            slice[i] = readings[i];
        }

        return slice;
    }

    /// <inheritdoc />
    public CharReading? GetBestReadingForChar(string ch, string? preferredPinyin = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrEmpty(ch) || !_readingsByChar.TryGetValue(ch, out var readings) || readings.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredPinyin))
        {
            var normalizedPreferred = PinyinTable.NormalizeSyllable(preferredPinyin);
            if (normalizedPreferred.Length > 0)
            {
                for (var i = 0; i < readings.Count; i++)
                {
                    if (string.Equals(readings[i].PinyinPlain, normalizedPreferred, StringComparison.Ordinal))
                    {
                        return readings[i];
                    }
                }
            }
        }

        return readings[0];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cacheMap.Clear();
            _lruList.Clear();
            _connection.Dispose();
        }
    }

    internal static string NormalizePinyinPhrase(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return string.Empty;
        }

        if (parts.Length == 1)
        {
            return PinyinTable.NormalizeSyllable(parts[0]);
        }

        var normalized = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            var s = PinyinTable.NormalizeSyllable(part);
            if (s.Length > 0)
            {
                normalized.Add(s);
            }
        }

        return string.Join(' ', normalized);
    }

    private static (
        Dictionary<string, IReadOnlyList<CharReading>> ByPinyin,
        Dictionary<string, IReadOnlyList<CharReading>> ByChar)
        PreloadCharReadings(SqliteConnection connection)
    {
        var byPinyinMutable = new Dictionary<string, List<CharReading>>(512, StringComparer.Ordinal);
        var byCharMutable = new Dictionary<string, List<CharReading>>(16384, StringComparer.Ordinal);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT char, pinyin_plain, pinyin_tone, hanviet, meaning_vi, freq
            FROM char_readings
            ORDER BY freq DESC, char ASC, pinyin_plain ASC
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var ch = reader.GetString(0);
            var pinyinPlain = PinyinTable.NormalizeSyllable(reader.GetString(1));
            var reading = new CharReading(
                Char: ch,
                PinyinPlain: pinyinPlain,
                PinyinTone: reader.GetString(2),
                HanViet: reader.GetString(3),
                MeaningVi: reader.GetString(4),
                Freq: reader.GetInt32(5));

            if (!byPinyinMutable.TryGetValue(pinyinPlain, out var pinyinList))
            {
                pinyinList = new List<CharReading>();
                byPinyinMutable[pinyinPlain] = pinyinList;
            }
            pinyinList.Add(reading);

            if (!byCharMutable.TryGetValue(ch, out var charList))
            {
                charList = new List<CharReading>(2);
                byCharMutable[ch] = charList;
            }
            charList.Add(reading);
        }

        var byPinyin = new Dictionary<string, IReadOnlyList<CharReading>>(byPinyinMutable.Count, StringComparer.Ordinal);
        foreach (var (key, list) in byPinyinMutable)
        {
            byPinyin[key] = list.ToArray();
        }

        var byChar = new Dictionary<string, IReadOnlyList<CharReading>>(byCharMutable.Count, StringComparer.Ordinal);
        foreach (var (key, list) in byCharMutable)
        {
            byChar[key] = list.ToArray();
        }

        return (byPinyin, byChar);
    }

    private static IReadOnlyList<DictEntry> ReadEntries(SqliteCommand cmd, int limit)
    {
        var results = new List<DictEntry>(Math.Min(limit, 64));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadEntryRow(reader));
        }

        return results.Count == 0 ? Array.Empty<DictEntry>() : results.ToArray();
    }

    private static DictEntry ReadEntryRow(SqliteDataReader reader)
    {
        return new DictEntry(
            Simplified: reader.GetString(0),
            PinyinPlain: reader.GetString(1),
            PinyinTone: reader.GetString(2),
            Initials: reader.GetString(3),
            CharLen: reader.GetInt32(4),
            Freq: reader.GetInt32(5),
            HanViet: reader.GetString(6),
            MeaningVi: reader.GetString(7));
    }

    private static bool MatchesAllTokens(string pinyinPlain, IReadOnlyList<SyllableToken> tokens)
    {
        var syllables = pinyinPlain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (syllables.Length != tokens.Count)
        {
            return false;
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            if (!PinyinTable.MatchesToken(syllables[i], tokens[i]))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryGetFromCacheNoLock(string key, out IReadOnlyList<DictEntry> value)
    {
        if (_cacheMap.TryGetValue(key, out var node))
        {
            if (!ReferenceEquals(_lruList.First, node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
            }

            value = node.Value.Value;
            return true;
        }

        value = Array.Empty<DictEntry>();
        return false;
    }

    private void PutInCacheNoLock(string key, IReadOnlyList<DictEntry> value)
    {
        if (_cacheMap.TryGetValue(key, out var existing))
        {
            existing.Value = new CacheEntry(key, value);
            if (!ReferenceEquals(_lruList.First, existing))
            {
                _lruList.Remove(existing);
                _lruList.AddFirst(existing);
            }

            return;
        }

        var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, value));
        _lruList.AddFirst(node);
        _cacheMap[key] = node;

        while (_lruList.Count > _cacheCapacity && _lruList.Last is { } oldest)
        {
            _lruList.RemoveLast();
            _cacheMap.Remove(oldest.Value.Key);
        }
    }

    private readonly record struct CacheEntry(string Key, IReadOnlyList<DictEntry> Value);
}

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Storage;

/// <summary>
/// Thread-safe SQLite store for user frequency history and personal custom dictionary entries.
/// Serves hot-path reads (<see cref="GetFrequenciesByPinyin"/>, <see cref="GetCustomWordsByPinyin"/>,
/// <see cref="GetAllCustomWords"/>) lock-free from RAM snapshots while serializing SQLite writes
/// under a dedicated write lock. Validates database integrity on startup and automatically backs up
/// and recreates corrupt files.
/// </summary>
public sealed class UserLexiconStore : IUserLexiconStore
{
    private const string CsvHeader = "pinyin,phrase,hanviet,meaning_vi,priority";
    private const int SqliteCorruptErrorCode = 11;
    private const int SqliteFormatErrorCode = 24;
    private const int SqliteNotADbErrorCode = 26;

    private static readonly byte[] SqliteMagicHeader = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private static readonly IReadOnlyDictionary<string, UserFreqEntry> EmptyFreqMap =
        new ReadOnlyDictionary<string, UserFreqEntry>(new Dictionary<string, UserFreqEntry>(0, StringComparer.Ordinal));

    private readonly object _writeLock = new();
    private readonly SqliteConnection _connection;

    private volatile ConcurrentDictionary<string, IReadOnlyDictionary<string, UserFreqEntry>> _freqByPinyin;
    private volatile CustomWordsSnapshot _customWordsSnapshot;
    private volatile bool _disposed;

    public bool RecoveredFromCorruption { get; }

    public string? BackupFilePath { get; }

    public UserLexiconStore(string dbPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);

        var fullPath = Path.GetFullPath(dbPath);
        var parentDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        try
        {
            (_connection, _freqByPinyin, _customWordsSnapshot) = OpenAndInitialize(fullPath);
        }
        catch (Exception ex) when (IsCorruptionException(ex))
        {
            var backupPath = BackupCorruptDatabaseFiles(fullPath);
            RecoveredFromCorruption = true;
            BackupFilePath = backupPath;
            (_connection, _freqByPinyin, _customWordsSnapshot) = OpenAndInitialize(fullPath);
        }
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, UserFreqEntry> GetFrequenciesByPinyin(string pinyinPlain)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var normalized = DictionaryRepository.NormalizePinyinPhrase(pinyinPlain);
        if (normalized.Length == 0)
        {
            return EmptyFreqMap;
        }

        var snapshot = _freqByPinyin;
        return snapshot.TryGetValue(normalized, out var entries) ? entries : EmptyFreqMap;
    }

    /// <inheritdoc />
    public IReadOnlyList<UserFreqEntry> GetTopLearnedPhrases(int limit = 10)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var clampedLimit = Math.Clamp(limit, 0, 100);
        if (clampedLimit == 0)
        {
            return Array.Empty<UserFreqEntry>();
        }

        var snapshot = _freqByPinyin;
        var all = new List<UserFreqEntry>();
        foreach (var bucket in snapshot.Values)
        {
            foreach (var entry in bucket.Values)
            {
                if (entry.UseCount > 0)
                {
                    all.Add(entry);
                }
            }
        }

        if (all.Count == 0)
        {
            return Array.Empty<UserFreqEntry>();
        }

        all.Sort(static (a, b) =>
        {
            var countCmp = b.UseCount.CompareTo(a.UseCount);
            if (countCmp != 0)
            {
                return countCmp;
            }

            var utcCmp = b.LastUsedUtc.CompareTo(a.LastUsedUtc);
            if (utcCmp != 0)
            {
                return utcCmp;
            }

            return string.Compare(a.Phrase, b.Phrase, StringComparison.Ordinal);
        });

        if (all.Count > clampedLimit)
        {
            all.RemoveRange(clampedLimit, all.Count - clampedLimit);
        }

        return all;
    }

    /// <inheritdoc />
    public void RecordUsage(string phrase, string pinyinPlain, long? utcSeconds = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var cleanPhrase = phrase?.Trim() ?? string.Empty;
        var normalizedPinyin = DictionaryRepository.NormalizePinyinPhrase(pinyinPlain);
        if (cleanPhrase.Length == 0 || normalizedPinyin.Length == 0)
        {
            return;
        }

        var timestamp = utcSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        lock (_writeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            int updatedUseCount;
            long updatedLastUsedUtc;
            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO user_freq (phrase, pinyin_plain, use_count, last_used_utc)
                    VALUES ($phrase, $pinyin, 1, $utc)
                    ON CONFLICT(phrase, pinyin_plain) DO UPDATE SET
                        use_count = use_count + 1,
                        last_used_utc = excluded.last_used_utc
                    RETURNING use_count, last_used_utc
                    """;
                cmd.Parameters.AddWithValue("$phrase", cleanPhrase);
                cmd.Parameters.AddWithValue("$pinyin", normalizedPinyin);
                cmd.Parameters.AddWithValue("$utc", timestamp);

                using var reader = cmd.ExecuteReader();
                reader.Read();
                updatedUseCount = reader.GetInt32(0);
                updatedLastUsedUtc = reader.GetInt64(1);
            }

            var updatedEntry = new UserFreqEntry(cleanPhrase, normalizedPinyin, updatedUseCount, updatedLastUsedUtc);
            var freqMap = _freqByPinyin;
            Dictionary<string, UserFreqEntry> nextBucket;
            if (freqMap.TryGetValue(normalizedPinyin, out var existingBucket))
            {
                nextBucket = new Dictionary<string, UserFreqEntry>(existingBucket.Count + 1, StringComparer.Ordinal);
                foreach (var (k, v) in existingBucket)
                {
                    nextBucket[k] = v;
                }
            }
            else
            {
                nextBucket = new Dictionary<string, UserFreqEntry>(1, StringComparer.Ordinal);
            }

            nextBucket[cleanPhrase] = updatedEntry;
            freqMap[normalizedPinyin] = new ReadOnlyDictionary<string, UserFreqEntry>(nextBucket);
        }
    }

    /// <inheritdoc />
    public void ClearHistory()
    {
        lock (_writeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM user_freq;";
            cmd.ExecuteNonQuery();

            _freqByPinyin = new ConcurrentDictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>(StringComparer.Ordinal);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<CustomWord> GetCustomWordsByPinyin(string pinyinPlain)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var normalized = DictionaryRepository.NormalizePinyinPhrase(pinyinPlain);
        if (normalized.Length == 0)
        {
            return Array.Empty<CustomWord>();
        }

        var snapshot = _customWordsSnapshot;
        return snapshot.ByPinyin.TryGetValue(normalized, out var words) ? words : Array.Empty<CustomWord>();
    }

    /// <inheritdoc />
    public IReadOnlyList<CustomWord> GetAllCustomWords(string? search = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var allWords = _customWordsSnapshot.All;
        if (string.IsNullOrWhiteSpace(search))
        {
            return allWords;
        }

        var term = search.Trim();
        var normalizedPinyinTerm = DictionaryRepository.NormalizePinyinPhrase(term);
        var filtered = new List<CustomWord>(allWords.Count);

        for (var i = 0; i < allWords.Count; i++)
        {
            var word = allWords[i];
            if (word.PinyinPlain.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (normalizedPinyinTerm.Length > 0 && word.PinyinPlain.Contains(normalizedPinyinTerm, StringComparison.OrdinalIgnoreCase))
                || word.Phrase.Contains(term, StringComparison.OrdinalIgnoreCase)
                || word.HanViet.Contains(term, StringComparison.OrdinalIgnoreCase)
                || word.MeaningVi.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(word);
            }
        }

        return filtered;
    }

    /// <inheritdoc />
    public long AddCustomWord(CustomWord word)
    {
        ArgumentNullException.ThrowIfNull(word);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var normalizedPinyin = DictionaryRepository.NormalizePinyinPhrase(word.PinyinPlain);
        var cleanPhrase = word.Phrase?.Trim() ?? string.Empty;
        if (normalizedPinyin.Length == 0)
        {
            throw new ArgumentException("Pinyin cannot be empty.", nameof(word));
        }

        if (cleanPhrase.Length == 0)
        {
            throw new ArgumentException("Phrase cannot be empty.", nameof(word));
        }

        var hanViet = word.HanViet?.Trim() ?? string.Empty;
        var meaningVi = word.MeaningVi?.Trim() ?? string.Empty;

        lock (_writeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            long id;
            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO custom_words (pinyin_plain, phrase, hanviet, meaning_vi, priority)
                    VALUES ($pinyin, $phrase, $hanviet, $meaning, $priority);
                    SELECT last_insert_rowid();
                    """;
                cmd.Parameters.AddWithValue("$pinyin", normalizedPinyin);
                cmd.Parameters.AddWithValue("$phrase", cleanPhrase);
                cmd.Parameters.AddWithValue("$hanviet", hanViet);
                cmd.Parameters.AddWithValue("$meaning", meaningVi);
                cmd.Parameters.AddWithValue("$priority", word.Priority);

                id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            _customWordsSnapshot = LoadCustomWordsSnapshotNoLock(_connection);
            return id;
        }
    }

    /// <inheritdoc />
    public void UpdateCustomWord(CustomWord word)
    {
        ArgumentNullException.ThrowIfNull(word);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (word.Id <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(word), "Custom word Id must be positive.");
        }

        var normalizedPinyin = DictionaryRepository.NormalizePinyinPhrase(word.PinyinPlain);
        var cleanPhrase = word.Phrase?.Trim() ?? string.Empty;
        if (normalizedPinyin.Length == 0)
        {
            throw new ArgumentException("Pinyin cannot be empty.", nameof(word));
        }

        if (cleanPhrase.Length == 0)
        {
            throw new ArgumentException("Phrase cannot be empty.", nameof(word));
        }

        var hanViet = word.HanViet?.Trim() ?? string.Empty;
        var meaningVi = word.MeaningVi?.Trim() ?? string.Empty;

        lock (_writeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = """
                    UPDATE custom_words
                    SET pinyin_plain = $pinyin,
                        phrase = $phrase,
                        hanviet = $hanviet,
                        meaning_vi = $meaning,
                        priority = $priority
                    WHERE id = $id
                    """;
                cmd.Parameters.AddWithValue("$pinyin", normalizedPinyin);
                cmd.Parameters.AddWithValue("$phrase", cleanPhrase);
                cmd.Parameters.AddWithValue("$hanviet", hanViet);
                cmd.Parameters.AddWithValue("$meaning", meaningVi);
                cmd.Parameters.AddWithValue("$priority", word.Priority);
                cmd.Parameters.AddWithValue("$id", word.Id);
                cmd.ExecuteNonQuery();
            }

            _customWordsSnapshot = LoadCustomWordsSnapshotNoLock(_connection);
        }
    }

    /// <inheritdoc />
    public void DeleteCustomWord(long id)
    {
        lock (_writeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM custom_words WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }

            _customWordsSnapshot = LoadCustomWordsSnapshotNoLock(_connection);
        }
    }

    /// <inheritdoc />
    public int ImportCustomWordsCsv(string csvContent)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(csvContent))
        {
            return 0;
        }

        var content = csvContent[0] == '\uFEFF' ? csvContent[1..] : csvContent;
        var records = ParseCsvRecords(content);
        if (records.Count == 0)
        {
            return 0;
        }

        var startIndex = IsHeaderRow(records[0]) ? 1 : 0;

        lock (_writeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var importedCount = 0;
            using (var tx = _connection.BeginTransaction())
            {
                using var findCmd = _connection.CreateCommand();
                findCmd.Transaction = tx;
                findCmd.CommandText = """
                    SELECT id
                    FROM custom_words
                    WHERE pinyin_plain = $pinyin AND phrase = $phrase
                    LIMIT 1
                    """;
                var pFindPinyin = findCmd.Parameters.Add("$pinyin", SqliteType.Text);
                var pFindPhrase = findCmd.Parameters.Add("$phrase", SqliteType.Text);

                using var insertCmd = _connection.CreateCommand();
                insertCmd.Transaction = tx;
                insertCmd.CommandText = """
                    INSERT INTO custom_words (pinyin_plain, phrase, hanviet, meaning_vi, priority)
                    VALUES ($pinyin, $phrase, $hanviet, $meaning, $priority)
                    """;
                var pInsPinyin = insertCmd.Parameters.Add("$pinyin", SqliteType.Text);
                var pInsPhrase = insertCmd.Parameters.Add("$phrase", SqliteType.Text);
                var pInsHanViet = insertCmd.Parameters.Add("$hanviet", SqliteType.Text);
                var pInsMeaning = insertCmd.Parameters.Add("$meaning", SqliteType.Text);
                var pInsPriority = insertCmd.Parameters.Add("$priority", SqliteType.Integer);

                using var updateCmd = _connection.CreateCommand();
                updateCmd.Transaction = tx;
                updateCmd.CommandText = """
                    UPDATE custom_words
                    SET hanviet = $hanviet,
                        meaning_vi = $meaning,
                        priority = $priority
                    WHERE id = $id
                    """;
                var pUpdHanViet = updateCmd.Parameters.Add("$hanviet", SqliteType.Text);
                var pUpdMeaning = updateCmd.Parameters.Add("$meaning", SqliteType.Text);
                var pUpdPriority = updateCmd.Parameters.Add("$priority", SqliteType.Integer);
                var pUpdId = updateCmd.Parameters.Add("$id", SqliteType.Integer);

                for (var i = startIndex; i < records.Count; i++)
                {
                    var row = records[i];
                    if (row.Count < 2)
                    {
                        continue;
                    }

                    var pinyin = DictionaryRepository.NormalizePinyinPhrase(row[0]);
                    var phrase = row[1].Trim();
                    if (pinyin.Length == 0 || phrase.Length == 0)
                    {
                        continue;
                    }

                    var hanViet = row.Count > 2 ? row[2].Trim() : string.Empty;
                    var meaningVi = row.Count > 3 ? row[3].Trim() : string.Empty;
                    var priority = row.Count > 4 && int.TryParse(row[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPriority)
                        ? parsedPriority
                        : 100;

                    pFindPinyin.Value = pinyin;
                    pFindPhrase.Value = phrase;
                    var existingIdObj = findCmd.ExecuteScalar();

                    if (existingIdObj is not null and not DBNull)
                    {
                        pUpdHanViet.Value = hanViet;
                        pUpdMeaning.Value = meaningVi;
                        pUpdPriority.Value = priority;
                        pUpdId.Value = Convert.ToInt64(existingIdObj, CultureInfo.InvariantCulture);
                        updateCmd.ExecuteNonQuery();
                    }
                    else
                    {
                        pInsPinyin.Value = pinyin;
                        pInsPhrase.Value = phrase;
                        pInsHanViet.Value = hanViet;
                        pInsMeaning.Value = meaningVi;
                        pInsPriority.Value = priority;
                        insertCmd.ExecuteNonQuery();
                    }

                    importedCount++;
                }

                tx.Commit();
            }

            if (importedCount > 0)
            {
                _customWordsSnapshot = LoadCustomWordsSnapshotNoLock(_connection);
            }

            return importedCount;
        }
    }

    /// <inheritdoc />
    public string ExportCustomWordsCsv()
    {
        var words = GetAllCustomWords();
        var sb = new StringBuilder(64 + words.Count * 64);
        sb.Append(CsvHeader).Append("\r\n");

        foreach (var word in words)
        {
            AppendCsvField(sb, word.PinyinPlain);
            sb.Append(',');
            AppendCsvField(sb, word.Phrase);
            sb.Append(',');
            AppendCsvField(sb, word.HanViet);
            sb.Append(',');
            AppendCsvField(sb, word.MeaningVi);
            sb.Append(',');
            sb.Append(word.Priority.ToString(CultureInfo.InvariantCulture));
            sb.Append("\r\n");
        }

        return sb.ToString();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connection.Dispose();
        }
    }

    private static bool IsCorruptionException(Exception ex)
        => ex is InvalidDataException
           || (ex is SqliteException se && se.SqliteErrorCode is SqliteCorruptErrorCode or SqliteFormatErrorCode or SqliteNotADbErrorCode);

    private static (
        SqliteConnection Connection,
        ConcurrentDictionary<string, IReadOnlyDictionary<string, UserFreqEntry>> Frequencies,
        CustomWordsSnapshot CustomWords)
        OpenAndInitialize(string fullPath)
    {
        ValidateSqliteHeaderIfNonEmpty(fullPath);

        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        var connection = new SqliteConnection(connStr);
        try
        {
            connection.Open();
            VerifyQuickCheck(connection);

            using (var pragmaCmd = connection.CreateCommand())
            {
                pragmaCmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
                pragmaCmd.ExecuteNonQuery();
            }

            using (var schemaCmd = connection.CreateCommand())
            {
                schemaCmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS user_freq (
                        phrase        TEXT    NOT NULL,
                        pinyin_plain  TEXT    NOT NULL,
                        use_count     INTEGER NOT NULL DEFAULT 1,
                        last_used_utc INTEGER NOT NULL,
                        PRIMARY KEY (phrase, pinyin_plain)
                    );
                    CREATE INDEX IF NOT EXISTS idx_user_freq_pinyin ON user_freq (pinyin_plain, use_count DESC);

                    CREATE TABLE IF NOT EXISTS custom_words (
                        id            INTEGER PRIMARY KEY AUTOINCREMENT,
                        pinyin_plain  TEXT    NOT NULL,
                        phrase        TEXT    NOT NULL,
                        hanviet       TEXT    NOT NULL DEFAULT '',
                        meaning_vi    TEXT    NOT NULL DEFAULT '',
                        priority      INTEGER NOT NULL DEFAULT 100
                    );
                    CREATE INDEX IF NOT EXISTS idx_custom_pinyin ON custom_words (pinyin_plain, priority DESC);
                    """;
                schemaCmd.ExecuteNonQuery();
            }

            var frequencies = LoadFrequenciesSnapshotNoLock(connection);
            var customWords = LoadCustomWordsSnapshotNoLock(connection);

            return (connection, frequencies, customWords);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void ValidateSqliteHeaderIfNonEmpty(string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            return;
        }

        var info = new FileInfo(fullPath);
        if (info.Length == 0)
        {
            return;
        }

        if (info.Length < SqliteMagicHeader.Length)
        {
            throw new InvalidDataException("Existing database file is too small to be a valid SQLite 3 database.");
        }

        Span<byte> header = stackalloc byte[SqliteMagicHeader.Length];
        using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            fs.ReadExactly(header);
            if (!header.SequenceEqual(SqliteMagicHeader))
            {
                throw new InvalidDataException("Existing database file does not start with the SQLite 3 magic header.");
            }
        }
    }

    private static void VerifyQuickCheck(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA quick_check;";

        var rows = new List<string>(2);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
        }

        if (rows.Count != 1 || !string.Equals(rows[0], "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"SQLite quick_check failed: {string.Join("; ", rows)}");
        }
    }

    private static string BackupCorruptDatabaseFiles(string fullPath)
    {
        var baseBackupPath = $"{fullPath}.bak.{DateTime.UtcNow:yyyyMMddHHmmss}";
        var backupPath = baseBackupPath;
        var suffix = 1;
        while (File.Exists(backupPath))
        {
            backupPath = $"{baseBackupPath}.{suffix}";
            suffix++;
        }

        if (File.Exists(fullPath))
        {
            File.Move(fullPath, backupPath);
        }

        MoveSidecarIfExists(fullPath + "-wal", backupPath + "-wal");
        MoveSidecarIfExists(fullPath + "-shm", backupPath + "-shm");
        MoveSidecarIfExists(fullPath + "-journal", backupPath + "-journal");

        return backupPath;
    }

    private static void MoveSidecarIfExists(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath))
        {
            return;
        }

        if (File.Exists(destinationPath))
        {
            File.Delete(destinationPath);
        }

        File.Move(sourcePath, destinationPath);
    }

    private static ConcurrentDictionary<string, IReadOnlyDictionary<string, UserFreqEntry>> LoadFrequenciesSnapshotNoLock(
        SqliteConnection connection)
    {
        var grouped = new Dictionary<string, Dictionary<string, UserFreqEntry>>(StringComparer.Ordinal);

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT phrase, pinyin_plain, use_count, last_used_utc
                FROM user_freq
                ORDER BY use_count DESC
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var phrase = reader.GetString(0);
                var pinyin = DictionaryRepository.NormalizePinyinPhrase(reader.GetString(1));
                if (pinyin.Length == 0)
                {
                    continue;
                }

                var entry = new UserFreqEntry(
                    Phrase: phrase,
                    PinyinPlain: pinyin,
                    UseCount: reader.GetInt32(2),
                    LastUsedUtc: reader.GetInt64(3));

                if (!grouped.TryGetValue(pinyin, out var bucket))
                {
                    bucket = new Dictionary<string, UserFreqEntry>(StringComparer.Ordinal);
                    grouped[pinyin] = bucket;
                }

                bucket[phrase] = entry;
            }
        }

        var snapshot = new ConcurrentDictionary<string, IReadOnlyDictionary<string, UserFreqEntry>>(StringComparer.Ordinal);
        foreach (var (pinyin, bucket) in grouped)
        {
            snapshot[pinyin] = new ReadOnlyDictionary<string, UserFreqEntry>(bucket);
        }

        return snapshot;
    }

    private static CustomWordsSnapshot LoadCustomWordsSnapshotNoLock(SqliteConnection connection)
    {
        var allList = new List<CustomWord>();
        var byPinyinMutable = new Dictionary<string, List<CustomWord>>(StringComparer.Ordinal);

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, pinyin_plain, phrase, hanviet, meaning_vi, priority
                FROM custom_words
                ORDER BY priority DESC, id DESC
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var normalizedPinyin = DictionaryRepository.NormalizePinyinPhrase(reader.GetString(1));
                var word = new CustomWord(
                    Id: reader.GetInt64(0),
                    PinyinPlain: normalizedPinyin,
                    Phrase: reader.GetString(2),
                    HanViet: reader.GetString(3),
                    MeaningVi: reader.GetString(4),
                    Priority: reader.GetInt32(5));

                allList.Add(word);

                if (!byPinyinMutable.TryGetValue(normalizedPinyin, out var bucket))
                {
                    bucket = new List<CustomWord>(2);
                    byPinyinMutable[normalizedPinyin] = bucket;
                }

                bucket.Add(word);
            }
        }

        var allFrozen = allList.Count == 0
            ? (IReadOnlyList<CustomWord>)Array.Empty<CustomWord>()
            : Array.AsReadOnly(allList.ToArray());

        var byPinyinFrozen = new Dictionary<string, IReadOnlyList<CustomWord>>(byPinyinMutable.Count, StringComparer.Ordinal);
        foreach (var (pinyin, list) in byPinyinMutable)
        {
            byPinyinFrozen[pinyin] = Array.AsReadOnly(list.ToArray());
        }

        return new CustomWordsSnapshot(allFrozen, byPinyinFrozen);
    }

    private static void AppendCsvField(StringBuilder sb, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var needsQuoting = false;
        foreach (var ch in value)
        {
            if (ch is ',' or '"' or '\r' or '\n')
            {
                needsQuoting = true;
                break;
            }
        }

        if (!needsQuoting)
        {
            sb.Append(value);
            return;
        }

        sb.Append('"');
        foreach (var ch in value)
        {
            if (ch == '"')
            {
                sb.Append("\"\"");
            }
            else
            {
                sb.Append(ch);
            }
        }
        sb.Append('"');
    }

    private static bool IsHeaderRow(IReadOnlyList<string> row)
    {
        if (row.Count < 2)
        {
            return false;
        }

        var col0 = row[0].Trim();
        var col1 = row[1].Trim();
        return (string.Equals(col0, "pinyin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(col0, "pinyin_plain", StringComparison.OrdinalIgnoreCase))
            && string.Equals(col1, "phrase", StringComparison.OrdinalIgnoreCase);
    }

    private static List<List<string>> ParseCsvRecords(string csv)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldWasQuoted = false;

        for (var i = 0; i < csv.Length; i++)
        {
            var ch = csv[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < csv.Length && csv[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }

                continue;
            }

            if (ch == '"' && field.Length == 0 && !fieldWasQuoted)
            {
                inQuotes = true;
                fieldWasQuoted = true;
                continue;
            }

            if (ch == ',')
            {
                currentRow.Add(field.ToString());
                field.Clear();
                fieldWasQuoted = false;
                continue;
            }

            if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n')
                {
                    i++;
                }

                if (currentRow.Count > 0 || field.Length > 0 || fieldWasQuoted)
                {
                    currentRow.Add(field.ToString());
                    rows.Add(currentRow);
                    currentRow = new List<string>();
                    field.Clear();
                    fieldWasQuoted = false;
                }

                continue;
            }

            field.Append(ch);
        }

        if (currentRow.Count > 0 || field.Length > 0 || fieldWasQuoted)
        {
            currentRow.Add(field.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }

    private sealed record CustomWordsSnapshot(
        IReadOnlyList<CustomWord> All,
        Dictionary<string, IReadOnlyList<CustomWord>> ByPinyin);
}

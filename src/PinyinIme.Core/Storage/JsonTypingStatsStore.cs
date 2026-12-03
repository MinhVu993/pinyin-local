using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Storage;

/// <summary>
/// Thread-safe, atomic JSON-backed store for daily typing analytics.
/// </summary>
public sealed class JsonTypingStatsStore : ITypingStatsStore
{
    private const int CurrentEnvelopeVersion = 1;
    private const int MaxRetainedDays = 365;
    private const double MaxActiveWindowSeconds = 10.0;
    private const string DateFormat = "yyyy-MM-dd";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _lock = new();
    private readonly bool _autoFlushOnRecord;
    private readonly SortedDictionary<string, DailyTypingStat> _days = new(StringComparer.Ordinal);
    private DateTimeOffset? _lastActivityUtc;
    private bool _dirty;
    private bool _disposed;

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PinyinIme",
        "typing_stats.json");

    public string FilePath { get; }
    public bool RecoveredFromCorruption { get; }
    public string? BackupFilePath { get; }

    public JsonTypingStatsStore(string filePath, bool autoFlushOnRecord = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
        _autoFlushOnRecord = autoFlushOnRecord;

        if (!File.Exists(FilePath))
        {
            return;
        }

        try
        {
            LoadExistingFileNoLock(FilePath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            var backupPath = CreateUniqueBackupPath(FilePath);
            if (File.Exists(FilePath))
            {
                File.Move(FilePath, backupPath);
            }

            _days.Clear();
            WriteSnapshotAtomicNoLock();
            RecoveredFromCorruption = true;
            BackupFilePath = backupPath;
        }
    }

    /// <summary>
    /// Counts CJK Hanzi characters (Basic, Extension A, Compatibility Ideographs, and Extensions B..G).
    /// </summary>
    public static int CountHanziChars(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var v = rune.Value;
            if ((v >= 0x4E00 && v <= 0x9FFF)
                || (v >= 0x3400 && v <= 0x4DBF)
                || (v >= 0xF900 && v <= 0xFAFF)
                || (v >= 0x20000 && v <= 0x323AF))
            {
                count++;
            }
        }

        return count;
    }

    public void RecordPinyinCommit(int hanziCount, int keystrokes, bool isFirstCandidate, DateTimeOffset? now = null)
    {
        var safeHanzi = Math.Max(0, hanziCount);
        var safeKeystrokes = Math.Max(0, keystrokes);
        if (safeHanzi == 0 && safeKeystrokes == 0)
        {
            return;
        }

        var timestamp = now ?? DateTimeOffset.Now;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var dateKey = FormatDateKey(timestamp);
            var existing = GetOrCreateDayNoLock(dateKey);
            var activeDelta = ComputeActiveDeltaNoLock(timestamp, safeHanzi);

            _days[dateKey] = existing with
            {
                HanziCount = existing.HanziCount + safeHanzi,
                KeystrokeCount = existing.KeystrokeCount + safeKeystrokes,
                CommitCount = existing.CommitCount + 1,
                FirstCandidateHits = existing.FirstCandidateHits + (isFirstCandidate ? 1 : 0),
                ActiveSeconds = existing.ActiveSeconds + activeDelta
            };

            TrimRetentionNoLock();
            _dirty = true;
            if (_autoFlushOnRecord)
            {
                WriteSnapshotAtomicNoLock();
                _dirty = false;
            }
        }
    }

    public void RecordSnippetCommit(int expandedChars, int triggerChars, DateTimeOffset? now = null)
    {
        var safeExpanded = Math.Max(0, expandedChars);
        var safeTrigger = Math.Max(0, triggerChars);
        var charsSaved = Math.Max(0, safeExpanded - safeTrigger);

        var timestamp = now ?? DateTimeOffset.Now;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var dateKey = FormatDateKey(timestamp);
            var existing = GetOrCreateDayNoLock(dateKey);

            _days[dateKey] = existing with
            {
                SnippetCount = existing.SnippetCount + 1,
                SnippetCharsSaved = existing.SnippetCharsSaved + charsSaved
            };

            TrimRetentionNoLock();
            _dirty = true;
            if (_autoFlushOnRecord)
            {
                WriteSnapshotAtomicNoLock();
                _dirty = false;
            }
        }
    }

    public void RecordHandwritingCommit(int hanziCount, DateTimeOffset? now = null)
    {
        var safeHanzi = Math.Max(0, hanziCount);
        if (safeHanzi == 0)
        {
            return;
        }

        var timestamp = now ?? DateTimeOffset.Now;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var dateKey = FormatDateKey(timestamp);
            var existing = GetOrCreateDayNoLock(dateKey);
            var activeDelta = ComputeActiveDeltaNoLock(timestamp, safeHanzi);

            _days[dateKey] = existing with
            {
                HanziCount = existing.HanziCount + safeHanzi,
                HandwritingCount = existing.HandwritingCount + 1,
                ActiveSeconds = existing.ActiveSeconds + activeDelta
            };

            TrimRetentionNoLock();
            _dirty = true;
            if (_autoFlushOnRecord)
            {
                WriteSnapshotAtomicNoLock();
                _dirty = false;
            }
        }
    }

    public void RecordVoiceCommit(int hanziCount, DateTimeOffset? now = null)
    {
        var safeHanzi = Math.Max(0, hanziCount);
        if (safeHanzi == 0)
        {
            return;
        }

        var timestamp = now ?? DateTimeOffset.Now;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var dateKey = FormatDateKey(timestamp);
            var existing = GetOrCreateDayNoLock(dateKey);
            var activeDelta = ComputeActiveDeltaNoLock(timestamp, safeHanzi);

            _days[dateKey] = existing with
            {
                HanziCount = existing.HanziCount + safeHanzi,
                VoiceCount = existing.VoiceCount + 1,
                ActiveSeconds = existing.ActiveSeconds + activeDelta
            };

            TrimRetentionNoLock();
            _dirty = true;
            if (_autoFlushOnRecord)
            {
                WriteSnapshotAtomicNoLock();
                _dirty = false;
            }
        }
    }

    public TypingStatsSummary GetSummary(int chartDays = 7, DateTimeOffset? now = null)
    {
        var clampedDays = Math.Clamp(chartDays, 1, 90);
        var today = DateOnly.FromDateTime((now ?? DateTimeOffset.Now).Date);
        var todayKey = today.ToString(DateFormat, CultureInfo.InvariantCulture);
        var last7Start = today.AddDays(-6);
        var last30Start = today.AddDays(-29);

        lock (_lock)
        {
            var todayHanzi = 0;
            var last7Hanzi = 0;
            var last30Hanzi = 0;
            long totalHanzi = 0;
            long totalHanziForCpm = 0;
            double totalActiveSeconds = 0.0;
            var totalCommits = 0;
            var totalFirstHits = 0;
            var totalSnippets = 0;
            long totalSnippetCharsSaved = 0;
            var totalHandwriting = 0;
            var totalVoice = 0;

            var activeDates = new HashSet<DateOnly>();

            foreach (var stat in _days.Values)
            {
                totalHanzi += stat.HanziCount;
                totalCommits += stat.CommitCount;
                totalFirstHits += stat.FirstCandidateHits;
                totalSnippets += stat.SnippetCount;
                totalSnippetCharsSaved += stat.SnippetCharsSaved;
                totalHandwriting += stat.HandwritingCount;
                totalVoice += stat.VoiceCount;

                if (stat.ActiveSeconds > 0)
                {
                    totalHanziForCpm += stat.HanziCount;
                    totalActiveSeconds += stat.ActiveSeconds;
                }

                if (DateOnly.TryParseExact(stat.Date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    if (date == today)
                    {
                        todayHanzi = stat.HanziCount;
                    }

                    if (date >= last7Start && date <= today)
                    {
                        last7Hanzi += stat.HanziCount;
                    }

                    if (date >= last30Start && date <= today)
                    {
                        last30Hanzi += stat.HanziCount;
                    }

                    if (IsActiveDay(stat))
                    {
                        activeDates.Add(date);
                    }
                }
            }

            var averageCpm = totalActiveSeconds > 0
                ? (int)Math.Round(totalHanziForCpm / (totalActiveSeconds / 60.0))
                : 0;

            var firstCandidateRate = totalCommits > 0
                ? Math.Round(totalFirstHits * 100.0 / totalCommits, 1)
                : 0.0;

            var currentStreak = ComputeCurrentStreak(activeDates, today);
            var bestStreak = ComputeBestStreak(activeDates);

            var series = new List<DailyTypingStat>(clampedDays);
            var seriesStart = today.AddDays(-(clampedDays - 1));
            for (var i = 0; i < clampedDays; i++)
            {
                var d = seriesStart.AddDays(i);
                var key = d.ToString(DateFormat, CultureInfo.InvariantCulture);
                series.Add(_days.TryGetValue(key, out var existing)
                    ? existing
                    : new DailyTypingStat(key));
            }

            return new TypingStatsSummary(
                TodayHanzi: todayHanzi,
                Last7DaysHanzi: last7Hanzi,
                Last30DaysHanzi: last30Hanzi,
                TotalHanzi: totalHanzi,
                AverageCpm: averageCpm,
                CurrentStreakDays: currentStreak,
                BestStreakDays: bestStreak,
                FirstCandidateRatePercent: firstCandidateRate,
                TotalCommits: totalCommits,
                TotalSnippets: totalSnippets,
                TotalSnippetCharsSaved: totalSnippetCharsSaved,
                TotalHandwriting: totalHandwriting,
                TotalVoice: totalVoice,
                DailySeries: series);
        }
    }

    public void ResetAll()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _days.Clear();
            _lastActivityUtc = null;
            WriteSnapshotAtomicNoLock();
            _dirty = false;
        }
    }

    public void Flush()
    {
        lock (_lock)
        {
            if (!_dirty)
            {
                return;
            }

            WriteSnapshotAtomicNoLock();
            _dirty = false;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            if (_dirty)
            {
                WriteSnapshotAtomicNoLock();
                _dirty = false;
            }

            _disposed = true;
        }
    }

    private static bool IsActiveDay(DailyTypingStat stat) =>
        stat.HanziCount > 0 || stat.SnippetCount > 0 || stat.HandwritingCount > 0 || stat.VoiceCount > 0;

    private static int ComputeCurrentStreak(HashSet<DateOnly> activeDates, DateOnly today)
    {
        if (activeDates.Count == 0)
        {
            return 0;
        }

        var cursor = activeDates.Contains(today)
            ? today
            : activeDates.Contains(today.AddDays(-1))
                ? today.AddDays(-1)
                : default;

        if (cursor == default)
        {
            return 0;
        }

        var streak = 0;
        while (activeDates.Contains(cursor))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }

        return streak;
    }

    private static int ComputeBestStreak(HashSet<DateOnly> activeDates)
    {
        if (activeDates.Count == 0)
        {
            return 0;
        }

        var sorted = new List<DateOnly>(activeDates);
        sorted.Sort();

        var best = 1;
        var current = 1;
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i].DayNumber - sorted[i - 1].DayNumber == 1)
            {
                current++;
                if (current > best)
                {
                    best = current;
                }
            }
            else
            {
                current = 1;
            }
        }

        return best;
    }

    private double ComputeActiveDeltaNoLock(DateTimeOffset timestamp, int hanziCount)
    {
        double activeDelta;
        if (_lastActivityUtc.HasValue)
        {
            var delta = (timestamp - _lastActivityUtc.Value).TotalSeconds;
            activeDelta = delta > 0 && delta <= MaxActiveWindowSeconds
                ? delta
                : Math.Clamp(hanziCount * 0.45, 0.5, 4.0);
        }
        else
        {
            activeDelta = Math.Clamp(hanziCount * 0.45, 0.5, 4.0);
        }

        if (!_lastActivityUtc.HasValue || timestamp >= _lastActivityUtc.Value)
        {
            _lastActivityUtc = timestamp;
        }

        return activeDelta;
    }

    private DailyTypingStat GetOrCreateDayNoLock(string dateKey)
    {
        if (_days.TryGetValue(dateKey, out var existing))
        {
            return existing;
        }

        var created = new DailyTypingStat(dateKey);
        _days[dateKey] = created;
        return created;
    }

    private void TrimRetentionNoLock()
    {
        while (_days.Count > MaxRetainedDays)
        {
            string? oldestKey = null;
            foreach (var key in _days.Keys)
            {
                oldestKey = key;
                break;
            }

            if (oldestKey is null)
            {
                break;
            }

            _days.Remove(oldestKey);
        }
    }

    private static string FormatDateKey(DateTimeOffset timestamp) =>
        DateOnly.FromDateTime(timestamp.Date).ToString(DateFormat, CultureInfo.InvariantCulture);

    private void LoadExistingFileNoLock(string path)
    {
        var rawText = File.ReadAllText(path, Encoding.UTF8);
        if (rawText.Length > 0 && rawText[0] == '\uFEFF')
        {
            rawText = rawText[1..];
        }

        var envelope = JsonSerializer.Deserialize<TypingStatsEnvelope>(rawText, SerializerOptions);
        if (envelope is null || envelope.Days is null)
        {
            throw new InvalidDataException("Typing stats JSON is missing a valid 'days' array.");
        }

        _days.Clear();
        foreach (var day in envelope.Days)
        {
            if (day is null || string.IsNullOrWhiteSpace(day.Date))
            {
                continue;
            }

            if (!DateOnly.TryParseExact(day.Date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                continue;
            }

            _days[day.Date] = new DailyTypingStat(
                Date: day.Date,
                HanziCount: Math.Max(0, day.HanziCount),
                KeystrokeCount: Math.Max(0, day.KeystrokeCount),
                CommitCount: Math.Max(0, day.CommitCount),
                FirstCandidateHits: Math.Max(0, day.FirstCandidateHits),
                SnippetCount: Math.Max(0, day.SnippetCount),
                SnippetCharsSaved: Math.Max(0, day.SnippetCharsSaved),
                HandwritingCount: Math.Max(0, day.HandwritingCount),
                VoiceCount: Math.Max(0, day.VoiceCount),
                ActiveSeconds: double.IsFinite(day.ActiveSeconds) && day.ActiveSeconds > 0 ? day.ActiveSeconds : 0.0);
        }

        TrimRetentionNoLock();
    }

    private void WriteSnapshotAtomicNoLock()
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var envelope = new TypingStatsEnvelope(CurrentEnvelopeVersion, _days.Values.ToList());
        var json = JsonSerializer.Serialize(envelope, SerializerOptions);

        var tempPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup of temp file.
                }
            }
        }
    }

    private static string CreateUniqueBackupPath(string filePath)
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var basePath = $"{filePath}.bak.{stamp}";
        if (!File.Exists(basePath))
        {
            return basePath;
        }

        for (var i = 1; i < 1000; i++)
        {
            var candidate = $"{basePath}.{i}";
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return $"{basePath}.{Guid.NewGuid():N}";
    }

    private sealed record TypingStatsEnvelope(int Version, List<DailyTypingStat> Days);
}

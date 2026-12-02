using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Storage;

/// <summary>
/// Thread-safe, atomic JSON-backed store for reusable text snippets.
/// Serves all read/query operations lock-free from a sorted immutable RAM snapshot while
/// serializing mutations under a write lock and persisting atomically via temp-file swap
/// before publishing the new snapshot.
/// </summary>
public sealed class JsonSnippetStore : ISnippetStore
{
    private const int CurrentEnvelopeVersion = 1;
    private const string CsvHeader = "trigger,title,content,category";
    private const string AllCategoryLabel = "Tất cả";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _writeLock = new();
    private volatile SnippetEntry[] _snapshot;

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PinyinIme",
        "snippets.json");

    public string FilePath { get; }
    public bool RecoveredFromCorruption { get; }
    public string? BackupFilePath { get; }

    public JsonSnippetStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;

        if (!File.Exists(FilePath))
        {
            var seeded = CreateStarterSnippets(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Array.Sort(seeded, CompareDefaultOrder);
            WriteSnapshotAtomicNoLock(seeded);
            _snapshot = seeded;
            return;
        }

        try
        {
            var (items, seededFlag) = LoadExistingFile(FilePath);
            if (!seededFlag && items.Length == 0)
            {
                var starter = CreateStarterSnippets(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                Array.Sort(starter, CompareDefaultOrder);
                WriteSnapshotAtomicNoLock(starter);
                _snapshot = starter;
            }
            else
            {
                Array.Sort(items, CompareDefaultOrder);
                _snapshot = items;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            var backupPath = CreateUniqueBackupPath(FilePath);
            if (File.Exists(FilePath))
            {
                File.Move(FilePath, backupPath);
            }

            var starter = CreateStarterSnippets(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Array.Sort(starter, CompareDefaultOrder);
            WriteSnapshotAtomicNoLock(starter);
            _snapshot = starter;
            RecoveredFromCorruption = true;
            BackupFilePath = backupPath;
        }
    }

    /// <summary>
    /// Normalizes a raw snippet trigger: trims whitespace, strips leading <c>'/'</c>, lowercases ASCII letters,
    /// keeps only <c>[a-z0-9_-]</c>, and caps length at 32 characters.
    /// </summary>
    public static string NormalizeTrigger(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var span = raw.AsSpan().Trim().TrimStart('/');
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        Span<char> buffer = stackalloc char[SnippetEntry.MaxTriggerLength];
        var written = 0;

        for (var i = 0; i < span.Length && written < buffer.Length; i++)
        {
            var ch = span[i];
            if (ch is >= 'A' and <= 'Z')
            {
                buffer[written++] = (char)(ch + ('a' - 'A'));
            }
            else if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-')
            {
                buffer[written++] = ch;
            }
        }

        return written == 0 ? string.Empty : new string(buffer[..written]);
    }

    /// <inheritdoc />
    public IReadOnlyList<SnippetEntry> GetAll(string? category = null, string? search = null)
    {
        var snapshot = _snapshot;
        var cleanCategory = category?.Trim();
        var filterCategory = !string.IsNullOrEmpty(cleanCategory)
            && !string.Equals(cleanCategory, AllCategoryLabel, StringComparison.OrdinalIgnoreCase);

        var term = search?.Trim();
        var filterSearch = !string.IsNullOrEmpty(term);

        if (!filterCategory && !filterSearch)
        {
            return Array.AsReadOnly(snapshot);
        }

        var results = new List<SnippetEntry>(snapshot.Length);
        for (var i = 0; i < snapshot.Length; i++)
        {
            var item = snapshot[i];
            if (filterCategory && !string.Equals(item.Category, cleanCategory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (filterSearch && !MatchesSearchTerm(item, term!))
            {
                continue;
            }

            results.Add(item);
        }

        return results;
    }

    /// <inheritdoc />
    public IReadOnlyList<SnippetEntry> SearchForCommand(string query, int maxResults = 50)
    {
        if (maxResults <= 0)
        {
            return Array.Empty<SnippetEntry>();
        }

        var snapshot = _snapshot;
        if (snapshot.Length == 0)
        {
            return Array.Empty<SnippetEntry>();
        }

        var q = (query ?? string.Empty).Trim().TrimStart('/');
        if (q.Length == 0)
        {
            var take = Math.Min(maxResults, snapshot.Length);
            if (take == snapshot.Length)
            {
                return Array.AsReadOnly(snapshot);
            }

            var top = new SnippetEntry[take];
            Array.Copy(snapshot, top, take);
            return Array.AsReadOnly(top);
        }

        var tier0 = new List<SnippetEntry>(4);
        var tier1 = new List<SnippetEntry>(16);
        var tier2 = new List<SnippetEntry>(16);

        // Snapshot is already sorted by UseCount DESC, UpdatedUtc DESC, Trigger ASC,
        // so collecting each tier in snapshot order preserves exact within-tier ordering.
        for (var i = 0; i < snapshot.Length; i++)
        {
            var item = snapshot[i];
            if (item.Trigger.Equals(q, StringComparison.OrdinalIgnoreCase))
            {
                tier0.Add(item);
            }
            else if (item.Trigger.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            {
                tier1.Add(item);
            }
            else if (MatchesSearchTerm(item, q))
            {
                tier2.Add(item);
            }
        }

        var total = Math.Min(maxResults, tier0.Count + tier1.Count + tier2.Count);
        if (total == 0)
        {
            return Array.Empty<SnippetEntry>();
        }

        var results = new List<SnippetEntry>(total);
        AppendUpTo(results, tier0, total);
        AppendUpTo(results, tier1, total);
        AppendUpTo(results, tier2, total);
        return results;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetCategories()
    {
        var snapshot = _snapshot;
        if (snapshot.Length == 0)
        {
            return Array.Empty<string>();
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        for (var i = 0; i < snapshot.Length; i++)
        {
            var cat = snapshot[i].Category;
            if (!string.IsNullOrWhiteSpace(cat) && seen.Add(cat))
            {
                list.Add(cat);
            }
        }

        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    /// <inheritdoc />
    public SnippetEntry? GetById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var trimmedId = id.Trim();
        var snapshot = _snapshot;
        for (var i = 0; i < snapshot.Length; i++)
        {
            if (string.Equals(snapshot[i].Id, trimmedId, StringComparison.OrdinalIgnoreCase))
            {
                return snapshot[i];
            }
        }

        return null;
    }

    /// <inheritdoc />
    public SnippetEntry? GetByTrigger(string trigger)
    {
        var normalized = NormalizeTrigger(trigger);
        if (normalized.Length == 0)
        {
            return null;
        }

        var snapshot = _snapshot;
        for (var i = 0; i < snapshot.Length; i++)
        {
            if (string.Equals(snapshot[i].Trigger, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return snapshot[i];
            }
        }

        return null;
    }

    /// <inheritdoc />
    public SnippetEntry Upsert(SnippetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var normalizedTrigger = NormalizeTrigger(entry.Trigger);
        if (normalizedTrigger.Length == 0)
        {
            throw new ArgumentException("Snippet trigger cannot be empty after normalization.", nameof(entry));
        }

        var title = NormalizeTitle(entry.Title);
        if (title.Length == 0)
        {
            throw new ArgumentException("Snippet title cannot be empty.", nameof(entry));
        }

        var content = NormalizeContent(entry.Content);
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException("Snippet content cannot be empty.", nameof(entry));
        }

        var category = NormalizeCategory(entry.Category);
        var updatedUtc = entry.UpdatedUtc > 0
            ? entry.UpdatedUtc
            : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var requestedId = entry.Id?.Trim() ?? string.Empty;

        lock (_writeLock)
        {
            var current = _snapshot;
            var list = new List<SnippetEntry>(current.Length + 1);
            list.AddRange(current);

            var existingByIdIndex = -1;
            if (requestedId.Length > 0)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (string.Equals(list[i].Id, requestedId, StringComparison.OrdinalIgnoreCase))
                    {
                        existingByIdIndex = i;
                        break;
                    }
                }
            }

            SnippetEntry persisted;
            if (existingByIdIndex >= 0)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (i != existingByIdIndex
                        && string.Equals(list[i].Trigger, normalizedTrigger, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException($"Snippet trigger '{normalizedTrigger}' already exists.");
                    }
                }

                var existing = list[existingByIdIndex];
                var useCount = entry.UseCount > 0 ? entry.UseCount : existing.UseCount;
                persisted = new SnippetEntry(
                    Id: existing.Id,
                    Trigger: normalizedTrigger,
                    Title: title,
                    Content: content,
                    Category: category,
                    UseCount: useCount,
                    UpdatedUtc: updatedUtc);
                list[existingByIdIndex] = persisted;
            }
            else
            {
                var existingByTriggerIndex = FindIndexByTrigger(list, normalizedTrigger);
                if (existingByTriggerIndex >= 0)
                {
                    var existing = list[existingByTriggerIndex];
                    persisted = new SnippetEntry(
                        Id: existing.Id,
                        Trigger: normalizedTrigger,
                        Title: title,
                        Content: content,
                        Category: category,
                        UseCount: existing.UseCount,
                        UpdatedUtc: updatedUtc);
                    list[existingByTriggerIndex] = persisted;
                }
                else
                {
                    persisted = new SnippetEntry(
                        Id: NewId(),
                        Trigger: normalizedTrigger,
                        Title: title,
                        Content: content,
                        Category: category,
                        UseCount: Math.Max(0, entry.UseCount),
                        UpdatedUtc: updatedUtc);
                    list.Add(persisted);
                }
            }

            var nextSnapshot = list.ToArray();
            Array.Sort(nextSnapshot, CompareDefaultOrder);
            WriteSnapshotAtomicNoLock(nextSnapshot);
            _snapshot = nextSnapshot;
            return persisted;
        }
    }

    /// <inheritdoc />
    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var trimmedId = id.Trim();
        lock (_writeLock)
        {
            var current = _snapshot;
            var index = -1;
            for (var i = 0; i < current.Length; i++)
            {
                if (string.Equals(current[i].Id, trimmedId, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                return false;
            }

            var nextSnapshot = new SnippetEntry[current.Length - 1];
            if (index > 0)
            {
                Array.Copy(current, 0, nextSnapshot, 0, index);
            }

            if (index < current.Length - 1)
            {
                Array.Copy(current, index + 1, nextSnapshot, index, current.Length - index - 1);
            }

            WriteSnapshotAtomicNoLock(nextSnapshot);
            _snapshot = nextSnapshot;
            return true;
        }
    }

    /// <inheritdoc />
    public void RecordUse(string id, long? utcSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        var trimmedId = id.Trim();
        var timestamp = utcSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        lock (_writeLock)
        {
            var current = _snapshot;
            var index = -1;
            for (var i = 0; i < current.Length; i++)
            {
                if (string.Equals(current[i].Id, trimmedId, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                return;
            }

            var nextSnapshot = new SnippetEntry[current.Length];
            Array.Copy(current, nextSnapshot, current.Length);
            var existing = nextSnapshot[index];
            nextSnapshot[index] = existing with
            {
                UseCount = existing.UseCount + 1,
                UpdatedUtc = timestamp
            };

            Array.Sort(nextSnapshot, CompareDefaultOrder);
            WriteSnapshotAtomicNoLock(nextSnapshot);
            _snapshot = nextSnapshot;
        }
    }

    /// <inheritdoc />
    public int ImportJson(string jsonContent)
    {
        if (string.IsNullOrWhiteSpace(jsonContent))
        {
            return 0;
        }

        var content = StripBom(jsonContent);
        using var doc = JsonDocument.Parse(content);

        JsonElement itemsElement;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            itemsElement = doc.RootElement;
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object
            && TryGetPropertyCaseInsensitive(doc.RootElement, "items", out var prop)
            && prop.ValueKind == JsonValueKind.Array)
        {
            itemsElement = prop;
        }
        else
        {
            return 0;
        }

        var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var candidates = new List<ImportedSnippetCandidate>();
        foreach (var element in itemsElement.EnumerateArray())
        {
            if (TryParseJsonCandidate(element, nowUtc, out var candidate))
            {
                candidates.Add(candidate);
            }
        }

        if (candidates.Count == 0)
        {
            return 0;
        }

        return MergeCandidatesAtomic(candidates);
    }

    /// <inheritdoc />
    public string ExportJson()
    {
        return SerializeEnvelope(_snapshot);
    }

    /// <inheritdoc />
    public int ImportCsv(string csvContent)
    {
        if (string.IsNullOrWhiteSpace(csvContent))
        {
            return 0;
        }

        var content = StripBom(csvContent);
        var records = ParseCsvRecords(content);
        if (records.Count == 0)
        {
            return 0;
        }

        var startIndex = IsCsvHeaderRow(records[0]) ? 1 : 0;
        var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var candidates = new List<ImportedSnippetCandidate>();

        for (var i = startIndex; i < records.Count; i++)
        {
            var row = records[i];
            if (row.Count < 3)
            {
                continue;
            }

            var trigger = NormalizeTrigger(row[0]);
            var title = NormalizeTitle(row[1]);
            var body = NormalizeContent(row[2]);
            if (trigger.Length == 0 || title.Length == 0 || string.IsNullOrWhiteSpace(body))
            {
                continue;
            }

            var category = NormalizeCategory(row.Count > 3 ? row[3] : null);
            candidates.Add(new ImportedSnippetCandidate(trigger, title, body, category, UseCount: 0, UpdatedUtc: nowUtc));
        }

        if (candidates.Count == 0)
        {
            return 0;
        }

        return MergeCandidatesAtomic(candidates);
    }

    /// <inheritdoc />
    public string ExportCsv()
    {
        var snapshot = _snapshot;
        var sb = new StringBuilder(64 + snapshot.Length * 96);
        sb.Append(CsvHeader).Append("\r\n");

        for (var i = 0; i < snapshot.Length; i++)
        {
            var item = snapshot[i];
            AppendCsvField(sb, item.Trigger);
            sb.Append(',');
            AppendCsvField(sb, item.Title);
            sb.Append(',');
            AppendCsvField(sb, item.Content);
            sb.Append(',');
            AppendCsvField(sb, item.Category);
            sb.Append("\r\n");
        }

        return sb.ToString();
    }

    private int MergeCandidatesAtomic(List<ImportedSnippetCandidate> candidates)
    {
        lock (_writeLock)
        {
            var current = _snapshot;
            var list = new List<SnippetEntry>(current.Length + candidates.Count);
            list.AddRange(current);

            var indexByTrigger = new Dictionary<string, int>(list.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < list.Count; i++)
            {
                indexByTrigger[list[i].Trigger] = i;
            }

            for (var i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (indexByTrigger.TryGetValue(c.Trigger, out var existingIndex))
                {
                    var existing = list[existingIndex];
                    list[existingIndex] = existing with
                    {
                        Trigger = c.Trigger,
                        Title = c.Title,
                        Content = c.Content,
                        Category = c.Category,
                        UpdatedUtc = c.UpdatedUtc
                    };
                }
                else
                {
                    indexByTrigger[c.Trigger] = list.Count;
                    list.Add(new SnippetEntry(
                        Id: NewId(),
                        Trigger: c.Trigger,
                        Title: c.Title,
                        Content: c.Content,
                        Category: c.Category,
                        UseCount: c.UseCount,
                        UpdatedUtc: c.UpdatedUtc));
                }
            }

            var nextSnapshot = list.ToArray();
            Array.Sort(nextSnapshot, CompareDefaultOrder);
            WriteSnapshotAtomicNoLock(nextSnapshot);
            _snapshot = nextSnapshot;
            return candidates.Count;
        }
    }

    private static (SnippetEntry[] Items, bool Seeded) LoadExistingFile(string path)
    {
        var rawText = StripBom(File.ReadAllText(path, Encoding.UTF8));
        using var doc = JsonDocument.Parse(rawText);

        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Snippet store root must be a JSON object.");
        }

        if (!TryGetPropertyCaseInsensitive(doc.RootElement, "items", out var itemsElement)
            || itemsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Snippet store JSON is missing a valid 'items' array.");
        }

        var seeded = false;
        if (TryGetPropertyCaseInsensitive(doc.RootElement, "seeded", out var seededElement))
        {
            if (seededElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                seeded = seededElement.GetBoolean();
            }
            else
            {
                throw new InvalidDataException("Snippet store JSON 'seeded' field must be boolean.");
            }
        }

        var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var items = new List<SnippetEntry>();
        var seenTriggers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var element in itemsElement.EnumerateArray())
        {
            if (!TryParseJsonCandidate(element, nowUtc, out var candidate))
            {
                continue;
            }

            if (!seenTriggers.Add(candidate.Trigger))
            {
                continue;
            }

            var id = string.Empty;
            if (TryGetStringProperty(element, "id", out var rawId))
            {
                var trimmedId = rawId.Trim();
                if (trimmedId.Length > 0 && seenIds.Add(trimmedId))
                {
                    id = trimmedId;
                }
            }

            if (id.Length == 0)
            {
                id = NewId();
                seenIds.Add(id);
            }

            items.Add(new SnippetEntry(
                Id: id,
                Trigger: candidate.Trigger,
                Title: candidate.Title,
                Content: candidate.Content,
                Category: candidate.Category,
                UseCount: candidate.UseCount,
                UpdatedUtc: candidate.UpdatedUtc));
        }

        return (items.ToArray(), seeded);
    }

    private static bool TryParseJsonCandidate(
        JsonElement element,
        long defaultUpdatedUtc,
        out ImportedSnippetCandidate candidate)
    {
        candidate = default;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!TryGetStringProperty(element, "trigger", out var rawTrigger)
            || !TryGetStringProperty(element, "title", out var rawTitle)
            || !TryGetStringProperty(element, "content", out var rawContent))
        {
            return false;
        }

        var trigger = NormalizeTrigger(rawTrigger);
        var title = NormalizeTitle(rawTitle);
        var content = NormalizeContent(rawContent);
        if (trigger.Length == 0 || title.Length == 0 || string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        string? rawCategory = null;
        if (TryGetPropertyCaseInsensitive(element, "category", out var catProp)
            && catProp.ValueKind == JsonValueKind.String)
        {
            rawCategory = catProp.GetString();
        }

        var category = NormalizeCategory(rawCategory);

        var useCount = 0;
        if (TryGetPropertyCaseInsensitive(element, "useCount", out var useProp)
            && useProp.ValueKind == JsonValueKind.Number
            && useProp.TryGetInt32(out var parsedUseCount))
        {
            useCount = Math.Max(0, parsedUseCount);
        }

        var updatedUtc = defaultUpdatedUtc;
        if (TryGetPropertyCaseInsensitive(element, "updatedUtc", out var updProp)
            && updProp.ValueKind == JsonValueKind.Number
            && updProp.TryGetInt64(out var parsedUpdatedUtc)
            && parsedUpdatedUtc > 0)
        {
            updatedUtc = parsedUpdatedUtc;
        }

        candidate = new ImportedSnippetCandidate(trigger, title, content, category, useCount, updatedUtc);
        return true;
    }

    private static bool TryGetStringProperty(JsonElement obj, string name, out string value)
    {
        if (TryGetPropertyCaseInsensitive(obj, name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString() ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static SnippetEntry[] CreateStarterSnippets(long nowUtc) =>
    [
        new SnippetEntry(
            Id: NewId(),
            Trigger: "hi",
            Title: "Lời chào lịch sự",
            Content: "您好，请问有什么可以帮您？",
            Category: "Giao tiếp",
            UseCount: 0,
            UpdatedUtc: nowUtc),
        new SnippetEntry(
            Id: NewId(),
            Trigger: "thx",
            Title: "Cảm ơn đối tác",
            Content: "非常感谢您的支持与配合！",
            Category: "Giao tiếp",
            UseCount: 0,
            UpdatedUtc: nowUtc),
        new SnippetEntry(
            Id: NewId(),
            Trigger: "reply",
            Title: "Xác nhận đã nhận",
            Content: "收到，谢谢！我核对后会尽快回复您。",
            Category: "Công việc",
            UseCount: 0,
            UpdatedUtc: nowUtc),
        new SnippetEntry(
            Id: NewId(),
            Trigger: "sig",
            Title: "Chữ ký cuối thư",
            Content: "此致\n敬礼！\n{date_cn}",
            Category: "Công việc",
            UseCount: 0,
            UpdatedUtc: nowUtc),
        new SnippetEntry(
            Id: NewId(),
            Trigger: "meet",
            Title: "Mẫu lịch họp",
            Content: "会议时间：{date_cn} {time}\n会议主题：{cursor}",
            Category: "Công việc",
            UseCount: 0,
            UpdatedUtc: nowUtc),
        new SnippetEntry(
            Id: NewId(),
            Trigger: "quote",
            Title: "Hỏi báo giá & giao hàng",
            Content: "您好，请问这款产品目前的报价和交期是多少？{cursor}",
            Category: "Kinh doanh",
            UseCount: 0,
            UpdatedUtc: nowUtc)
    ];

    private void WriteSnapshotAtomicNoLock(SnippetEntry[] items)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = SerializeEnvelope(items);
        var tempPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch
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

            throw;
        }
    }

    private static string SerializeEnvelope(SnippetEntry[] items)
    {
        var envelope = new SnippetEnvelope(CurrentEnvelopeVersion, Seeded: true, Items: items);
        return JsonSerializer.Serialize(envelope, SerializerOptions);
    }

    private static string CreateUniqueBackupPath(string originalPath)
    {
        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var baseBackup = $"{originalPath}.bak.{timestamp}";
        if (!File.Exists(baseBackup))
        {
            return baseBackup;
        }

        for (var i = 1; i < 10_000; i++)
        {
            var candidate = $"{baseBackup}.{i}";
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return $"{baseBackup}.{Guid.NewGuid():N}";
    }

    private static int CompareDefaultOrder(SnippetEntry a, SnippetEntry b)
    {
        var useCompare = b.UseCount.CompareTo(a.UseCount);
        if (useCompare != 0)
        {
            return useCompare;
        }

        var updatedCompare = b.UpdatedUtc.CompareTo(a.UpdatedUtc);
        if (updatedCompare != 0)
        {
            return updatedCompare;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(a.Trigger, b.Trigger);
    }

    private static bool MatchesSearchTerm(SnippetEntry item, string term)
        => item.Trigger.Contains(term, StringComparison.OrdinalIgnoreCase)
           || item.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
           || item.Category.Contains(term, StringComparison.OrdinalIgnoreCase)
           || item.Content.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static void AppendUpTo(List<SnippetEntry> destination, List<SnippetEntry> source, int limit)
    {
        for (var i = 0; i < source.Count && destination.Count < limit; i++)
        {
            destination.Add(source[i]);
        }
    }

    private static int FindIndexByTrigger(List<SnippetEntry> list, string normalizedTrigger)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Trigger, normalizedTrigger, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static string NormalizeTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        return TruncateSafely(raw.Trim(), SnippetEntry.MaxTitleLength).TrimEnd();
    }

    private static string NormalizeContent(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        return raw.Replace("\r\n", "\n", StringComparison.Ordinal)
                  .Replace('\r', '\n');
    }

    private static string NormalizeCategory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return SnippetEntry.DefaultCategory;
        }

        var normalized = TruncateSafely(raw.Trim(), SnippetEntry.MaxCategoryLength).TrimEnd();
        return normalized.Length == 0 ? SnippetEntry.DefaultCategory : normalized;
    }

    private static string TruncateSafely(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        var cut = maxLength;
        if (cut > 0 && char.IsHighSurrogate(value[cut - 1]))
        {
            cut--;
        }

        return value[..cut];
    }

    private static string StripBom(string text)
        => text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static void AppendCsvField(StringBuilder sb, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        var needsQuoting = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] is ',' or '"' or '\r' or '\n')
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
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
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

    private static bool IsCsvHeaderRow(IReadOnlyList<string> row)
    {
        if (row.Count < 3)
        {
            return false;
        }

        return string.Equals(row[0].Trim(), "trigger", StringComparison.OrdinalIgnoreCase)
            && string.Equals(row[1].Trim(), "title", StringComparison.OrdinalIgnoreCase)
            && string.Equals(row[2].Trim(), "content", StringComparison.OrdinalIgnoreCase);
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

    private sealed record SnippetEnvelope(int Version, bool Seeded, SnippetEntry[] Items);

    private readonly record struct ImportedSnippetCandidate(
        string Trigger,
        string Title,
        string Content,
        string Category,
        int UseCount,
        long UpdatedUtc);
}

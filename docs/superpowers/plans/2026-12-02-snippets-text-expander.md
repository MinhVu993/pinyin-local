# Snippets / Text Expander Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build an offline Snippets / Text Expander system backed by `%APPDATA%\PinyinIme\snippets.json`, featuring dynamic variable expansion with Simplified/Traditional conversion, inline `/` command triggering in `InputSession`, a skin-synced `Ctrl+Shift+P` Quick Snippet Palette, and a dedicated `Đoạn mẫu` management tab in `SettingsWindow`.

**Architecture:** Pure `net8.0` models, atomic JSON persistence (`JsonSnippetStore`), single-pass template expansion (`SnippetExpander`), and inline `/` command handling (`InputSession`) live strictly in `PinyinIme.Core` with zero UI/Win32 dependencies. `PinyinIme.App` wires `UnicodeTextInjector.SendText(text, cursorLeftSteps)`, off-thread usage tracking, a focus-restoring `SnippetPaletteWindow` (`Ctrl+Shift+P`), Tray shortcut, and a two-column `Đoạn mẫu` tab with variable insertion chips and live expansion preview in `SettingsWindow`.

**Architecture Diagram:**

```mermaid
graph TD
    subgraph "PinyinIme.App (WPF + Win32)"
        KH[KeyboardHookService] --> CO[ImeCoordinator]
        CO -->|Ctrl+Shift+P| SPW[SnippetPaletteWindow + SnippetPaletteViewModel]
        CO --> TI[UnicodeTextInjector: VK_RETURN + VK_LEFT]
        CO --> CW[CandidateWindow + CandidateViewModel]
        CO --> SW[SettingsWindow Tab 3: SnippetsViewModel]
        CO --> TR[TrayIconController]
    end

    subgraph "PinyinIme.Core (Pure net8.0)"
        IS[InputSession: Idle / Pinyin / SnippetCommand]
        PM[PunctuationMapper: IsSlashAsciiContext + LastWasDigit]
        JS[JsonSnippetStore: snippets.json + RAM Snapshot]
        SE[SnippetExpander: Single-Pass Vars + Script + CursorLeftSteps]
        SC[IScriptConverter]
        IS --> PM
        IS --> JS
        IS --> SE
        SE --> SC
    end

    CO --> IS
    SPW --> JS
    SPW --> SE
    SW --> JS
    SW --> SE
```

**Tech Stack:** C# 12, .NET 8 (`net8.0` Core + `net8.0-windows` WPF App), `System.Text.Json`, xUnit, Win32 `SendInput` + `GetForegroundWindow` / `SetForegroundWindow` / `IsWindow`.

## Global Constraints

- `PinyinIme.Core` MUST target pure `net8.0` with zero WPF, WinForms, or Win32 references.
- `dotnet build pinyin.sln -c Release --no-incremental -warnaserror` MUST succeed with `0 Warning(s), 0 Error(s)`.
- All 405 existing tests plus all new Snippets tests MUST pass (`dotnet test tests/PinyinIme.Tests -c Release --no-build`).
- All existing public constructors and signatures (`InputSession`, `InputResult`, `PunctuationMapper.TryMap`, `UnicodeTextInjector.SendText(string)`, `SettingsViewModel`) MUST remain backward-compatible via optional trailing parameters or overloads.
- All WPF UI elements MUST use existing `DynamicResource` brushes (`ImeSurfaceBrush`, `ImeWindowBgBrush`, `ImeSidebarBgBrush`, `ImePopupBackgroundBrush`, `ImeHeaderBackgroundBrush`, `ImeBorderBrush`, `ImeDividerBrush`, `ImeTextBrush`, `ImeSubTextBrush`, `ImeMutedBrush`, `ImeAccentBrush`, `ImeAccentSoftBrush`, `ImeBadgeBgBrush`, `ImeBadgeTextBrush`, `ImeHoverBgBrush`, `ImeShadowColor`) and `StaticResource` fonts (`ImeUiFont`, `ImeHanziFont`).
- Stop any running `PinyinIme.App.exe` before Release builds (`Stop-Process -Name "PinyinIme.App" -Force -ErrorAction SilentlyContinue`).
- Never perform disk I/O or blocking clipboard operations on the keyboard hook hot path while browsing candidates.

---

### Task 1: Core Snippets Model, Atomic JSON Storage (`JsonSnippetStore`) & Template Expander (`SnippetExpander`)

**Files:**
- Create: [SnippetEntry.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/SnippetEntry.cs)
- Create: [ISnippetStore.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Storage/ISnippetStore.cs)
- Create: [JsonSnippetStore.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Storage/JsonSnippetStore.cs)
- Create: [SnippetExpander.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/SnippetExpander.cs)
- Test: [JsonSnippetStoreTests.cs](file:///D:/source/pinyin/tests/PinyinIme.Tests/JsonSnippetStoreTests.cs)
- Test: [SnippetExpanderTests.cs](file:///D:/source/pinyin/tests/PinyinIme.Tests/SnippetExpanderTests.cs)

**Interfaces:**
- Consumes: `ChineseScriptMode`, `IScriptConverter` ([IScriptConverter.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/IScriptConverter.cs))
- Produces:
  - `SnippetEntry(string Id, string Trigger, string Title, string Content, string Category = "Chung", int UseCount = 0, long UpdatedUtc = 0)`
  - `ISnippetStore` (`FilePath`, `RecoveredFromCorruption`, `BackupFilePath`, `GetAll`, `SearchForCommand`, `GetCategories`, `GetById`, `GetByTrigger`, `Upsert`, `Delete`, `RecordUse`, `ImportJson`, `ExportJson`, `ImportCsv`, `ExportCsv`)
  - `JsonSnippetStore(string filePath)` + `JsonSnippetStore.DefaultFilePath` + `JsonSnippetStore.NormalizeTrigger(string? raw)`
  - `ExpandedSnippet(string Text, int CursorLeftSteps)`
  - `SnippetExpander.Expand(...)`, `SnippetExpander.FormatPreview(...)`, `SnippetExpander.BuildSingleLineSnippetPreview(...)`

- [ ] **Step 1: Write failing tests in `tests/PinyinIme.Tests/JsonSnippetStoreTests.cs` and `tests/PinyinIme.Tests/SnippetExpanderTests.cs`**

Create `D:\source\pinyin\tests\PinyinIme.Tests\JsonSnippetStoreTests.cs`:

```csharp
using System.Text;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using Xunit;

namespace PinyinIme.Tests;

public sealed class JsonSnippetStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _filePath;

    public JsonSnippetStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_snippets_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _filePath = Path.Combine(_tempDir, "snippets.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void FirstRun_SeedsSixDefaultSnippetsInReadableUtf8Json_AndDoesNotReseedAfterDeleteAll()
    {
        var store = new JsonSnippetStore(_filePath);

        Assert.False(store.RecoveredFromCorruption);
        var seeded = store.GetAll();
        Assert.Equal(6, seeded.Count);
        Assert.Contains(seeded, s => s.Trigger == "hi");
        Assert.Contains(seeded, s => s.Trigger == "thx");
        Assert.Contains(seeded, s => s.Trigger == "reply");
        Assert.Contains(seeded, s => s.Trigger == "sig");
        Assert.Contains(seeded, s => s.Trigger == "meet");
        Assert.Contains(seeded, s => s.Trigger == "quote");

        var rawJson = File.ReadAllText(_filePath, Encoding.UTF8);
        Assert.Contains("您好，请问有什么可以帮您？", rawJson);
        Assert.Contains("Lời chào lịch sự", rawJson);

        foreach (var item in seeded)
        {
            Assert.True(store.Delete(item.Id));
        }

        Assert.Empty(store.GetAll());

        // Reloading from disk must preserve empty state because seeded=true.
        var reloaded = new JsonSnippetStore(_filePath);
        Assert.Empty(reloaded.GetAll());
    }

    [Fact]
    public void NormalizeTrigger_StripsSlashLowercasesAndFiltersInvalidChars()
    {
        Assert.Equal("my_sig-1", JsonSnippetStore.NormalizeTrigger("  ///My_Sig-1!@# "));
        Assert.Equal(string.Empty, JsonSnippetStore.NormalizeTrigger("///   "));
        Assert.Equal(32, JsonSnippetStore.NormalizeTrigger(new string('a', 40)).Length);
    }

    [Fact]
    public void Upsert_PersistsNormalizesAndPreventsDuplicateTriggerOnDifferentId()
    {
        var store = new JsonSnippetStore(_filePath);

        var created = store.Upsert(new SnippetEntry(
            Id: string.Empty,
            Trigger: "/Addr-01",
            Title: "Địa chỉ kho",
            Content: "Số 10 Nguyễn Trãi\r\nHà Nội",
            Category: "Kho vận"));

        Assert.False(string.IsNullOrWhiteSpace(created.Id));
        Assert.Equal("addr-01", created.Trigger);
        Assert.Equal("Số 10 Nguyễn Trãi\nHà Nội", created.Content);

        var existingHi = store.GetByTrigger("hi")!;
        Assert.Throws<InvalidOperationException>(() =>
            store.Upsert(existingHi with { Trigger = "addr-01" }));

        var reloaded = new JsonSnippetStore(_filePath);
        var fetched = reloaded.GetByTrigger("addr-01");
        Assert.NotNull(fetched);
        Assert.Equal("Địa chỉ kho", fetched!.Title);
        Assert.Equal("Kho vận", fetched.Category);
    }

    [Fact]
    public void SearchForCommand_RanksExactThenPrefixThenSubstring_AndBoostsUseCount()
    {
        var store = new JsonSnippetStore(_filePath);
        var hi = store.GetByTrigger("hi")!;
        var thx = store.GetByTrigger("thx")!;

        store.RecordUse(thx.Id, utcSeconds: 2000);
        store.RecordUse(thx.Id, utcSeconds: 2001);
        store.RecordUse(hi.Id, utcSeconds: 1000);

        var topDefault = store.SearchForCommand(string.Empty);
        Assert.Equal("thx", topDefault[0].Trigger);
        Assert.Equal("hi", topDefault[1].Trigger);

        store.Upsert(new SnippetEntry(string.Empty, "hii", "Chào nhanh", "你好！", "Giao tiếp"));
        var forHi = store.SearchForCommand("hi");
        Assert.Equal("hi", forHi[0].Trigger);
        Assert.Equal("hii", forHi[1].Trigger);

        var byTitle = store.SearchForCommand("báo giá");
        Assert.Contains(byTitle, s => s.Trigger == "quote");
    }

    [Fact]
    public void CorruptJson_BacksUpFileAndRecoversCleanStore()
    {
        File.WriteAllText(_filePath, "{ not valid json !!!", Encoding.UTF8);

        var store = new JsonSnippetStore(_filePath);

        Assert.True(store.RecoveredFromCorruption);
        Assert.NotNull(store.BackupFilePath);
        Assert.True(File.Exists(store.BackupFilePath!));
        Assert.Equal(6, store.GetAll().Count);
    }

    [Fact]
    public void ImportExportJsonAndCsv_RoundTripsMultilineContentAndMergesByTrigger()
    {
        var store = new JsonSnippetStore(_filePath);
        store.Upsert(new SnippetEntry(
            Id: string.Empty,
            Trigger: "multi",
            Title: "Mẫu nhiều dòng",
            Content: "Dòng 1, \"trích dẫn\"\nDòng 2\n{date_cn}",
            Category: "Báo cáo"));

        var exportedJson = store.ExportJson();
        var exportedCsv = store.ExportCsv();

        var secondPath = Path.Combine(_tempDir, "second.json");
        var secondStore = new JsonSnippetStore(secondPath);
        foreach (var item in secondStore.GetAll())
        {
            secondStore.Delete(item.Id);
        }

        var csvImported = secondStore.ImportCsv(exportedCsv);
        Assert.Equal(7, csvImported);
        var fromCsv = secondStore.GetByTrigger("multi");
        Assert.NotNull(fromCsv);
        Assert.Equal("Dòng 1, \"trích dẫn\"\nDòng 2\n{date_cn}", fromCsv!.Content);
        Assert.Equal("Báo cáo", fromCsv.Category);

        var jsonImported = secondStore.ImportJson(exportedJson);
        Assert.Equal(7, jsonImported);
        Assert.Equal(7, secondStore.GetAll().Count);
    }
}
```

Create `D:\source\pinyin\tests\PinyinIme.Tests\SnippetExpanderTests.cs`:

```csharp
using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class SnippetExpanderTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 9, 45, 0, TimeSpan.FromHours(7));

    private sealed class FakeScriptConverter : IScriptConverter
    {
        public string Convert(string text, ChineseScriptMode mode)
        {
            if (mode != ChineseScriptMode.Traditional || string.IsNullOrEmpty(text))
            {
                return text;
            }

            return text
                .Replace("会", "會", StringComparison.Ordinal)
                .Replace("议", "議", StringComparison.Ordinal)
                .Replace("时", "時", StringComparison.Ordinal)
                .Replace("间", "間", StringComparison.Ordinal)
                .Replace("主", "主", StringComparison.Ordinal)
                .Replace("题", "題", StringComparison.Ordinal)
                .Replace("谢谢", "謝謝", StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Expand_SubstitutesAllDateTimeAndClipboardPlaceholdersCaseInsensitively()
    {
        var template = "ISO:{DATE}|VN:{date_vn}|CN:{Date_Cn}|T:{TIME}|C:{clipboard}|U:{unknown}";
        var result = SnippetExpander.Expand(
            template,
            FixedNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => "Hello");

        Assert.Equal("ISO:2026-12-02|VN:02/12/2026|CN:2026年12月2日|T:09:45|C:Hello|U:{unknown}", result.Text);
        Assert.Equal(0, result.CursorLeftSteps);
    }

    [Fact]
    public void Expand_DoesNotRecursivelyExpandTokensInsideClipboard()
    {
        var result = SnippetExpander.Expand(
            "Clip={clipboard};End",
            FixedNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => "{date} and {cursor}");

        Assert.Equal("Clip={date} and {cursor};End", result.Text);
        Assert.Equal(0, result.CursorLeftSteps);
    }

    [Fact]
    public void Expand_ClampsClipboardToMaxLengthAndHandlesThrowingProvider()
    {
        var huge = new string('x', SnippetExpander.MaxClipboardLength + 500);
        var clamped = SnippetExpander.Expand(
            "{clipboard}",
            FixedNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => huge);

        Assert.Equal(SnippetExpander.MaxClipboardLength, clamped.Text.Length);

        var safe = SnippetExpander.Expand(
            "A{clipboard}B",
            FixedNow,
            ChineseScriptMode.Simplified,
            clipboardProvider: () => throw new InvalidOperationException("clipboard locked"));

        Assert.Equal("AB", safe.Text);
    }

    [Fact]
    public void Expand_ComputesExactCursorLeftStepsWithTraditionalScriptMultilineAndEmoji()
    {
        var template = "会议时间：{date_cn} {time}\r\n会议主题：{cursor} — 谢谢😀{cursor}";
        var result = SnippetExpander.Expand(
            template,
            FixedNow,
            ChineseScriptMode.Traditional,
            scriptConverter: new FakeScriptConverter());

        Assert.Equal("會議時間：2026年12月2日 09:45\n會議主題： — 謝謝😀", result.Text);
        // Suffix after first {cursor} is " — 謝謝😀" = 6 text elements (space, em-dash, space, 謝, 謝, 😀).
        Assert.Equal(6, result.CursorLeftSteps);
    }

    [Fact]
    public void FormatPreview_And_BuildSingleLineSnippetPreview_RenderCleanOutput()
    {
        var preview = SnippetExpander.FormatPreview(
            "会议主题：{cursor}！",
            FixedNow,
            ChineseScriptMode.Traditional,
            scriptConverter: new FakeScriptConverter());

        Assert.Equal("會議主題：│！", preview);

        var singleLine = SnippetExpander.BuildSingleLineSnippetPreview("此致\r\n敬礼！\n{cursor}{date_cn}", maxChars: 20);
        Assert.DoesNotContain('\n', singleLine);
        Assert.DoesNotContain("{cursor}", singleLine);
        Assert.Contains("↵", singleLine);
    }
}
```

- [ ] **Step 2: Run tests to verify they fail (Red)**

Run: `dotnet test tests/PinyinIme.Tests --filter "FullyQualifiedName~JsonSnippetStoreTests|FullyQualifiedName~SnippetExpanderTests"`
Expected: Compilation failure (`SnippetEntry`, `JsonSnippetStore`, `SnippetExpander` do not exist yet).

- [ ] **Step 3: Implement `SnippetEntry.cs`, `ISnippetStore.cs`, `JsonSnippetStore.cs`, and `SnippetExpander.cs`**

1. Create `D:\source\pinyin\src\PinyinIme.Core\Models\SnippetEntry.cs`:
   ```csharp
   namespace PinyinIme.Core.Models;

   public sealed record SnippetEntry(
       string Id,
       string Trigger,
       string Title,
       string Content,
       string Category = "Chung",
       int UseCount = 0,
       long UpdatedUtc = 0);
   ```

2. Create `D:\source\pinyin\src\PinyinIme.Core\Storage\ISnippetStore.cs` with the exact interface from Spec §3.2.

3. Create `D:\source\pinyin\src\PinyinIme.Core\Storage\JsonSnippetStore.cs`:
   - `DefaultFilePath`: `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PinyinIme", "snippets.json")`.
   - `JsonSerializerOptions`: `WriteIndented = true`, `PropertyNamingPolicy = JsonNamingPolicy.CamelCase`, `PropertyNameCaseInsensitive = true`, `Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping`.
   - Internal JSON envelope `SnippetFileEnvelope { int Version = 1; bool Seeded = true; List<SnippetEntry> Items = new(); }`.
   - First-run seeding of the 6 starter snippets (`hi`, `thx`, `reply`, `sig`, `meet`, `quote`) when the file does not exist; sets `Seeded = true` and writes atomically.
   - Corruption recovery: catches `JsonException` / null envelope, backs up corrupt file to `{path}.bak.yyyyMMddHHmmss[.n]`, sets `RecoveredFromCorruption = true` & `BackupFilePath`, seeds defaults and saves atomically.
   - Volatile immutable RAM snapshot (`volatile SnippetEntry[] _snapshot`) sorted by `UseCount DESC, UpdatedUtc DESC, Trigger ASC`.
   - `NormalizeTrigger(string? raw)`: trim, strip leading `'/'`, lowercase ASCII, keep `[a-z0-9_-]`, cap at 32 chars.
   - `Upsert(SnippetEntry entry)`: validates trigger (non-empty after normalization), title (trimmed non-empty, max 120 chars), content (normalized `\r\n`/`\r` → `\n`, non-empty), category (trimmed, default `"Chung"`, max 32 chars). Rejects trigger collisions with a different `Id` via `InvalidOperationException`. Writes atomically before swapping `_snapshot`.
   - `Delete(string id)`: removes matching item, saves atomically, swaps `_snapshot`, returns `true` if removed.
   - `RecordUse(string id, long? utcSeconds = null)`: increments `UseCount`, updates `UpdatedUtc`, saves atomically, swaps `_snapshot`.
   - `SearchForCommand(string query, int maxResults = 50)`: Tier 0 exact trigger → Tier 1 trigger prefix → Tier 2 trigger/title/category/content contains, ordered within each tier by `UseCount DESC, UpdatedUtc DESC, Trigger ASC`.
   - `GetAll(string? category = null, string? search = null)` and `GetCategories()`.
   - `ImportJson` (supports both envelope and bare JSON array), `ExportJson`, `ImportCsv` (RFC 4180 multiline-safe parser), `ExportCsv`.

4. Create `D:\source\pinyin\src\PinyinIme.Core\Text\SnippetExpander.cs`:
   - `public readonly record struct ExpandedSnippet(string Text, int CursorLeftSteps);`
   - `Expand(...)`: single-pass token scan with `beforeCursor` and `afterCursor` `StringBuilder`s, lazy cached single call to `clipboardProvider` wrapped in `try/catch` and truncated cleanly without splitting surrogate pairs (`char.IsHighSurrogate`), independent `scriptConverter?.Convert(...)` on `beforeCursor` and `afterCursor`, `CursorLeftSteps = new StringInfo(convertedAfter).LengthInTextElements` when `{cursor}` appeared.
   - `FormatPreview(...)`: same single-pass expansion placing `cursorMarker` (`"│"`) at the first `{cursor}` position.
   - `BuildSingleLineSnippetPreview(string content, int maxChars = 44)`: removes `{cursor}`, normalizes newlines to `" ↵ "`, trims, and truncates safely to `maxChars` with `"…"`.

- [ ] **Step 4: Run tests and Release build to verify (Green)**

Run:
```powershell
dotnet build pinyin.sln -c Release --no-incremental -warnaserror
dotnet test tests/PinyinIme.Tests -c Release --no-build --filter "FullyQualifiedName~JsonSnippetStoreTests|FullyQualifiedName~SnippetExpanderTests"
```
Expected: `0 Warning(s), 0 Error(s)`, all new tests PASS.

- [ ] **Step 5: Commit Task 1**

```powershell
git add src/PinyinIme.Core/Models/SnippetEntry.cs src/PinyinIme.Core/Storage/ISnippetStore.cs src/PinyinIme.Core/Storage/JsonSnippetStore.cs src/PinyinIme.Core/Text/SnippetExpander.cs tests/PinyinIme.Tests/JsonSnippetStoreTests.cs tests/PinyinIme.Tests/SnippetExpanderTests.cs
git commit -m "feat(core): add SnippetEntry, atomic JsonSnippetStore, and SnippetExpander"
```

---

### Task 2: `InputSession` Inline `/` Trigger Mode, `PunctuationMapper.LastWasDigit`, `InputResult.UsedSnippetId` & `CandidateViewModel` Badge

**Files:**
- Modify: [PunctuationMapper.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/PunctuationMapper.cs#L43-L55)
- Modify: [InputResult.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/InputResult.cs#L1-L44)
- Modify: [CandidateEngine.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Engine/CandidateEngine.cs#L30-L85)
- Modify: [InputSession.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Engine/InputSession.cs)
- Modify: [CandidateViewModel.cs](file:///D:/source/pinyin/src/PinyinIme.App/ViewModels/CandidateViewModel.cs#L146-L180)
- Test: [InputSessionSnippetTests.cs](file:///D:/source/pinyin/tests/PinyinIme.Tests/InputSessionSnippetTests.cs)

**Interfaces:**
- Consumes: `ISnippetStore`, `SnippetExpander`, `PunctuationMapper.IsSlashAsciiContext`, `UserSettings.SnippetsInEnglishMode`
- Produces:
  - `PunctuationMapper.LastWasDigit : bool`
  - `InputResult(..., int CursorLeftSteps = 0, string? UsedSnippetId = null)`
  - `CandidateEngine.ScriptConverter` (`internal IScriptConverter`)
  - `InputSession` constructor optional params: `ISnippetStore? snippetStore = null`, `Func<string?>? clipboardTextProvider = null`, `Func<DateTimeOffset>? clock = null`
  - `CandidateViewModel.ModeBadge == "Mẫu"` when `result.CompositionDisplay.StartsWith('/')`

- [ ] **Step 1: Write failing tests in `tests/PinyinIme.Tests/InputSessionSnippetTests.cs`**

Create `D:\source\pinyin\tests\PinyinIme.Tests\InputSessionSnippetTests.cs`:

```csharp
using PinyinIme.Core.Engine;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class InputSessionSnippetTests : IDisposable
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 10, 15, 0, TimeSpan.FromHours(7));

    private readonly string _tempDir;
    private readonly JsonSnippetStore _snippetStore;

    public InputSessionSnippetTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_session_snip_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _snippetStore = new JsonSnippetStore(Path.Combine(_tempDir, "snippets.json"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class EmptyDictionary : IDictionaryRepository
    {
        public IReadOnlyList<DictEntry> QueryByPinyin(string pinyinPlain, int limit = 50) => Array.Empty<DictEntry>();
        public IReadOnlyList<DictEntry> QueryByInitials(string initials, int limit = 50) => Array.Empty<DictEntry>();
        public IReadOnlyList<DictEntry> QueryByMixedTokens(IReadOnlyList<SyllableToken> tokens, int limit = 50) => Array.Empty<DictEntry>();
        public IReadOnlyList<CharReading> GetCharReadings(string pinyinPlain, int limit = 80) => Array.Empty<CharReading>();
        public CharReading? GetBestReadingForChar(string character, string? preferredPinyin = null) => null;
        public void Dispose() { }
    }

    private sealed class EmptyUserLexicon : IUserLexiconStore
    {
        public bool RecoveredFromCorruption => false;
        public string? BackupFilePath => null;
        public IReadOnlyDictionary<string, UserFreqEntry> GetFrequenciesByPinyin(string pinyinPlain) => new Dictionary<string, UserFreqEntry>();
        public void RecordUsage(string phrase, string pinyinPlain, long? utcSeconds = null) { }
        public void ClearHistory() { }
        public IReadOnlyList<CustomWord> GetCustomWordsByPinyin(string pinyinPlain) => Array.Empty<CustomWord>();
        public IReadOnlyList<CustomWord> GetAllCustomWords(string? search = null) => Array.Empty<CustomWord>();
        public long AddCustomWord(CustomWord word) => 0;
        public void UpdateCustomWord(CustomWord word) { }
        public void DeleteCustomWord(long id) { }
        public int ImportCustomWordsCsv(string csvContent) => 0;
        public string ExportCustomWordsCsv() => string.Empty;
        public void Dispose() { }
    }

    private sealed class SimpleTradConverter : IScriptConverter
    {
        public string Convert(string text, ChineseScriptMode mode) =>
            mode == ChineseScriptMode.Traditional
                ? text.Replace("请", "請", StringComparison.Ordinal).Replace("问", "問", StringComparison.Ordinal)
                : text;
    }

    private InputSession CreateSession(
        UserSettings? settings = null,
        InputLanguageMode initialLanguage = InputLanguageMode.Chinese,
        Func<string?>? clipboard = null)
    {
        var engine = new CandidateEngine(new EmptyDictionary(), new EmptyUserLexicon(), new SimpleTradConverter());
        return new InputSession(
            engine,
            new PunctuationMapper(),
            settings ?? new UserSettings(),
            initialLanguage,
            _snippetStore,
            clipboard,
            () => FixedNow);
    }

    private static ImeKeyEvent KeyDown(ImeKey key, char? ch = null, bool shift = false) =>
        new(key, IsKeyDown: true, ShiftPressed: shift, CtrlPressed: false, AltPressed: false, WinPressed: false, CapsLockOn: false, TimestampMs: 100, Character: ch);

    [Fact]
    public void SlashInChineseMode_OpensSnippetPopup_AndFiltersAndExpandsWithCursorSteps()
    {
        var session = CreateSession();

        var r1 = session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        Assert.True(r1.Handled);
        Assert.True(r1.ShowPopup);
        Assert.Equal("/", r1.CompositionDisplay);
        Assert.NotEmpty(r1.PageCandidates);

        session.HandleKey(KeyDown(ImeKey.M, 'm'));
        session.HandleKey(KeyDown(ImeKey.E, 'e'));
        session.HandleKey(KeyDown(ImeKey.E, 'e'));
        var rFiltered = session.HandleKey(KeyDown(ImeKey.T, 't'));
        Assert.Equal("/meet", rFiltered.CompositionDisplay);
        Assert.Equal("meet", rFiltered.PageCandidates[0].PinyinPlain);
        Assert.Equal(MatchKind.Utility, rFiltered.PageCandidates[0].Kind);

        var committed = session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.True(committed.Handled);
        Assert.False(committed.ShowPopup);
        Assert.Equal("会议时间：2026年12月2日 10:15\n会议主题：", committed.CommitText);
        Assert.Equal(0, committed.CursorLeftSteps);
        Assert.Null(committed.LearnedItems);
        Assert.Equal(_snippetStore.GetByTrigger("meet")!.Id, committed.UsedSnippetId);
    }

    [Fact]
    public void SnippetWithSuffixAfterCursor_ReturnsCursorLeftStepsAndTraditionalScript()
    {
        _snippetStore.Upsert(new SnippetEntry(string.Empty, "ask", "Hỏi", "请问{cursor}吗？", "Chung"));
        var settings = new UserSettings { ScriptMode = ChineseScriptMode.Traditional };
        var session = CreateSession(settings);

        session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        session.HandleKey(KeyDown(ImeKey.A, 'a'));
        session.HandleKey(KeyDown(ImeKey.S, 's'));
        session.HandleKey(KeyDown(ImeKey.K, 'k'));
        var committed = session.HandleKey(KeyDown(ImeKey.Space, ' '));

        Assert.Equal("請問吗？", committed.CommitText);
        Assert.Equal(2, committed.CursorLeftSteps);
    }

    [Fact]
    public void SlashEscapes_DoubleSlashCommitsTwoSlashes_SpaceCommitsSlashSpace_EnterCommitsRaw()
    {
        var session = CreateSession();

        session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        var dbl = session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        Assert.True(dbl.Handled);
        Assert.False(dbl.ShowPopup);
        Assert.Equal("//", dbl.CommitText);

        session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        var sp = session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.Equal("/ ", sp.CommitText);

        session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        session.HandleKey(KeyDown(ImeKey.X, 'x'));
        var enter = session.HandleKey(KeyDown(ImeKey.Enter));
        Assert.Equal("/x", enter.CommitText);
        Assert.Null(enter.UsedSnippetId);
    }

    [Fact]
    public void SlashAfterDigitOrUrl_PassesThroughWithoutEnteringSnippetMode()
    {
        var session = CreateSession();

        // Date typing: 02/12
        var d0 = session.HandleKey(KeyDown(ImeKey.D0, '0'));
        Assert.False(d0.Handled);
        var d2 = session.HandleKey(KeyDown(ImeKey.D2, '2'));
        Assert.False(d2.Handled);
        var slashAfterDigit = session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        Assert.False(slashAfterDigit.Handled);
        Assert.False(slashAfterDigit.ShowPopup);

        // Reset via Space, then Windows drive path D:/
        session.HandleKey(KeyDown(ImeKey.Space, ' '));
        session.HandleKey(KeyDown(ImeKey.D, 'D', shift: true));
        session.HandleKey(KeyDown(ImeKey.Semicolon, ':', shift: true));
        var slashAfterDrive = session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        Assert.False(slashAfterDrive.Handled);
        Assert.False(slashAfterDrive.ShowPopup);
    }

    [Fact]
    public void SlashInEnglishMode_RespectsSnippetsInEnglishModeSetting()
    {
        var disabled = CreateSession(new UserSettings { SnippetsInEnglishMode = false }, InputLanguageMode.English);
        var rDisabled = disabled.HandleKey(KeyDown(ImeKey.Slash, '/'));
        Assert.False(rDisabled.Handled);
        Assert.False(rDisabled.ShowPopup);

        var enabled = CreateSession(new UserSettings { SnippetsInEnglishMode = true }, InputLanguageMode.English);
        var rEnabled = enabled.HandleKey(KeyDown(ImeKey.Slash, '/'));
        Assert.True(rEnabled.Handled);
        Assert.True(rEnabled.ShowPopup);
        Assert.Equal("/", rEnabled.CompositionDisplay);

        enabled.HandleKey(KeyDown(ImeKey.H, 'h'));
        enabled.HandleKey(KeyDown(ImeKey.I, 'i'));
        var commit = enabled.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.Equal("您好，请问有什么可以帮您？", commit.CommitText);
    }

    [Fact]
    public void SnippetCommand_SupportsHyphenUnderscoreDigitSelectionAndBackspaceCancel()
    {
        _snippetStore.Upsert(new SnippetEntry(string.Empty, "my-sig_1", "Chữ ký phụ", "Signed!", "Chung"));
        var session = CreateSession();

        session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        session.HandleKey(KeyDown(ImeKey.M, 'm'));
        session.HandleKey(KeyDown(ImeKey.Y, 'y'));
        session.HandleKey(KeyDown(ImeKey.Minus, '-'));
        session.HandleKey(KeyDown(ImeKey.S, 's'));
        session.HandleKey(KeyDown(ImeKey.I, 'i'));
        session.HandleKey(KeyDown(ImeKey.G, 'g'));
        var filtered = session.HandleKey(KeyDown(ImeKey.Minus, '_', shift: true));
        Assert.Equal("/my-sig_", filtered.CompositionDisplay);
        Assert.Single(filtered.PageCandidates);

        var commitDigit1 = session.HandleKey(KeyDown(ImeKey.D1, '1'));
        Assert.Equal("Signed!", commitDigit1.CommitText);

        // Backspace on empty query cancels cleanly
        session.HandleKey(KeyDown(ImeKey.Slash, '/'));
        var canceled = session.HandleKey(KeyDown(ImeKey.Backspace));
        Assert.True(canceled.Handled);
        Assert.False(canceled.ShowPopup);
        Assert.False(session.IsComposing);
    }
}
```

- [ ] **Step 2: Run tests to verify failure (Red)**

Run: `dotnet test tests/PinyinIme.Tests --filter "FullyQualifiedName~InputSessionSnippetTests"`
Expected: Compilation failure (`InputSession` constructor does not accept `ISnippetStore`, `UsedSnippetId` does not exist).

- [ ] **Step 3: Implement minimal changes in `PunctuationMapper.cs`, `InputResult.cs`, `CandidateEngine.cs`, `InputSession.cs`, and `CandidateViewModel.cs`**

1. In `src/PinyinIme.Core/Text/PunctuationMapper.cs`:
   - Add `public bool LastWasDigit => _lastWasDigit;` right after `IsSlashAsciiContext`.

2. In `src/PinyinIme.Core/Models/InputResult.cs`:
   - Add optional trailing parameter `string? UsedSnippetId = null` after `int CursorLeftSteps = 0` and pass `UsedSnippetId: null` in `PassThrough`.

3. In `src/PinyinIme.Core/Engine/CandidateEngine.cs`:
   - Expose `internal IScriptConverter ScriptConverter => _scriptConverter;`.

4. In `src/PinyinIme.Core/Engine/InputSession.cs`:
   - Add `private enum CompositionKind { None, Pinyin, SnippetCommand }`.
   - Store `_snippetStore`, `_clipboardTextProvider`, `_clock`, `_compositionKind`, `_snippetQuery` (max 32 chars).
   - Update `IsComposing => _compositionKind != CompositionKind.None;` (set `_compositionKind = CompositionKind.Pinyin` whenever Pinyin starts and `CompositionKind.None` in `ClearCompositionState()`).
   - In `HandleKey`:
     - In English mode: if `_compositionKind == CompositionKind.SnippetCommand`, dispatch to `HandleSnippetComposingKey(keyEvent)`. If idle and `_settings.SnippetsInEnglishMode && CanTriggerSnippetMode(keyEvent)`, enter `SnippetCommand`! Otherwise pass through and record ASCII context via `_punctuationMapper.NotifyDigitOrAsciiChar(...)` (notice: recording passed-through ASCII characters in English mode ensures URLs/digits like `https://` or `02/12` ALSO bypass `/` when `SnippetsInEnglishMode == true`!).
     - In Chinese mode: if `_compositionKind == CompositionKind.SnippetCommand`, dispatch to `HandleSnippetComposingKey(keyEvent)`. In `HandleChineseIdleKey`, check `CanTriggerSnippetMode(keyEvent)` before `ResolveCharacter` punctuation mapping.
   - Implement `HandleSnippetComposingKey`, `RecomputeSnippetCandidates`, `SelectSnippetOnPage`, and `CommitSnippetCandidate` per Spec §3.4.
   - Update `SelectCandidateOnPage`, `ToggleScriptMode`, `ToggleLanguageModeInternal`, `UpdateSettings`, `BuildComposingResult`, and `BuildIdleResult` to handle `CompositionKind.SnippetCommand` cleanly and propagate `CursorLeftSteps` and `UsedSnippetId`.

5. In `src/PinyinIme.App/ViewModels/CandidateViewModel.cs`:
   - In `UpdateFromResult`:
     ```csharp
     ModeBadge = CompositionDisplay.StartsWith('/')
         ? "Mẫu"
         : (isLearning ? "Học" : "Gọn");
     ```

- [ ] **Step 4: Build & run full test suite (Green)**

Run:
```powershell
dotnet build pinyin.sln -c Release --no-incremental -warnaserror
dotnet test tests/PinyinIme.Tests -c Release --no-build --verbosity minimal
```
Expected: `0 Warning(s), 0 Error(s)`, all 405 existing + all Task 1 & Task 2 tests PASS.

- [ ] **Step 5: Commit Task 2**

```powershell
git add src/PinyinIme.Core/Text/PunctuationMapper.cs src/PinyinIme.Core/Models/InputResult.cs src/PinyinIme.Core/Engine/CandidateEngine.cs src/PinyinIme.Core/Engine/InputSession.cs src/PinyinIme.App/ViewModels/CandidateViewModel.cs tests/PinyinIme.Tests/InputSessionSnippetTests.cs
git commit -m "feat(core): add inline / snippet command mode in InputSession"
```

---

### Task 3: Quick Snippet Palette (`SnippetPaletteWindow`, `Ctrl+Shift+P`), `Win32Native` Helpers & `ImeCoordinator` / `TrayIconController` Wiring

**Files:**
- Modify: [Win32Native.cs](file:///D:/source/pinyin/src/PinyinIme.App/Native/Win32Native.cs#L240-L266)
- Create: [SnippetPaletteViewModel.cs](file:///D:/source/pinyin/src/PinyinIme.App/ViewModels/SnippetPaletteViewModel.cs)
- Create: [SnippetPaletteWindow.xaml](file:///D:/source/pinyin/src/PinyinIme.App/Views/SnippetPaletteWindow.xaml)
- Create: [SnippetPaletteWindow.xaml.cs](file:///D:/source/pinyin/src/PinyinIme.App/Views/SnippetPaletteWindow.xaml.cs)
- Modify: [TrayIconController.cs](file:///D:/source/pinyin/src/PinyinIme.App/Views/TrayIconController.cs)
- Modify: [ImeCoordinator.cs](file:///D:/source/pinyin/src/PinyinIme.App/Services/ImeCoordinator.cs)

**Interfaces:**
- Consumes: `ISnippetStore`, `JsonSnippetStore`, `SnippetExpander`, `UnicodeTextInjector.SendText(string, int)`, `InputSession` with snippet constructor params
- Produces:
  - `Win32Native.GetForegroundWindow()`, `Win32Native.SetForegroundWindow(IntPtr)`, `Win32Native.IsWindow(IntPtr)`
  - `SnippetPaletteViewModel` & `SnippetPaletteWindow` (`SnippetCommitted` event carrying `(SnippetEntry Entry, ExpandedSnippet Expanded)`)
  - `TrayIconController.OpenSnippetPaletteRequested` event
  - `ImeCoordinator.ToggleSnippetPaletteWindow()`, `ImeCoordinator.SnippetStore` wired to `InputSession` and `SettingsViewModel` (Task 4)

- [ ] **Step 1: Add Win32 foreground window helpers to `Win32Native.cs`**

In `src/PinyinIme.App/Native/Win32Native.cs`, add:
```csharp
[DllImport("user32.dll")]
public static extern IntPtr GetForegroundWindow();

[DllImport("user32.dll")]
[return: MarshalAs(UnmanagedType.Bool)]
public static extern bool SetForegroundWindow(IntPtr hWnd);

[DllImport("user32.dll")]
[return: MarshalAs(UnmanagedType.Bool)]
public static extern bool IsWindow(IntPtr hWnd);
```

- [ ] **Step 2: Create `SnippetPaletteViewModel.cs`, `SnippetPaletteWindow.xaml`, and `SnippetPaletteWindow.xaml.cs`**

1. `SnippetPaletteViewModel` (`src/PinyinIme.App/ViewModels/SnippetPaletteViewModel.cs`):
   - Properties: `SearchQuery`, `SelectedCategory` (default `"Tất cả"`), `Categories` (`ObservableCollection<string>`), `Items` (`ObservableCollection<SnippetPaletteItem>`), `SelectedItem`, `LivePreviewText`, `StatusHint`.
   - `SnippetPaletteItem`: wraps `SnippetEntry` with `TriggerDisplay` (`"/" + Trigger`), `Title`, `Category`, `SingleLinePreview` (via `SnippetExpander.BuildSingleLineSnippetPreview`).
   - `Refresh(ChineseScriptMode scriptMode)`: reloads categories and filtered results from `_snippetStore`, selects first result, updates `LivePreviewText` via `SnippetExpander.FormatPreview(...)`.
   - `MoveSelection(int delta)`: moves `SelectedItem` up/down with wrap-around.
   - `CommitSelected()`: expands `SelectedItem.Entry` via `SnippetExpander.Expand(...)` and raises `SnippetCommitted?.Invoke(entry, expanded)`.
   - `SelectCategoryCommand`: updates `SelectedCategory` and re-filters.

2. `SnippetPaletteWindow.xaml` + `.xaml.cs`:
   - `WindowStyle="None"`, `AllowsTransparency="True"`, `Background="Transparent"`, `Topmost="True"`, `ShowInTaskbar="False"`, `Width="580"`, `SizeToContent="Height"`, `MaxHeight="520"`, centered on active monitor work area.
   - Styled exclusively with existing `DynamicResource` brushes (`ImePopupBackgroundBrush`, `ImeHeaderBackgroundBrush`, `ImeSurfaceBrush`, `ImeBorderBrush`, `ImeDividerBrush`, `ImeTextBrush`, `ImeSubTextBrush`, `ImeMutedBrush`, `ImeAccentBrush`, `ImeAccentSoftBrush`, `ImeHoverBgBrush`, `ImeBadgeBgBrush`, `ImeBadgeTextBrush`, `ImeShadowColor`).
   - Top search bar (`SearchBox`) with placeholder text and `Esc đóng · Enter chèn` badge; horizontal category chip strip (`ItemsControl` with `WrapPanel`); scrollable `ListBox` of snippet rows (`MaxHeight="230"`); bottom live preview card (`MinHeight="56"`, `MaxHeight="110"`, `ImeHanziFont`, shows expanded text + `│` cursor marker); subtle footer bar (`"↑↓ chọn · Enter chèn · Click đúp chèn ngay"` + button `Chèn ngay`).
   - Code-behind handles `PreviewKeyDown` (`Escape` → Hide, `Down` → `MoveSelection(+1)`, `Up` → `MoveSelection(-1)`, `Enter` → `CommitSelected`), `Deactivated` → Hide, `Closing` → cancel & hide unless `AllowClose == true`, and `OpenAndFocus(ChineseScriptMode)` → refreshes items, centers near active monitor, shows, activates, and focuses `SearchBox`.

- [ ] **Step 3: Wire `TrayIconController.cs` and `ImeCoordinator.cs`**

1. In `src/PinyinIme.App/Views/TrayIconController.cs`:
   - Add `_snippetPaletteItem = new ToolStripMenuItem("📋 Kho đoạn mẫu nhanh (Ctrl+Shift+P)");` right after `_voiceItem`, wire to `OpenSnippetPaletteRequested`.

2. In `src/PinyinIme.App/Services/ImeCoordinator.cs`:
   - Add fields: `JsonSnippetStore? _snippetStore`, `SnippetPaletteWindow? _snippetPaletteWindow`, `IntPtr _snippetPaletteHwnd`, `IntPtr _paletteTargetHwnd`.
   - In `Initialize()`:
     - Create `_snippetStore = new JsonSnippetStore(JsonSnippetStore.DefaultFilePath)`. If `_snippetStore.RecoveredFromCorruption`, show Tray balloon notification.
     - Pass `_snippetStore`, `GetClipboardTextSafe`, and `() => DateTimeOffset.Now` into `InputSession`.
     - Wire `_trayIcon.OpenSnippetPaletteRequested += ToggleSnippetPaletteWindow`.
   - Implement `GetClipboardTextSafe()`: checks `_dispatcher.CheckAccess()` (or safely reads clipboard on STA inside `try/catch`, returning `string.Empty` if non-STA or clipboard busy).
   - Update `CommitTextToTarget(string text, int cursorLeftSteps = 0)` to call `_textInjector.SendText(text, cursorLeftSteps)`. Pass `result.CursorLeftSteps` in both `OnKeyIntercepted` and `ApplyResultFromUi`.
   - Handle `result.UsedSnippetId` off the hook thread (`_ = Task.Run(() => RecordSnippetUseSafe(usedId))`).
   - In `OnKeyIntercepted`:
     - Handle `Ctrl+Shift+P` (`KeyDown`, `!AltPressed`, `!WinPressed`, `Key == ImeKey.P`) → `_dispatcher.BeginInvoke(ToggleSnippetPaletteWindow); return true;`.
     - If `_snippetPaletteHwnd != IntPtr.Zero && _snippetPaletteWindow?.IsVisible == true && Win32Native.GetForegroundWindow() == _snippetPaletteHwnd` → return `false` immediately so keys go cleanly to `SnippetPaletteWindow`'s search box without IME hijacking!
   - Implement `ToggleSnippetPaletteWindow()`:
     - Captures `_paletteTargetHwnd = Win32Native.GetForegroundWindow()` (when not equal to `_snippetPaletteHwnd`), cancels any active composition in `_inputSession`, lazily instantiates `SnippetPaletteWindow`, subscribes `SnippetCommitted` → hides palette, restores focus via `SetForegroundWindow(_paletteTargetHwnd)` (if `IsWindow(_paletteTargetHwnd)`), awaits 45ms, calls `CommitTextToTarget(expanded.Text, expanded.CursorLeftSteps)`, and records usage via `RecordSnippetUseSafe(entry.Id)`.
   - Clean up `_snippetPaletteWindow` in `Dispose()`.

- [ ] **Step 4: Build & test Release configuration**

Run:
```powershell
Stop-Process -Name "PinyinIme.App" -Force -ErrorAction SilentlyContinue
dotnet build pinyin.sln -c Release --no-incremental -warnaserror
dotnet test tests/PinyinIme.Tests -c Release --no-build --verbosity minimal
```
Expected: `0 Warning(s), 0 Error(s)`, all tests PASS.

- [ ] **Step 5: Commit Task 3**

```powershell
git add src/PinyinIme.App/Native/Win32Native.cs src/PinyinIme.App/ViewModels/SnippetPaletteViewModel.cs src/PinyinIme.App/Views/SnippetPaletteWindow.xaml src/PinyinIme.App/Views/SnippetPaletteWindow.xaml.cs src/PinyinIme.App/Views/TrayIconController.cs src/PinyinIme.App/Services/ImeCoordinator.cs
git commit -m "feat(app): add Ctrl+Shift+P SnippetPaletteWindow and wire Snippets in ImeCoordinator"
```

---

### Task 4: Dedicated `Đoạn mẫu` Management Tab in `SettingsWindow`, `SnippetsViewModel` & Tab 0 / Tab 4 Updates

**Files:**
- Create: [SnippetsViewModel.cs](file:///D:/source/pinyin/src/PinyinIme.App/ViewModels/SnippetsViewModel.cs)
- Modify: [SettingsViewModel.cs](file:///D:/source/pinyin/src/PinyinIme.App/ViewModels/SettingsViewModel.cs)
- Modify: [SettingsWindow.xaml](file:///D:/source/pinyin/src/PinyinIme.App/Views/SettingsWindow.xaml)
- Modify: [SettingsWindow.xaml.cs](file:///D:/source/pinyin/src/PinyinIme.App/Views/SettingsWindow.xaml.cs)
- Modify: [ImeCoordinator.cs](file:///D:/source/pinyin/src/PinyinIme.App/Services/ImeCoordinator.cs) (pass `_snippetStore`, `_scriptConverter`, wire `OpenSnippetPaletteRequested` & `SnippetsChanged`)

**Interfaces:**
- Consumes: `ISnippetStore`, `SnippetExpander`, `IScriptConverter`, `UserSettings.SnippetsInEnglishMode`
- Produces:
  - `SnippetsViewModel` (CRUD, category filter, live preview, variable insertion helper, JSON/CSV Import & Export, Open `snippets.json`)
  - `SettingsViewModel`: 5 tabs (`0..4`: `IsGeneralTab`, `IsAppearanceTab`, `IsCustomDictTab`, `IsSnippetsTab`, `IsSandboxTab`), `Snippets` property, `SnippetsInEnglishMode` property, `OpenSnippetPaletteCommand` + `OpenSnippetPaletteRequested` event

- [ ] **Step 1: Create `SnippetsViewModel.cs`**

Create `D:\source\pinyin\src\PinyinIme.App\ViewModels\SnippetsViewModel.cs`:
- Constructor: `SnippetsViewModel(ISnippetStore snippetStore, IScriptConverter scriptConverter, Func<ChineseScriptMode> getScriptMode)`.
- Collections: `ObservableCollection<SnippetEntry> Snippets`, `ObservableCollection<string> FilterCategories` (`"Tất cả"` + categories), `ObservableCollection<string> EditableCategories`.
- Form properties: `SelectedSnippet`, `SearchQuery`, `SelectedFilterCategory`, `EditTrigger`, `EditTitle`, `EditCategory`, `EditContent`, `LivePreviewText`, `StatusMessage`.
- Updating `EditContent` or calling `RefreshPreview()` recalculates `LivePreviewText` via `SnippetExpander.FormatPreview(EditContent, DateTimeOffset.Now, _getScriptMode(), _scriptConverter)`.
- Commands: `SaveCommand`, `DeleteSelectedCommand`, `NewSnippetCommand`, `ImportCommand` (dialog filter supporting both `*.json` and `*.csv`), `ExportCommand` (save dialog supporting `*.json` and `*.csv`), `OpenJsonFileCommand` (opens `_snippetStore.FilePath` via `Process.Start(new ProcessStartInfo { FileName = ..., UseShellExecute = true })`).
- Raises `event Action? SnippetsChanged;` on add/update/delete/import.

- [ ] **Step 2: Update `SettingsViewModel.cs` and `ImeCoordinator.cs`**

1. In `src/PinyinIme.App/ViewModels/SettingsViewModel.cs`:
   - Extend constructor with optional parameters `ISnippetStore? snippetStore = null`, `IScriptConverter? scriptConverter = null` (keeps backward compatibility).
   - Instantiate `Snippets = snippetStore is not null ? new SnippetsViewModel(snippetStore, scriptConverter ?? new ScriptConverter(), () => _settings.ScriptMode) : null`.
   - Expand `SelectedTabIndex` clamp from `0..3` to `0..4`:
     - `0`: `IsGeneralTab`
     - `1`: `IsAppearanceTab`
     - `2`: `IsCustomDictTab`
     - `3`: `IsSnippetsTab`
     - `4`: `IsSandboxTab`
   - Add `SnippetsInEnglishMode` bound to `_settings.SnippetsInEnglishMode` (also synced in `SyncFromState`).
   - Add `OpenSnippetPaletteCommand` & `OpenSnippetPaletteRequested` event.
   - Refresh `Snippets?.RefreshPreview()` when `IsSimplified` / `IsTraditional` or `SyncFromState` updates `ScriptMode`.

2. In `src/PinyinIme.App/Services/ImeCoordinator.cs`:
   - Pass `_snippetStore, _scriptConverter` to `new SettingsViewModel(...)`.
   - Wire `_settingsViewModel.OpenSnippetPaletteRequested += ToggleSnippetPaletteWindow`.
   - Wire `_settingsViewModel.Snippets.SnippetsChanged` to refresh active composition if composing in `SnippetCommand`.
   - When `RecordSnippetUseSafe` finishes, marshal `ReloadSnippets()` to UI dispatcher if `_settingsViewModel?.Snippets` is initialized.

- [ ] **Step 3: Update `SettingsWindow.xaml` and `SettingsWindow.xaml.cs`**

1. In `src/PinyinIme.App/Views/SettingsWindow.xaml`:
   - Sidebar navigation: insert `RadioButton Content="Đoạn mẫu (Snippets)"` (`IsChecked="{Binding IsSnippetsTab, Mode=OneWay}"`, `CommandParameter="3"`), and update `Thử gõ & Trợ giúp` `CommandParameter` to `"4"`.
   - Tab 0 (`Chung & Phím tắt`):
     - Under `Hành vi gõ & Phím tắt`, add checkbox `Bật gõ tắt đoạn mẫu (/...) ngay cả khi ở chế độ Tiếng Anh` (`IsChecked="{Binding SnippetsInEnglishMode}"`).
     - Under `Nâng cao`, add row for **Kho đoạn văn bản mẫu nhanh (Snippets)** with button `📋 Mở bảng mẫu (Ctrl+Shift+P)` (`Command="{Binding OpenSnippetPaletteCommand}"`).
   - Add **Tab 3 (`Đoạn mẫu`)**:
     - Outer `<Grid Visibility="{Binding IsSnippetsTab, Converter={StaticResource BoolToVisibility}}">` wrapping inner `<Grid DataContext="{Binding Snippets}" Margin="24,20">` (strictly separating `Visibility` DataContext from `Snippets` DataContext!).
     - Row 0: Heading + subtitle.
     - Row 1: Toolbar (SearchBox with placeholder, Category filter `ComboBox`, buttons `Nhập`, `Xuất`, `Mở JSON`).
     - Row 2: Two-column Grid (`Width="0.95*"`, `Width="14"`, `Width="1.25*"`):
       - Left column: bordered `ListBox` displaying each snippet card (`/trigger` accent pill, `Category` muted pill, `Title`, single-line content preview) + empty-state prompt.
       - Right column: Editor card containing `Mã tắt *` (with `/` visual prefix), editable `Nhóm` `ComboBox`, `Tiêu đề *`, multi-line `SnippetContentBox` (`AcceptsReturn="True"`, `TextWrapping="Wrap"`, `Height="96"`), variable chip buttons (`{date}`, `{date_vn}`, `{date_cn}`, `{time}`, `{clipboard}`, `{cursor}` wired to click handler inserting at `CaretIndex`), live preview card (`Xem trước kết quả bung`), and action bar (`Lưu mẫu`, `Tạo mới`, `Xóa mẫu`).
     - Row 3: Status message line.
   - Tab 4 (`Thử gõ & Trợ giúp`): add `/mã-tắt` and `Ctrl + Shift + P` rows to the shortcut cheat-sheet Grid.

2. In `src/PinyinIme.App/Views/SettingsWindow.xaml.cs`:
   - Add `OnInsertVariableChipClick(object sender, RoutedEventArgs e)` that reads `(string)btn.Tag` (e.g. `"{cursor}"`), inserts it at `SnippetContentBox.CaretIndex` (replacing selection if any), moves `CaretIndex` right after the inserted token, and focuses `SnippetContentBox`.

- [ ] **Step 4: Full Release Verification & Runtime Smoke Test**

Run:
```powershell
Stop-Process -Name "PinyinIme.App" -Force -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 500
dotnet build pinyin.sln -c Release --no-incremental -warnaserror
dotnet test tests/PinyinIme.Tests -c Release --no-build --verbosity minimal
```
Expected: `0 Warning(s), 0 Error(s)`, all 405 existing + all new Snippets tests PASS.

Launch `D:\source\pinyin\src\PinyinIme.App\bin\Release\net8.0-windows\PinyinIme.App.exe`, wait 3 seconds, verify `HasExited == false` and `%APPDATA%\PinyinIme\snippets.json` exists and is valid UTF-8 JSON.

- [ ] **Step 5: Commit Task 4**

```powershell
git add src/PinyinIme.App/ViewModels/SnippetsViewModel.cs src/PinyinIme.App/ViewModels/SettingsViewModel.cs src/PinyinIme.App/Views/SettingsWindow.xaml src/PinyinIme.App/Views/SettingsWindow.xaml.cs src/PinyinIme.App/Services/ImeCoordinator.cs
git commit -m "feat(ui): add dedicated Snippets tab with variable chips and live preview in SettingsWindow"
```

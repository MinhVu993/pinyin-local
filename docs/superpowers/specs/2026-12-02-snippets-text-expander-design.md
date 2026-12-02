# Snippets / Text Expander Design Spec

**Date:** 2026-12-02  
**Project:** Pinyin Việt IME (`D:\source\pinyin`)  
**Base Commit:** `eae8fe4` (includes Smart Punctuation+, Multiline/Cursor `UnicodeTextInjector`, `SmartFormatter`)  
**Scope:** Standalone offline **Kho đoạn văn bản mẫu (Snippets / Text Expander)** featuring JSON storage (`snippets.json`), single-pass dynamic variable expansion with Simplified/Traditional conversion, `/` inline trigger in `InputSession`, `Ctrl+Shift+P` Quick Snippet Palette (`SnippetPaletteWindow`), and a dedicated `Đoạn mẫu` management tab in `SettingsWindow`.

---

## 1. Goals & Constraints

1. **Zero regression on existing features:** All 405 existing unit tests continue passing. `PinyinIme.Core` remains pure `net8.0` with zero WPF, WinForms, or Win32 dependencies.
2. **Transparent, human-editable JSON storage:** Persist snippets in `%APPDATA%\PinyinIme\snippets.json` (UTF-8 indented JSON with unescaped CJK/Vietnamese text), using atomic temp-file swap writes and automatic backup/recovery on corruption (matching `SettingsStore`).
3. **Dual insertion workflows:**
   - **Inline `/` command** in `InputSession` (works across Quanpin and all Shuangpin schemes; active in Chinese mode and optionally in English mode via `UserSettings.SnippetsInEnglishMode`; automatically bypassed inside URLs, Windows paths, email addresses, and immediately after digits such as `02/12/2026` or `3/4`).
   - **Quick Snippet Palette (`Ctrl+Shift+P` / System Tray):** Searchable, skin-synced floating command palette that remembers the previous foreground window, filters by trigger/title/category/content, restores target window focus, and injects the expanded snippet with multiline breaks and cursor placement.
4. **Rich template expansion:** Support `{date}`, `{date_vn}`, `{date_cn}`, `{time}`, `{clipboard}`, and `{cursor}` in a single non-recursive pass, with automatic Simplified ↔ Traditional conversion following the active `ChineseScriptMode`.
5. **Zero disk I/O on the keyboard hook thread:** Hot-path reads use a volatile immutable RAM snapshot; usage count (`UseCount`) updates are dispatched off the hook thread.
6. **Build quality bar:** `dotnet build pinyin.sln -c Release --no-incremental -warnaserror` produces `0 Warning(s), 0 Error(s)`.

---

## 2. Architecture Overview

```mermaid
graph TD
    subgraph "PinyinIme.App (WPF + Win32)"
        KH[KeyboardHookService] --> CO[ImeCoordinator]
        CO -->|Ctrl+Shift+P| SPW[SnippetPaletteWindow]
        CO --> TI[UnicodeTextInjector + VK_RETURN / VK_LEFT]
        CO --> CW[CandidateWindow]
        CO --> SW[SettingsWindow: Dedicated Snippets Tab]
        CO --> TR[TrayIconController]
    end

    subgraph "PinyinIme.Core (Pure net8.0)"
        IS[InputSession: Idle / Pinyin / SnippetCommand]
        PM[PunctuationMapper: IsSlashAsciiContext + LastWasDigit]
        JS[JsonSnippetStore: %APPDATA%/PinyinIme/snippets.json]
        SE[SnippetExpander: Single-pass Vars + Script + CursorLeftSteps]
        SC[IScriptConverter: OpenCC S2T / T2S]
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

---

## 3. Component Specifications

### 3.1 Data Model (`PinyinIme.Core/Models/SnippetEntry.cs`)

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

- **Id:** 32-char lowercase hex GUID (`Guid.NewGuid().ToString("N")`). Generated automatically if empty when adding.
- **Trigger normalization (`JsonSnippetStore.NormalizeTrigger(string? raw)`):**
  - Trim whitespace, lowercase (`ToLowerInvariant`), strip leading `'/'` characters, retain only ASCII `[a-z0-9_-]`, truncate/reject if length is `0` or `> 32`.
  - Unique case-insensitively across the store.
- **Category normalization:** Trim whitespace; default to `"Chung"` when empty; clamp to max 32 chars.
- **Title normalization:** Trim whitespace; required (`1..120` chars).
- **Content normalization:** Required (non-empty); normalize `\r\n` and `\r` to `\n`.

### 3.2 JSON Storage (`ISnippetStore` & `JsonSnippetStore`)

**Files:**
- `src/PinyinIme.Core/Storage/ISnippetStore.cs`
- `src/PinyinIme.Core/Storage/JsonSnippetStore.cs`

**Interface:**
```csharp
public interface ISnippetStore
{
    string FilePath { get; }
    bool RecoveredFromCorruption { get; }
    string? BackupFilePath { get; }

    IReadOnlyList<SnippetEntry> GetAll(string? category = null, string? search = null);
    IReadOnlyList<SnippetEntry> SearchForCommand(string query, int maxResults = 50);
    IReadOnlyList<string> GetCategories();
    SnippetEntry? GetById(string id);
    SnippetEntry? GetByTrigger(string trigger);

    SnippetEntry Upsert(SnippetEntry entry);
    bool Delete(string id);
    void RecordUse(string id, long? utcSeconds = null);

    int ImportJson(string jsonContent);
    string ExportJson();
    int ImportCsv(string csvContent);
    string ExportCsv();
}
```

**JSON File Schema (`%APPDATA%\PinyinIme\snippets.json`):**
```json
{
  "version": 1,
  "seeded": true,
  "items": [
    {
      "id": "a1b2c3d4e5f6...",
      "trigger": "hi",
      "title": "Lời chào lịch sự",
      "content": "您好，请问有什么可以帮您？",
      "category": "Giao tiếp",
      "useCount": 0,
      "updatedUtc": 1796178000
    }
  ]
}
```
- Serialized with `WriteIndented = true`, `PropertyNamingPolicy = JsonNamingPolicy.CamelCase`, `Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping` (so Hanzi and Vietnamese characters are written directly in readable UTF-8).
- **First-run one-time seeding:** When `snippets.json` does not exist yet, initialize with `"seeded": true` and **6 starter snippets**:
  1. `hi` (`Giao tiếp`) — `Lời chào lịch sự` — `您好，请问有什么可以帮您？`
  2. `thx` (`Giao tiếp`) — `Cảm ơn đối tác` — `非常感谢您的支持与配合！`
  3. `reply` (`Công việc`) — `Xác nhận đã nhận` — `收到，谢谢！我核对后会尽快回复您。`
  4. `sig` (`Công việc`) — `Chữ ký cuối thư` — `此致\n敬礼！\n{date_cn}`
  5. `meet` (`Công việc`) — `Mẫu lịch họp` — `会议时间：{date_cn} {time}\n会议主题：{cursor}`
  6. `quote` (`Kinh doanh`) — `Hỏi báo giá & giao hàng` — `您好，请问这款产品目前的报价和交期是多少？{cursor}`
- If `"seeded": true` is present in an existing file with `"items": []`, never re-seed.
- **Corruption recovery:** On `JsonException` or unreadable root object, move corrupt file to `snippets.json.bak.YYYYMMDDHHMMSS[.n]`, set `RecoveredFromCorruption = true` and `BackupFilePath`, create clean seeded default file, and save atomically.
- **Atomic writes:** Write UTF-8 (no BOM) to `{path}.{guid:N}.tmp`, then `File.Move(tempPath, path, overwrite: true)`. Clean up temp file on exception.
- **Thread safety:** All reads use a `volatile SnippetEntry[] _snapshot`. All writes acquire `lock (_writeLock)`, mutate, write atomically to disk, then swap `_snapshot` (so RAM never diverges from disk if write fails).
- **Search ranking (`SearchForCommand(string query, int maxResults)`):**
  - If `query` is empty/whitespace: return top entries ordered by `UseCount DESC, UpdatedUtc DESC, Trigger ASC`.
  - Otherwise normalize `q = query.Trim().TrimStart('/')`:
    - Tier 0: `Trigger.Equals(q, OrdinalIgnoreCase)`
    - Tier 1: `Trigger.StartsWith(q, OrdinalIgnoreCase)`
    - Tier 2: `Trigger.Contains(q, OrdinalIgnoreCase)` or `Title.Contains(q, OrdinalIgnoreCase)` or `Category.Contains(q, OrdinalIgnoreCase)` or `Content.Contains(q, OrdinalIgnoreCase)`
    - Within each tier: order by `UseCount DESC, UpdatedUtc DESC, Trigger ASC`.
- **Upsert conflict rule:**
  - If `entry.Id` matches an existing item, update that item (rejecting with `InvalidOperationException` if its new normalized `Trigger` collides with a *different* item's `Trigger`).
  - If `entry.Id` is empty or not found, check if an item with the same normalized `Trigger` exists: if so, update that item (preserving `Id` and `UseCount`); otherwise insert a new item with a fresh `Id`.
- **Import / Export:**
  - `ImportJson`: accepts either the envelope `{ "items": [...] }` or a raw JSON array `[...]`; merges entries by normalized `Trigger` (upsert) inside a single atomic save; skips invalid rows safely; returns imported count.
  - `ImportCsv`: RFC 4180 parser supporting multiline quoted fields (`trigger,title,content,category` header optional); merges by normalized `Trigger` in a single atomic save; returns imported count.
  - `ExportCsv`: emits `trigger,title,content,category\r\n` with proper RFC 4180 quoting.

### 3.3 Template Expander (`PinyinIme.Core/Text/SnippetExpander.cs`)

```csharp
public readonly record struct ExpandedSnippet(string Text, int CursorLeftSteps);

public static class SnippetExpander
{
    public const int MaxClipboardLength = 2000;

    public static ExpandedSnippet Expand(
        string template,
        DateTimeOffset now,
        ChineseScriptMode scriptMode,
        IScriptConverter? scriptConverter = null,
        Func<string?>? clipboardProvider = null);

    public static string FormatPreview(
        string template,
        DateTimeOffset now,
        ChineseScriptMode scriptMode,
        IScriptConverter? scriptConverter = null,
        Func<string?>? clipboardProvider = null,
        string cursorMarker = "│");

    public static string BuildSingleLineSnippetPreview(string content, int maxChars = 44);
}
```

- **Single-pass scanning:** Walks `template` linearly from index `0` to `Length - 1`. Whenever `'{'` is encountered, checks for a matching closing `'}'` within 16 chars and matches case-insensitively against:
  - `{date}` → `now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)`
  - `{date_vn}` → `now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)`
  - `{date_cn}` → `now.ToString("yyyy年M月d日", CultureInfo.InvariantCulture)`
  - `{time}` → `now.ToString("HH:mm", CultureInfo.InvariantCulture)`
  - `{clipboard}` → calls `clipboardProvider?.Invoke()` lazily (at most once per `Expand` call, wrapped in `try/catch`), normalizes `\r\n` / `\r` → `\n`, truncates cleanly to `MaxClipboardLength` (without splitting a UTF-16 surrogate pair), appends verbatim (never re-scanned!).
  - `{cursor}` → marks the split point on its **first** occurrence (subsequent `{cursor}` markers are removed cleanly).
  - Any unknown `{foo}` token is preserved verbatim as literal `{foo}`.
- **Script conversion & exact cursor calculation:**
  - Accumulates into two buffers: `beforeCursor` and `afterCursor`.
  - Normalizes `\r\n` and `\r` to `\n`.
  - If `scriptConverter is not null`: converts `beforeCursor` and `afterCursor` independently with `scriptConverter.Convert(part, scriptMode)` (if `scriptMode == Traditional`, Simplified Hanzi converts to Traditional; Vietnamese, ASCII, punctuation, and digits remain untouched).
  - Final `Text = convertedBefore + convertedAfter`.
  - If a `{cursor}` marker was seen, `CursorLeftSteps = CountCursorSteps(convertedAfter)`, where `CountCursorSteps` counts `StringInfo.LengthInTextElements` on `convertedAfter` (so BMP chars, `\n`, and surrogate-pair emoji/CJK Ext-B each count as 1 logical `VK_LEFT` press). If no `{cursor}` was present, `CursorLeftSteps = 0`.
- **`FormatPreview`:** Same single-pass expansion, inserting `cursorMarker` (`"│"`) at the `{cursor}` position for the live preview box in Settings and Palette.
- **`BuildSingleLineSnippetPreview`:** Strips `{cursor}`, replaces `\r\n`/`\r`/`\n` with `" ↵ "`, trims excessive whitespace, and truncates to `maxChars` with `"…"` so `CandidateWindow` rows stay sleek and single-line.

### 3.4 `InputSession` Inline `/` Trigger & `PunctuationMapper` Integration

**`PunctuationMapper` (`src/PinyinIme.Core/Text/PunctuationMapper.cs`):**
- Expose `public bool LastWasDigit => _lastWasDigit;` so `InputSession` bypasses `/` after digits (`02/12/2026`, `3/4`). Existing `IsSlashAsciiContext` already covers `https://`, `D:/`, `www.a.com/`.

**`InputResult` (`src/PinyinIme.Core/Models/InputResult.cs`):**
- Add optional trailing parameter `string? UsedSnippetId = null` (after `int CursorLeftSteps = 0`) so all existing callers and tests remain 100% source- and binary-compatible.

**`CandidateEngine` (`src/PinyinIme.Core/Engine/CandidateEngine.cs`):**
- Expose `internal IScriptConverter ScriptConverter => _scriptConverter;` so `InputSession` passes it into `SnippetExpander.Expand` without requiring extra constructor plumbing.

**`InputSession` (`src/PinyinIme.Core/Engine/InputSession.cs`):**
- Add internal `private enum CompositionKind { None, Pinyin, SnippetCommand }`.
- Extend constructor with optional trailing parameters:
  ```csharp
  public InputSession(
      CandidateEngine candidateEngine,
      PunctuationMapper punctuationMapper,
      UserSettings settings,
      InputLanguageMode initialLanguage = InputLanguageMode.Chinese,
      ISnippetStore? snippetStore = null,
      Func<string?>? clipboardTextProvider = null,
      Func<DateTimeOffset>? clock = null)
  ```
- **Entering `SnippetCommand` from Idle:**
  - On `ImeKey.Slash` (`KeyDown`, `!ShiftPressed`, `!CtrlPressed`, `!AltPressed`, `!WinPressed`):
    - Allowed when `_snippetStore is not null`, AND `(LanguageMode == InputLanguageMode.Chinese || _settings.SnippetsInEnglishMode)`, AND `!_punctuationMapper.IsSlashAsciiContext`, AND `!_punctuationMapper.LastWasDigit`.
    - Enters `CompositionKind.SnippetCommand` with `_snippetQuery = ""`, loads top snippets via `_snippetStore.SearchForCommand("")`, returns `ShowPopup = true` with `CompositionDisplay = "/"`.
- **Inside `SnippetCommand`:**
  - `Candidate` mapping (`MatchKind.Utility`):
    - `SimplifiedText`: `entry.Id` (stable lookup key for commit)
    - `DisplayText`: `SnippetExpander.BuildSingleLineSnippetPreview(entry.Content)` (converted to Traditional if `ScriptMode == Traditional`)
    - `PinyinPlain`: `entry.Trigger`
    - `PinyinTone`: `"/" + entry.Trigger`
    - `HanViet`: `entry.Category`
    - `MeaningVi`: `entry.Title`
  - Key handling:
    - `a..z` (no Shift), `-`, `_`, and `0` extend `_snippetQuery` (up to 32 chars) and re-run `_snippetStore.SearchForCommand(_snippetQuery)`.
    - `1..9` (no Shift): if index `< pageCandidates.Count`, expands and commits that snippet on the active page; otherwise, if `_snippetQuery.Length < 32`, appends the digit to `_snippetQuery` and re-searches (so triggers containing digits such as `c9` remain reachable).
    - `/` when `_snippetQuery.Length == 0`: commits `"//"` and returns to Idle (smoothly handles `//` code comments!).
    - `Space`:
      - When `_snippetQuery.Length == 0`: commits `"/ "` and returns to Idle (so typing `A / B` never accidentally pastes a snippet!).
      - When `_snippetQuery.Length > 0` and candidates exist: expands & commits highlighted candidate!
      - When `_snippetQuery.Length > 0` and zero candidates exist: commits raw `"/" + _snippetQuery`.
    - `Enter`: commits literal `"/" + _snippetQuery` and returns to Idle.
    - `Escape`: cancels `SnippetCommand` and returns to Idle.
    - `Backspace`: deletes last char of `_snippetQuery`; if `_snippetQuery` was already empty, cancels back to Idle.
    - `Up`/`Left` and `Down`/`Right`: moves highlighted selection with wrap-around across pages.
    - `PageUp`/`PageDown`: changes page.
  - **On Snippet Commit (`CommitSnippetCandidate`):**
    - Looks up `SnippetEntry` by `candidate.SimplifiedText` (`Id`).
    - Expands with `SnippetExpander.Expand(entry.Content, _clock(), _settings.ScriptMode, _candidateEngine.ScriptConverter, _clipboardTextProvider)`.
    - Clears composition state, calls `_punctuationMapper.NotifyCommittedText(expanded.Text)`, returns `BuildIdleResult(handled: true, commitText: expanded.Text, stateFlagsChanged: false, learnedItems: null, cursorLeftSteps: expanded.CursorLeftSteps, usedSnippetId: entry.Id)`.
  - **Toggle language / script while in `SnippetCommand`:**
    - `ToggleScriptMode()`: refreshes snippet previews in the active popup.
    - `ToggleLanguageMode()`: flushes `"/" + _snippetQuery` cleanly and returns to Idle.
    - `UpdateSettings()`: refreshes snippet candidates if composing in `SnippetCommand`.

### 3.5 `CandidateViewModel` Badge Polish
- In `CandidateViewModel.UpdateFromResult`: when `result.CompositionDisplay.StartsWith('/')`, set `ModeBadge = "Mẫu"` so the popup header clearly signals Snippet mode (e.g., `/sig  [Mẫu]`).

### 3.6 Quick Snippet Palette (`SnippetPaletteWindow`, `Ctrl+Shift+P`)

**Files:**
- `src/PinyinIme.App/ViewModels/SnippetPaletteViewModel.cs`
- `src/PinyinIme.App/Views/SnippetPaletteWindow.xaml`
- `src/PinyinIme.App/Views/SnippetPaletteWindow.xaml.cs`

**Behavior & UX:**
- Triggered by global hotkey `Ctrl+Shift+P` (in `ImeCoordinator.OnKeyIntercepted`), System Tray item `📋 Kho đoạn mẫu nhanh (Ctrl+Shift+P)`, or button in Settings Tab 0.
- Before showing, `ImeCoordinator` records `_paletteTargetHwnd = Win32Native.GetForegroundWindow()` (ignoring our own palette HWND) and cancels any active Pinyin composition.
- Window is `WindowStyle="None"`, `AllowsTransparency="True"`, `Topmost="True"`, `ShowInTaskbar="False"`, centered on the active monitor work area (width `580`, max height `480`), styled 100% with existing `DynamicResource` theme/skin brushes (`ImePopupBackgroundBrush`, `ImeHeaderBackgroundBrush`, `ImeSurfaceBrush`, `ImeAccentBrush`, `ImeAccentSoftBrush`, `ImeBorderBrush`, `ImeTextBrush`, `ImeSubTextBrush`, `ImeMutedBrush`, `ImeHoverBgBrush`).
- **Keyboard Hook bypass while Palette is focused:** In `ImeCoordinator.OnKeyIntercepted`, if `_snippetPaletteWindow?.IsVisible == true` and `Win32Native.GetForegroundWindow() == _snippetPaletteHwnd`, allow `Ctrl+Shift+P` to toggle/close it and pass all other keys straight through to the palette's search box (so Chinese IME never hijacks typing `meet`, `sig`, `quote`, `↑`, `↓`, `Enter`, `Esc`).
- **Layout:**
  - Top search bar (`TextBox` auto-focused on show, placeholder `"Tìm theo mã tắt (/sig), tiêu đề, nhóm hoặc nội dung..."`, badge `Esc đóng · Enter chèn`).
  - Horizontal category filter chips (`Tất cả`, `Giao tiếp`, `Công việc`, `Kinh doanh`, ...).
  - Scrollable result list (`Trigger` pill `/sig`, `Title`, `Category` badge, single-line content preview).
  - Bottom live preview card showing the expanded content of the selected snippet (with `│` showing `{cursor}` position and current `ScriptMode`).
- **Commit flow on `Enter` or double-click (or click `Chèn ngay`):**
  1. Expand selected snippet (`SnippetExpander.Expand`).
  2. Hide `SnippetPaletteWindow`.
  3. Restore focus to `_paletteTargetHwnd` via `Win32Native.SetForegroundWindow(_paletteTargetHwnd)` if still valid (`IsWindow`), wait ~45ms asynchronously (`await Task.Delay(45)`) for target app focus transition, then call `CommitTextToTarget(expanded.Text, expanded.CursorLeftSteps)`.
  4. Record usage off-thread (`_snippetStore.RecordUse(snippet.Id)`) and refresh `SnippetsViewModel` if Settings is open.
- **Dismissal:** `Esc` or losing window deactivation (`Deactivated`) hides the palette cleanly without modifying target text.

### 3.7 Settings Management UI (`SettingsWindow` Tab 3: `Đoạn mẫu`)

**Files:**
- `src/PinyinIme.App/ViewModels/SnippetsViewModel.cs`
- Modify `src/PinyinIme.App/ViewModels/SettingsViewModel.cs`
- Modify `src/PinyinIme.App/Views/SettingsWindow.xaml`
- Modify `src/PinyinIme.App/Views/SettingsWindow.xaml.cs`

**Tab Structure in `SettingsWindow` (5 tabs):**
- `0`: Chung & Phím tắt (`IsGeneralTab`) — add `SnippetsInEnglishMode` checkbox + `"📋 Mở bảng đoạn mẫu (Ctrl+Shift+P)"` quick button.
- `1`: Giao diện (`IsAppearanceTab`)
- `2`: Từ điển cá nhân (`IsCustomDictTab`)
- `3`: **Đoạn mẫu** (`IsSnippetsTab`) — outer `<Grid Visibility="{Binding IsSnippetsTab, ...}">` wrapping inner `<Grid DataContext="{Binding Snippets}">` (strictly avoiding the same-element DataContext/Visibility bug!).
- `4`: Thử gõ & Trợ giúp (`IsSandboxTab`) — update shortcut table with `/mã-tắt` and `Ctrl + Shift + P`.

**Tab 3 (`Đoạn mẫu`) Layout (Two-column master-detail):**
- **Header:** Title `"Kho đoạn văn bản mẫu (Snippets)"` + subtitle `"Gõ /mã-tắt ở mọi ứng dụng hoặc nhấn Ctrl+Shift+P để tìm & chèn nhanh. Dữ liệu lưu tại snippets.json."`
- **Top Toolbar:** Search box + Category filter `ComboBox` + buttons `Nhập`, `Xuất`, `Mở file JSON`.
- **Left Column (~44% width):** Clean list (`ListBox` with custom card item template showing `/trigger` accent pill, `Title`, `Category` tag, and single-line preview) + empty-state prompt.
- **Right Column (~56% width):** Editor card:
  - Row 1: `Mã tắt *` (prefixed `/` indicator) + `Nhóm` (editable `ComboBox` with existing categories).
  - Row 2: `Tiêu đề *`.
  - Row 3: `Nội dung *` (multi-line `TextBox`, `AcceptsReturn="True"`, `TextWrapping="Wrap"`, `Height="104"`, `VerticalScrollBarVisibility="Auto"`).
  - Row 4: Quick variable insert chips (`{date}`, `{date_vn}`, `{date_cn}`, `{time}`, `{clipboard}`, `{cursor}`) — clicking inserts the token right at the `ContentTextBox.CaretIndex`!
  - Row 5: **Live Preview panel** (`Xem trước kết quả bung`) showing `SnippetExpander.FormatPreview(...)` rendered in `ImeHanziFont` with the active `ScriptMode`.
  - Row 6: Action buttons (`Lưu mẫu`, `Tạo mới`, `Xóa mẫu`) + inline status message.

### 3.8 Native & Coordinator Wiring (`Win32Native`, `ImeCoordinator`, `TrayIconController`)

- **`Win32Native.cs`:** Add `GetForegroundWindow()`, `SetForegroundWindow(IntPtr hWnd)`, `IsWindow(IntPtr hWnd)`.
- **`ImeCoordinator.cs`:**
  - Instantiate `JsonSnippetStore(JsonSnippetStore.DefaultFilePath)`. If `RecoveredFromCorruption`, show balloon notification.
  - Pass `_snippetStore`, STA-safe `GetClipboardTextSafe`, and `() => DateTimeOffset.Now` into `InputSession`.
  - Update `CommitTextToTarget(string text, int cursorLeftSteps = 0)` to pass `cursorLeftSteps` to `_textInjector.SendText(text, cursorLeftSteps)`.
  - Handle `result.UsedSnippetId` asynchronously via a lightweight background dispatch (`Task.Run(() => _snippetStore.RecordUse(id))`) so the hook thread never performs disk I/O.
  - Wire `Ctrl+Shift+P` hotkey and Tray menu item to `ToggleSnippetPaletteWindow()`.
  - Exclude `_snippetPaletteHwnd` from `_focusMonitor` cancellation only when needed; dispose `_snippetPaletteWindow` on shutdown.
  - Keep `SnippetsViewModel` synced when `ScriptMode` changes or when snippets are updated.

---

## 4. Error Handling & Edge Cases

1. **Corrupt or empty `snippets.json`:** Backed up to `snippets.json.bak.<timestamp>` and recreated cleanly; Tray balloon informs the user.
2. **Duplicate trigger on edit/create:** `SnippetsViewModel` catches `InvalidOperationException` / `ArgumentException` and displays a clear Vietnamese error message without losing form input.
3. **Clipboard locked or non-text content (image/files):** `GetClipboardTextSafe()` catches all COM/Win32 exceptions and returns `string.Empty`; `{clipboard}` expands to empty string cleanly.
4. **Recursive placeholders inside clipboard:** Single-pass scanner never re-scans substituted clipboard text.
5. **URLs, paths, emails, dates, and code comments:**
   - `https://example.com/path`, `D:/code`, `02/12/2026`, `3/4` bypass `/` trigger completely.
   - `//` commits literal `"//"`.
   - `/ ` (slash + Space) commits literal `"/ "`.
   - `/xyz` + `Enter` commits literal `"/xyz"`.
6. **Palette focus restoration failure (target window closed before insert):** Checks `Win32Native.IsWindow(_paletteTargetHwnd)`; if closed, hides palette safely without injecting into the wrong window.

---

## 5. Verification Plan

1. **Unit Tests (`tests/PinyinIme.Tests`):**
   - `JsonSnippetStoreTests.cs`: initial 6-item seed, no re-seed after deleting all, UTF-8 readable JSON output, trigger normalization & uniqueness, CRUD, `UseCount` ranking, search tiers, corruption backup/recovery, JSON & multiline CSV import/export.
   - `SnippetExpanderTests.cs`: all 6 variables, case-insensitivity, unknown tokens preserved, clipboard non-recursion (`{date}`/`{cursor}` inside clipboard), clipboard 2000-char clamp & null/throwing provider, multiple `{cursor}`, `\r\n` normalization, Simplified vs Traditional conversion with exact `CursorLeftSteps` (Hanzi + multiline + emoji).
   - `InputSessionSnippetTests.cs`: `/` trigger in CN mode, `/` in EN mode with `SnippetsInEnglishMode` false vs true, bypass after digits (`02/12/2026`, `1/2`), bypass in URL/path (`https://`, `D:/`), `//` escape, `/ ` space escape, `/sig` filter + Space/digit commit with `CursorLeftSteps` + `UsedSnippetId` + `LearnedItems == null`, Enter raw commit, Esc/Backspace cancel, script mode toggle refreshes snippet previews, `a..z`/`-`/`_` triggers.
2. **Build & Runtime Verification:**
   - `dotnet build pinyin.sln -c Release --no-incremental -warnaserror` → `0 Warning(s), 0 Error(s)`.
   - `dotnet test tests/PinyinIme.Tests -c Release --no-build` → all 405 existing + all new tests pass.
   - Launch `PinyinIme.App.exe`, verify clean startup (`HasExited == false`), verify `snippets.json` creation.

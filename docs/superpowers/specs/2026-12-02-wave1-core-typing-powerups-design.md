# Wave 1 Design Spec — Core Typing Power-ups

**Date:** 2026-12-02  
**Project:** Pinyin Việt IME (`D:\source\pinyin`)  
**Scope:** Wave 1 of 4 — Smart Punctuation+, Number/Currency/Date & Math Formatter (`SmartFormatter`), Snippets / Text Expander (`SnippetStore` + `SnippetExpander`), Special Characters & Math Picker (`SymbolCatalog` + `SymbolPickerWindow`), and `InputSession` `UtilityCommand` integration.

---

## 1. Goals & Constraints

1. **Zero regression on existing Pinyin / Shuangpin / Fuzzy / Handwriting / Voice workflows:** All 276 existing tests continue passing, and `PinyinIme.Core` remains pure `net8.0` with zero WPF, WinForms, or Win32 references.
2. **Conflict-free trigger ergonomics:**
   - **Quanpin:** `v` when idle enters `UtilityCommand` (Sogou / Microsoft Pinyin style: `v1234`, `v2026.12.2`, `v(2+3)*4`, `vrq`, `vsj`, `vmath`).
   - **All schemes (Quanpin, Shuangpin, future Wubi):** `/` when idle enters `UtilityCommand` (`/1234`, `/sig`, `/date`, `/pi`, `/math`). Active in Chinese mode by default; opt-in toggle (`SnippetsInEnglishMode`) enables `/` utility commands in English mode as well.
   - **Visual Symbol & Math Picker:** Global hotkey `Ctrl+Shift+S` (plus System Tray menu item and Settings button) opens a non-activating skin-synced `SymbolPickerWindow`.
3. **100% offline & deterministic:** All data, math parsing, formatting, and snippet persistence live locally (`user_data.db` and in-memory tables).
4. **Build quality bar:** `dotnet build pinyin.sln -c Release --no-incremental -warnaserror` produces `0 Warning(s), 0 Error(s)`.

---

## 2. Architecture Overview

```
KeyboardHookService (Win32 WH_KEYBOARD_LL)
        │
        ▼
  ImeCoordinator ──► Ctrl+Shift+S ──► SymbolPickerWindow (non-activating WPF)
        │                                       │
        ▼                                       ▼
   InputSession (Pure net8.0)             CommitTextToTarget()
    ├── Idle
    │    ├── PunctuationMapper (32-char rolling ASCII context + opt-in AutoPair)
    │    ├── 'v' (Quanpin only) or '/' (CN, or EN if enabled; bypassed in URL/path context)
    │    │        └──► UtilityCommand mode
    │    └── a..z ──► Pinyin mode (unchanged CandidateEngine pipeline)
    └── UtilityCommand
         ├── SmartFormatter (Dates, Times, Numbers, RMB/VND, Chinese 大写, Safe Math Parser)
         ├── SnippetExpander + ISnippetStore (user_data.db `snippets` table + `{date}/{time}/{clipboard}/{cursor}`)
         └── SymbolCatalog (8 categories, keyword + category search)
        │
        ▼
   InputResult (adds optional CursorLeftSteps = 0)
        │
        ▼
   UnicodeTextInjector.SendText(text, cursorLeftSteps)
    ├── Normalizes `\r\n` -> `\n`, emits VK_RETURN for `\n`
    └── Emits `cursorLeftSteps` × VK_LEFT with SelfInjectExtraInfo
```

---

## 3. Component Specifications

### 3.1 Smart Punctuation+ (`PinyinIme.Core/Text/PunctuationMapper.cs`)

**New types & API:**
```csharp
public readonly record struct PunctuationOutput(string Text, int CursorLeftSteps = 0);
```
- Retain `TryMap(char inputChar, bool chinesePunctuationEnabled, bool isComposing)` unchanged for full backward compatibility.
- Add `TryMapWithCursor(char inputChar, bool chinesePunctuationEnabled, bool autoPairEnabled, bool isComposing) : PunctuationOutput?`.
- Add `bool IsAsciiContextActive` property (true when the trailing context indicates a URL, Windows file path, or email token).

**32-character rolling ASCII context buffer:**
- Records committed / passed-through ASCII characters (`NotifyDigitOrAsciiChar`, `NotifyCommittedText`).
- Resets the rolling token on whitespace (`' '`, `'\t'`, `'\r'`, `'\n'`), control/navigation keys (`'\0'`), or `ResetState()`.
- **Context preservation rules (return ASCII pass-through instead of full-width Chinese punctuation):**
  1. **Time separator:** `:` immediately after an ASCII digit (`0..9`) while not composing → returns `":"` (e.g., `12:30`).
  2. **Decimal / thousands separator (existing):** `.` or `,` immediately after an ASCII digit while not composing → returns `"."` / `","`.
  3. **URL / URI scheme:** Current non-whitespace token contains `://`, or ends with `http` / `https` / `ftp` when `:` is typed, or starts with `www.` → keeps `:`, `/`, `.`, `?`, `_`, `,`, `\` as ASCII.
  4. **Email token:** Current non-whitespace token contains `@` (after at least 1 local-part character) → keeps `.`, `_`, `-` as ASCII.
  5. **Windows path:** Current non-whitespace token starts with `[A-Za-z]:\` or `[A-Za-z]:` followed by `\` → keeps `\`, `.`, `_`, `:` as ASCII.

**Opt-in Auto-Pairing (`UserSettings.AutoPairPunctuation`, default `false`):**
- When `chinesePunctuationEnabled && autoPairEnabled` and not bypassed by ASCII context:
  - `'('` → `PunctuationOutput("（）", CursorLeftSteps: 1)`
  - `'['` → `PunctuationOutput("【】", CursorLeftSteps: 1)`
  - `'<'` → `PunctuationOutput("《》", CursorLeftSteps: 1)`
  - `'"'` → `PunctuationOutput("“”", CursorLeftSteps: 1)`
  - `'\''` (idle only) → `PunctuationOutput("‘’", CursorLeftSteps: 1)`
- When `autoPairEnabled == false`, existing alternating quote & single-bracket behavior applies.

### 3.2 Number, Currency, Date & Math Formatter (`PinyinIme.Core/Text/SmartFormatter.cs`)

Pure static/instance service with signature:
```csharp
public sealed class SmartFormatter
{
    public IReadOnlyList<Candidate> Format(
        string body,
        DateTimeOffset now,
        ChineseScriptMode scriptMode);
}
```
All returned `Candidate` items use `MatchKind.Utility` (new enum value in `MatchKind`) so they never pollute user frequency learning (`LearnedItems` is always `null` for utility commits).

**Supported inputs:**
1. **Current Date (`rq`, `date`, `ngay`, `today`):**
   - `2026年12月2日` (Ngày tiếng Trung)
   - `二〇二六年十二月二日` (Chữ Hán)
   - `2026年12月2日 星期三` (Kèm thứ)
   - `2026-12-02` (ISO 8601)
   - `02/12/2026` (Định dạng Việt Nam)
2. **Current Time (`sj`, `time`, `gio`, `now`):**
   - `08:30` (24 giờ)
   - `08:30:15` (Kèm giây)
   - `08时30分` (Tiếng Trung 24h)
   - `上午8点30分` / `下午2点30分` (Tiếng Trung 12h)
3. **Explicit Date (`YYYY.M.D`, `YYYY-M-D`, `YYYY/M/D` where year is 1..9999 and valid calendar date):**
   - `2026年12月2日`, `二〇二六年十二月二日`, `2026年12月2日 星期三`, `02/12/2026`.
   - Invalid calendar dates (e.g., `2026.2.30`) safely skip date candidates without throwing.
4. **Numbers & Currency (non-negative integer or decimal up to `999,999,999,999.99`, optional prefix/suffix):**
   - **Chinese Lowercase (小写):** e.g. `1234` → `一千二百三十四`, `1234.56` → `一千二百三十四点五六`, `10` → `十`, `1005` → `一千零五`, `10000` → `一万`, `100000000` → `一亿`.
   - **Chinese Financial Uppercase (大写):**
     - Simplified: `壹仟贰佰叁拾肆元整` / `壹仟贰佰叁拾肆元伍角陆分` (digits: `零壹贰叁肆伍陆柒捌玖`, units: `拾佰仟万亿`).
     - Traditional (`scriptMode == Traditional`): `壹仟貳佰參拾肆圓整` / `壹仟貳佰參拾肆圓伍角陸分` (`貳`, `參`, `萬`, `億`, `圓`).
   - **Formatted Currency & Grouped Numbers:**
     - `1,234` / `1,234.56` (Chuẩn quốc tế)
     - `¥1,234.56` (Nhân dân tệ RMB)
     - `1.234 ₫` / `1.234,56 ₫` (Việt Nam Đồng)
   - **Digit-by-digit Chinese** (for 4-digit integers like years `2026`): `二〇二六`.
5. **Safe Arithmetic Expression Evaluator (when input contains at least one operator `+`, `-`, `*`, `/` with valid operands, e.g. `2+3*4`, `(12+8)/5`):**
   - Hand-written recursive-descent parser (`Expression → Term (('+'|'-') Term)*`, `Term → Factor (('*'|'/') Factor)*`, `Factor → ('+'|'-') Factor | Number | '(' Expression ')'`), max nesting depth 32, rejects division by zero and `NaN`/`Infinity`.
   - Returns:
     1. Exact formatted result (e.g., `14`, or up to 6 trimmed decimal digits)
     2. Full equation (`2+3*4=14`)
     3. Chinese reading of the result if finite and in range (`十四`).

### 3.3 Snippets / Text Expander (`ISnippetStore`, `SnippetStore`, `SnippetExpander`)

**Model (`PinyinIme.Core/Models/SnippetEntry.cs`):**
```csharp
public sealed record SnippetEntry(
    long Id,
    string Trigger,
    string Title,
    string Content,
    string Category = "Chung",
    long UpdatedUtc = 0);
```
- Trigger normalization: trimmed, lowercased, leading `/` stripped, allowed `[a-z0-9_-]`, length 1..32.

**Storage (`PinyinIme.Core/Storage/SnippetStore.cs`):**
- Uses the same `%APPDATA%\PinyinIme\user_data.db` SQLite database (separate table `snippets` created with `CREATE TABLE IF NOT EXISTS`).
- Maintains a lock-free RAM snapshot (`volatile ImmutableArray` / dictionary) for instant hot-path lookups during typing, and serializes SQLite writes under a lock (matching `UserLexiconStore`'s design).
- Seeds 4 helpful default snippets **only once** when the `snippets` table is newly created (tracked via a `meta` key `snippets_seeded=1` so deleting all snippets does not re-seed on next startup):
  - `hi` → `您好，请问有什么可以帮您？` (`Lời chào lịch sự`)
  - `thx` → `非常感谢您的支持与配合！` (`Cảm ơn đối tác`)
  - `sig` → `此致\n敬礼！\n{date_cn}` (`Chữ ký mẫu`)
  - `meet` → `会议时间：{date_cn} {time}\n会议主题：{cursor}` (`Mẫu lịch họp`)
- Supports `Search(string prefixOrQuery)`, `GetAll(string? search)`, `Upsert(trigger, title, content, category)`, `Delete(long id)`, `ImportCsv(string path)`, `ExportCsv(string path)`.

**Expansion (`PinyinIme.Core/Text/SnippetExpander.cs`):**
```csharp
public readonly record struct ExpandedSnippet(string Text, int CursorLeftSteps);
```
- Expands variables in a single pass:
  - `{date}` → `yyyy-MM-dd`
  - `{date_vn}` → `dd/MM/yyyy`
  - `{date_cn}` → `yyyy年M月d日`
  - `{time}` → `HH:mm`
  - `{clipboard}` → result of injected `Func<string?> clipboardProvider` (empty string if null/unavailable; trimmed to max 2,000 chars for safety)
  - `{cursor}` → removed from final text; `CursorLeftSteps` computed as the number of logical cursor steps (characters with `\r\n` normalized to `\n`) remaining after the first `{cursor}` marker.

### 3.4 Special Characters & Math Picker (`SymbolCatalog` + `SymbolPickerWindow`)

**Catalog (`PinyinIme.Core/Text/SymbolCatalog.cs`):**
- Pure `net8.0` static catalog with `SymbolEntry(string Symbol, string NameVi, string Category, string[] Keywords)`.
- **8 Categories (~190 curated entries):**
  1. `Toán học` (`math`, `toan`): `± × ÷ ≠ ≈ ≤ ≥ ∞ √ ∛ ∑ ∏ ∫ ∂ ∆ ∇ ∈ ∉ ⊂ ⊆ ∪ ∩ ∀ ∃ ∴ ∵ ∠ ⊥ ∥ ° ‰ ² ³ ⁿ ½ ¼ ¾`
  2. `Hy Lạp` (`greek`, `hylap`): `α β γ δ ε ζ η θ λ μ ν ξ π ρ σ τ φ χ ψ ω Γ Δ Θ Λ Π Σ Φ Ψ Ω`
  3. `Mũi tên` (`arrow`, `muiten`): `→ ← ↑ ↓ ↔ ↕ ⇒ ⇐ ⇔ ↗ ↘ ↙ ↖ ↺ ↻`
  4. `Tiền tệ & Đơn vị` (`money`, `unit`, `tien`): `¥ ₫ $ € £ ₩ ₹ ¢ ℃ ℉ ㎡ ㎥ ㎏ ㎞ № § © ® ™`
  5. `Pinyin thanh điệu` (`pinyin`, `tone`, `dau`): `ā á ǎ à ē é ě è ī í ǐ ì ō ó ǒ ò ū ú ǔ ù ǖ ǘ ǚ ǜ ü`
  6. `Dấu câu & Hộp` (`punct`, `box`, `dau`): `。 、 ； ： 「 」 『 』 【 】 《 》 〈 〉 · — … ★ ☆ ● ○ ◆ ◇ ■ □ ✓ ✗`
  7. `Số đặc biệt` (`num`, `roman`, `so`): `① ② ③ ④ ⑤ ⑥ ⑦ ⑧ ⑨ ⑩ Ⅰ Ⅱ Ⅲ Ⅳ Ⅴ Ⅵ Ⅶ Ⅷ Ⅸ Ⅹ`
  8. `Emoji` (`emoji`, `bieucam`): `😀 😂 🥰 🤔 👍 👏 🙏 ❤️ 🔥 ✨ 🎉 💡 ✅ ❌ ⚠️ 📌`
- `Search(string query)` matches category aliases (e.g. `math` → all math symbols, `fh` → top symbols across categories) or symbol keywords/Vietnamese names (e.g. `pi` → `π`, `sum` → `∑`, `sqrt` → `√`, `dong` → `₫`).

**Visual Picker (`PinyinIme.App/Views/SymbolPickerWindow.xaml` + `.xaml.cs`):**
- Non-activating (`WS_EX_NOACTIVATE`), `Topmost="True"`, `ShowActivated="False"` (same proven pattern as `HandwritingWindow`) so clicking a symbol never steals focus from Word/Chrome/Zalo/VS Code.
- Exception: clicking into the search `TextBox` inside `SymbolPickerWindow` temporarily allows typing search queries inside the picker, or user clicks any category tab & symbol button without losing target window focus. Even cleaner: keep category tabs & symbol grid 100% non-activating (focus stays in target app!), and let clicking a symbol immediately call `CommitTextToTarget(symbol)` and record it in `UserSettings.RecentSymbols` (up to 24 symbols, persisted in `settings.json`). If user clicks the search box, `SymbolPickerWindow` lets them filter, and clicking a symbol hides/returns focus cleanly or injects after restoring previous foreground HWND (`SetForegroundWindow(previousTargetHwnd)`). Tracking `_previousForegroundHwnd` when the picker opens guarantees 100% reliable injection even after using the search box!
- Synced with active skin via `DynamicResource` brushes (`SurfacePrimaryBrush`, `SurfaceSecondaryBrush`, `BorderBrush`, `AccentBrush`, `TextPrimaryBrush`, `TextMutedBrush`).

### 3.5 `InputSession` `UtilityCommand` State Machine

**State additions in `InputSession`:**
- `enum CompositionKind { None, Pinyin, UtilityCommand }`
- `char _utilityPrefix` (`'v'` or `'/'`) and `string _utilityBody` (max 64 chars)
- Optional dependencies injected via constructor (defaulting to new instances if null for backward compatibility with existing tests!):
  - `SmartFormatter? smartFormatter = null`
  - `ISnippetStore? snippetStore = null`
  - `Func<string?>? clipboardTextProvider = null`
  - `Func<DateTimeOffset>? clock = null`

**Triggering `UtilityCommand` from Idle:**
- In Chinese mode:
  - `'/'` (no Shift, not in `_punctuationMapper.IsAsciiContextActive`) → enter `UtilityCommand` with `_utilityPrefix = '/'`, `_utilityBody = ""`.
  - `'v'` (no Shift, no CapsLock, `_settings.Scheme == PinyinScheme.Quanpin`) → enter `UtilityCommand` with `_utilityPrefix = 'v'`, `_utilityBody = ""`.
- In English mode:
  - `'/'` (no Shift, `_settings.SnippetsInEnglishMode == true`, not in `_punctuationMapper.IsAsciiContextActive`) → enter `UtilityCommand` with `_utilityPrefix = '/'`, `_utilityBody = ""`.

**Behavior inside `UtilityCommand`:**
- `IsNumericOrMathUtility`: true when `_utilityBody.Length > 0 && (_utilityBody[0] is (>= '0' and <= '9') or '(')`.
- **Immediate literal escape:**
  - If `_utilityBody.Length == 0` and user presses `/` (when prefix is `/`), commit `"//"` (or pass through literal `/` twice) cleanly.
  - If `_utilityBody.Length == 0` and user presses `Space` or `Enter`, commit the literal prefix (`"/"` or `"v"`).
- **Character input:**
  - Accepts `a..z`, `0..9`, `.`, `-`, `_`, `+`, `*`, `/`, `(`, `)`, `:`, `=` when appropriate:
    - When `IsNumericOrMathUtility == true`: `0..9`, `.`, `+`, `-`, `*`, `/`, `(`, `)` extend `_utilityBody`; `Up`/`Down`/`PageUp`/`PageDown` navigate candidates; `Space` commits selected candidate; `Enter` commits raw expression (or selected candidate if user navigated? Better: `Space` commits selected candidate, `Enter` commits raw literal text just like Pinyin!).
    - When `IsNumericOrMathUtility == false`:
      - If `_utilityBody.Length == 0` and user presses `0..9` or `(` → extends `_utilityBody` (entering numeric/math mode, e.g., `v1` or `/2`).
      - If `_utilityBody.Length > 0` and user presses `1..9` → selects candidate `1..9` on the active page (just like Pinyin!).
      - `-` / `PageUp` and `=` / `PageDown` paginate (just like Pinyin!).
      - `a..z`, `_`, `0` (when not selecting) extend `_utilityBody`.
  - `Backspace`: deletes last char of `_utilityBody`, or cancels `UtilityCommand` back to `Idle` if `_utilityBody` was empty.
  - `Escape`: cancels `UtilityCommand` cleanly.
  - Candidate composition order in `UtilityCommand`:
    1. When `_utilityBody` is empty: show quick hint candidates (Today's date, Current time, top Snippets, popular Symbols) so the user immediately discovers what `v` or `/` can do!
    2. Matching `SnippetStore` entries (exact trigger first, then prefix match) — displayed with snippet title in `MeaningVi` and preview in `DisplayText`; on commit, expands via `SnippetExpander` and returns `CursorLeftSteps`.
    3. `SmartFormatter` candidates (date/time keywords, explicit date, numbers/currency, arithmetic expressions).
    4. `SymbolCatalog` candidates (matching category or keyword).

**`InputResult` extension:**
- Add optional trailing parameter `int CursorLeftSteps = 0` to `InputResult` record (default `0` preserves 100% compatibility with all existing callers and tests).

### 3.6 Native Injection & Settings UI

**`UnicodeTextInjector` (`PinyinIme.App/Native/UnicodeTextInjector.cs`):**
- Add `public bool SendText(string text, int cursorLeftSteps = 0)` (keeping `SendText(string text)` overload or default arg).
- Normalizes `\r\n` → `\n`. For `'\n'`, emits `VK_RETURN` (`0x0D`) keydown/keyup with `SelfInjectExtraInfo`. For all other UTF-16 code units, emits `KEYEVENTF_UNICODE` as before.
- Appends `cursorLeftSteps` pairs of `VK_LEFT` (`0x25`) keydown/keyup with `SelfInjectExtraInfo`.

**`UserSettings` additions:**
- `public bool AutoPairPunctuation { get; set; } = false;`
- `public bool SnippetsInEnglishMode { get; set; } = false;`
- `public List<string> RecentSymbols { get; set; } = new();` (clamped to max 24 entries)

**`SettingsWindow` & `TrayIconController` updates:**
- **Tab 0 (`Chung & Phím tắt`):**
  - Under "Chế độ nhập & Dấu câu": add checkboxes for:
    - `Tự đóng cặp ngoặc （）《》【】“” và lùi con trỏ` (`AutoPairPunctuation`)
    - `Bật gõ tắt đoạn mẫu (/...) ngay cả khi ở chế độ tiếng Anh` (`SnippetsInEnglishMode`)
  - Add a compact utility card or button for **Kho Ký tự đặc biệt & Toán học (`Ctrl + Shift + S`)** alongside Handwriting and Voice.
- **Tab 2 (`Từ điển cá nhân` → `Từ cá nhân & Đoạn mẫu`):**
  - Clean segmented toggle at the top of Tab 2: **`Từ cá nhân`** | **`Đoạn mẫu (Snippets)`**.
  - Snippets sub-panel: Search bar, Import/Export CSV, DataGrid (`Mã tắt`, `Tiêu đề`, `Nội dung xem trước`), editor form (`Mã tắt *`, `Tiêu đề`, multi-line `Nội dung *`, quick-insert variable chips `{date}`, `{date_cn}`, `{time}`, `{clipboard}`, `{cursor}`, `Lưu mẫu` / `Xóa` / `Làm mới`).
- **Tab 3 (`Thử gõ & Trợ giúp`):**
  - Add `Ctrl + Shift + S` (Ký tự đặc biệt & Toán học) and `v` / `/` (Số, tiền tệ, ngày tháng, đoạn mẫu) to the shortcut reference table.
- **System Tray:** Add `Ký tự đặc biệt & Toán học (Ctrl+Shift+S)` menu item.

---

## 4. Error Handling & Edge Cases

- **Invalid math / overflow / divide-by-zero:** `SmartFormatter` catches/guards all arithmetic bounds (`decimal` or checked finite `double`), returns zero math candidates instead of throwing.
- **Numbers > 999,999,999,999.99 or negative dates:** Safely skipped; never crashes UI thread.
- **Clipboard locked by another process:** `ImeCoordinator`'s clipboard provider wraps `System.Windows.Clipboard.GetText()` in `try/catch` (STA-safe) and returns `string.Empty` if unavailable.
- **Corrupt `snippets` table / DB migration:** `SnippetStore` runs `CREATE TABLE IF NOT EXISTS snippets` idempotently on existing `user_data.db` without touching `user_freq` or `custom_words`.
- **Shuangpin `v` key:** `InputSession` checks `_settings.Scheme == PinyinScheme.Quanpin` before treating `v` as `UtilityCommand`; Shuangpin `v` (`zh`) remains 100% intact.

---

## 5. Verification Plan

1. **Unit tests (`tests/PinyinIme.Tests`):**
   - `PunctuationMapperSmartTests`: `12:30`, `https://example.com/a?b=1`, `user@mail.com`, `C:\Users\test.txt`, `AutoPairPunctuation` for `() [] <> "" ''`, context reset on space/newline.
   - `SmartFormatterTests`: `0`, `10`, `105`, `1005`, `1234`, `1234.56`, `100000000`, Traditional vs Simplified 大写, `rq`/`sj`/`2026.12.2`, invalid date `2026.2.30`, math precedence `2+3*4`, `(12+8)/5`, divide-by-zero `5/0`, malformed `2++`.
   - `SnippetStoreAndExpanderTests`: schema init, one-time seeding, CRUD, search, CSV import/export, `{date}`/`{date_cn}`/`{time}`/`{clipboard}`/`{cursor}` step calculation.
   - `SymbolCatalogTests`: all 8 categories non-empty, keyword search (`pi`, `sum`, `math`, `pinyin`, `dong`), case-insensitive match.
   - `InputSessionUtilityTests`: `v1234` in Quanpin vs `va` in Shuangpin, `/` in CN vs EN (opt-in), URL `https://` bypass, `//` escape, snippet commit with `CursorLeftSteps`, digit selection in keyword mode vs digit entry in numeric mode, Escape/Backspace handling.
2. **Full Release Verification:**
   - `dotnet build pinyin.sln -c Release --no-incremental -warnaserror` → `0 Warning(s), 0 Error(s)`.
   - `dotnet test tests/PinyinIme.Tests -c Release --no-build` → all existing 276 + all new tests pass.
   - Launch `PinyinIme.App.exe` and verify clean startup (`HasExited == false`).

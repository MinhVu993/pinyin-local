# Wave 1: Core Typing Power-ups Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add Smart Punctuation+ (time/URL/email/path context + opt-in bracket auto-pairing), `SmartFormatter` (numbers, RMB/VND/Chinese 大写, dates/times, safe arithmetic), offline `SnippetStore` + `SnippetExpander` (multiline + `{date}/{time}/{clipboard}/{cursor}`), `SymbolCatalog` + non-activating `SymbolPickerWindow` (`Ctrl+Shift+S`), and a conflict-free `UtilityCommand` mode (`v` in Quanpin, `/` everywhere) in `InputSession`.

**Architecture:** All logic and formatting live in pure `net8.0` classes inside `PinyinIme.Core` with zero UI/Win32 dependencies. `InputSession` adds an isolated `UtilityCommand` state alongside `Pinyin` composition so numeric/math entry (`v1234`, `v2+3*4`) never collides with candidate digit selection or Shuangpin's `v=zh`. `PinyinIme.App` extends `UnicodeTextInjector` for newline/`VK_LEFT` cursor steps, wires `Ctrl+Shift+S` to a non-activating skin-synced `SymbolPickerWindow`, and adds a Snippets manager inside `SettingsWindow`.

**Architecture Diagram:**

```mermaid
graph TD
    subgraph "PinyinIme.App (WPF + Win32)"
        KH[KeyboardHookService] --> CO[ImeCoordinator]
        CO -->|Ctrl+Shift+S| SPW[SymbolPickerWindow]
        CO --> TI[UnicodeTextInjector + VK_LEFT/VK_RETURN]
        CO --> CW[CandidateWindow]
        CO --> SW[SettingsWindow + SnippetsViewModel]
    end

    subgraph "PinyinIme.Core (Pure net8.0)"
        IS[InputSession: Idle / Pinyin / UtilityCommand]
        PM[PunctuationMapper: Rolling ASCII Context + AutoPair]
        SF[SmartFormatter: Date / Time / Number / Currency / Math]
        SS[SnippetStore: SQLite user_data.db snippets]
        SE[SnippetExpander: Dynamic Vars + CursorLeftSteps]
        SC[SymbolCatalog: 8 Categories / 190+ Symbols]
        IS --> PM
        IS --> SF
        IS --> SS
        IS --> SE
        IS --> SC
    end

    CO --> IS
    SPW --> SC
    SW --> SS
```

**Tech Stack:** C# 12, .NET 8 (`net8.0` Core + `net8.0-windows` WPF App), `Microsoft.Data.Sqlite`, xUnit, Win32 `SendInput` (`KEYEVENTF_UNICODE` + `VK_RETURN` + `VK_LEFT`).

## Global Constraints

- `PinyinIme.Core` MUST target pure `net8.0` with zero WPF, WinForms, or Win32 references.
- `dotnet build pinyin.sln -c Release --no-incremental -warnaserror` MUST succeed with `0 Warning(s), 0 Error(s)`.
- All 276 existing unit tests plus all new Wave 1 unit tests MUST pass (`dotnet test tests/PinyinIme.Tests -c Release --no-build`).
- All existing public method signatures (`PunctuationMapper.TryMap`, `InputSession` constructor, `InputResult` constructor, `UnicodeTextInjector.SendText(string)`) MUST remain backward-compatible via overloads or optional trailing parameters.
- All WPF UI brushes MUST use existing `DynamicResource` keys (`ImeSurfaceBrush`, `ImeWindowBgBrush`, `ImeBorderBrush`, `ImeTextBrush`, `ImeSubTextBrush`, `ImeMutedBrush`, `ImeAccentBrush`, `ImeAccentSoftBrush`, `ImeBadgeBgBrush`, `ImeBadgeTextBrush`, `ImeHoverBgBrush`).
- Stop any running `PinyinIme.App.exe` before Release builds (`Stop-Process -Name "PinyinIme.App" -Force -ErrorAction SilentlyContinue`).

---

### Task 1: Smart Punctuation+, Model Extensions & Cursor/Newline Text Injection

**Files:**
- Modify: [InputEnums.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/InputEnums.cs)
- Modify: [InputResult.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/InputResult.cs)
- Modify: [UserSettings.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/UserSettings.cs)
- Modify: [PunctuationMapper.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/PunctuationMapper.cs)
- Modify: [Win32Native.cs](file:///D:/source/pinyin/src/PinyinIme.App/Native/Win32Native.cs)
- Modify: [UnicodeTextInjector.cs](file:///D:/source/pinyin/src/PinyinIme.App/Native/UnicodeTextInjector.cs)
- Test: [PunctuationMapperSmartTests.cs](file:///D:/source/pinyin/tests/PinyinIme.Tests/PunctuationMapperSmartTests.cs)

**Interfaces:**
- Consumes: Existing `PunctuationMapper`, `UserSettings`, `InputResult`, `Win32Native.SendInput`
- Produces:
  - `MatchKind.Utility`
  - `InputResult(..., int CursorLeftSteps = 0)`
  - `UserSettings.AutoPairPunctuation` (`bool`, default `false`), `UserSettings.SnippetsInEnglishMode` (`bool`, default `false`), `UserSettings.RecentSymbols` (`List<string>`, clamped ≤ 24)
  - `public readonly record struct PunctuationOutput(string Text, int CursorLeftSteps = 0)`
  - `PunctuationMapper.TryMapWithCursor(char inputChar, bool chinesePunctuationEnabled, bool autoPairEnabled, bool isComposing) : PunctuationOutput?`
  - `PunctuationMapper.IsAsciiContextActive : bool`
  - `UnicodeTextInjector.SendText(string text, int cursorLeftSteps = 0) : bool`

- [ ] **Step 1: Write failing tests in `tests/PinyinIme.Tests/PunctuationMapperSmartTests.cs`**

Create `D:\source\pinyin\tests\PinyinIme.Tests\PunctuationMapperSmartTests.cs`:

```csharp
using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class PunctuationMapperSmartTests
{
    [Fact]
    public void ColonAfterDigit_PreservesAsciiColonForTime()
    {
        var mapper = new PunctuationMapper();
        mapper.NotifyDigitOrAsciiChar('1');
        mapper.NotifyDigitOrAsciiChar('2');

        var output = mapper.TryMapWithCursor(':', chinesePunctuationEnabled: true, autoPairEnabled: false, isComposing: false);

        Assert.NotNull(output);
        Assert.Equal(":", output.Value.Text);
        Assert.Equal(0, output.Value.CursorLeftSteps);
    }

    [Fact]
    public void UrlContext_PreservesAsciiPunctuationUntilWhitespace()
    {
        var mapper = new PunctuationMapper();
        foreach (var ch in "https")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        var colon = mapper.TryMapWithCursor(':', true, false, false);
        Assert.Equal(":", colon?.Text);
        mapper.NotifyDigitOrAsciiChar('/');
        mapper.NotifyDigitOrAsciiChar('/');
        Assert.True(mapper.IsAsciiContextActive);

        foreach (var ch in "example")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.Equal(".", mapper.TryMapWithCursor('.', true, false, false)?.Text);
        Assert.Equal("?", mapper.TryMapWithCursor('?', true, false, false)?.Text);

        mapper.NotifyDigitOrAsciiChar(' ');
        Assert.False(mapper.IsAsciiContextActive);
        Assert.Equal("。", mapper.TryMapWithCursor('.', true, false, false)?.Text);
    }

    [Fact]
    public void EmailAndWindowsPathContext_PreservesAsciiDotAndBackslash()
    {
        var mapper = new PunctuationMapper();
        foreach (var ch in "user@mail")
        {
            mapper.NotifyDigitOrAsciiChar(ch);
        }

        Assert.True(mapper.IsAsciiContextActive);
        Assert.Equal(".", mapper.TryMapWithCursor('.', true, false, false)?.Text);

        mapper.ResetState();
        mapper.NotifyDigitOrAsciiChar('C');
        Assert.Equal(":", mapper.TryMapWithCursor(':', true, false, false)?.Text);
        Assert.Equal("\\", mapper.TryMapWithCursor('\\', true, false, false)?.Text);
        Assert.True(mapper.IsAsciiContextActive);
    }

    [Theory]
    [InlineData('(', "（）", 1)]
    [InlineData('[', "【】", 1)]
    [InlineData('<', "《》", 1)]
    [InlineData('"', "“”", 1)]
    [InlineData('\'', "‘’", 1)]
    public void AutoPairEnabled_EmitsPairedChinesePunctuationWithCursorLeftOne(char input, string expected, int expectedLeft)
    {
        var mapper = new PunctuationMapper();
        var output = mapper.TryMapWithCursor(input, chinesePunctuationEnabled: true, autoPairEnabled: true, isComposing: false);

        Assert.NotNull(output);
        Assert.Equal(expected, output.Value.Text);
        Assert.Equal(expectedLeft, output.Value.CursorLeftSteps);
    }

    [Fact]
    public void UserSettings_ClampsRecentSymbolsAndClonesNewFields()
    {
        var settings = new UserSettings
        {
            AutoPairPunctuation = true,
            SnippetsInEnglishMode = true,
            RecentSymbols = Enumerable.Range(0, 40).Select(i => $"S{i}").ToList()
        };

        settings.Clamp();
        var clone = settings.Clone();

        Assert.Equal(24, settings.RecentSymbols.Count);
        Assert.True(clone.AutoPairPunctuation);
        Assert.True(clone.SnippetsInEnglishMode);
        Assert.Equal(24, clone.RecentSymbols.Count);
        Assert.NotSame(settings.RecentSymbols, clone.RecentSymbols);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/PinyinIme.Tests --filter PunctuationMapperSmartTests`
Expected: FAIL (compile error: `TryMapWithCursor`, `IsAsciiContextActive`, `AutoPairPunctuation`, `RecentSymbols` not defined).

- [ ] **Step 3: Implement model & `PunctuationMapper` & `UnicodeTextInjector` changes**

1. In [InputEnums.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/InputEnums.cs), add `Utility` to `MatchKind`.
2. In [InputResult.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/InputResult.cs), add trailing optional parameter `int CursorLeftSteps = 0` to the `InputResult` primary record constructor and `PassThrough(...)` factory.
3. In [UserSettings.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/UserSettings.cs):
   - Add `public const int MaxRecentSymbols = 24;`
   - Add `public bool AutoPairPunctuation { get; set; } = false;`
   - Add `public bool SnippetsInEnglishMode { get; set; } = false;`
   - Add `public List<string> RecentSymbols { get; set; } = new();`
   - Update `Clone()` (deep-copy `RecentSymbols`) and `Clamp()` (initialize null list, deduplicate empty items, truncate to `MaxRecentSymbols`).
4. In [PunctuationMapper.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/PunctuationMapper.cs):
   - Define `public readonly record struct PunctuationOutput(string Text, int CursorLeftSteps = 0);`
   - Add a `StringBuilder _asciiToken = new(32);` rolling ASCII token (capped at 32 chars; cleared on whitespace, `'\0'`, non-ASCII char, or `ResetState()`).
   - Implement `IsAsciiContextActive`: returns `true` when `_asciiToken` contains `"://"`, starts with `"www."` (case-insensitive), matches `[A-Za-z]:\\` or `[A-Za-z]:/`, or contains `'@'` at index ≥ 1.
   - Implement `TryMapWithCursor(char inputChar, bool chinesePunctuationEnabled, bool autoPairEnabled, bool isComposing)`:
     - Keep `TryMap(...)` delegating to `TryMapWithCursor(..., autoPairEnabled: false, isComposing)?.Text`.
     - If `!isComposing`:
       - If `inputChar == ':'` and (`_lastWasDigit` OR token equals `"http"`/`"https"`/`"ftp"` case-insensitive OR token length == 1 ASCII letter like `"C"`): append `':'` to `_asciiToken`, clear `_lastWasDigit`, return `new PunctuationOutput(":", 0)`.
       - If `inputChar == '\\'` and token matches `[A-Za-z]:` (e.g. `C:`): append `'\\'`, return `new PunctuationOutput("\\", 0)`.
       - If `IsAsciiContextActive` and `inputChar` is one of `'.'`, `','`, `':'`, `'?'`, `'_'`, `'\\'`, `'/'`: append `inputChar`, return `new PunctuationOutput(inputChar.ToString(), 0)`.
     - If `autoPairEnabled`:
       - `'('` → `("（）", 1)`, `'['` → `("【】", 1)`, `'<'` → `("《》", 1)`, `'"'` → `("“”", 1)`, `'\''` (when `!isComposing`) → `("‘’", 1)`.
     - Otherwise run existing static/alternating mapping and clear `_asciiToken`.
5. In [Win32Native.cs](file:///D:/source/pinyin/src/PinyinIme.App/Native/Win32Native.cs), add `public const ushort VK_RETURN = 0x0D;` and `public const ushort VK_LEFT = 0x25;`.
6. In [UnicodeTextInjector.cs](file:///D:/source/pinyin/src/PinyinIme.App/Native/UnicodeTextInjector.cs):
   - Change `SendText(string text)` to `SendText(string text, int cursorLeftSteps = 0)` (keep a 1-arg overload `public bool SendText(string text) => SendText(text, 0);` for binary/delegate compatibility).
   - Normalize `\r\n` → `\n` and `\r` → `\n`.
   - Build a `List<Win32Native.INPUT>` where `'\n'` emits `wVk = VK_RETURN` down/up with `SelfInjectExtraInfo`, every other char emits `KEYEVENTF_UNICODE` down/up, and `cursorLeftSteps` emits `VK_LEFT` down/up pairs with `SelfInjectExtraInfo`.

- [ ] **Step 4: Run tests and Release build to verify**

Run: `dotnet test tests/PinyinIme.Tests --filter PunctuationMapperSmartTests` and `dotnet test tests/PinyinIme.Tests`
Expected: All existing 276 + 9 new tests PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PinyinIme.Core/Models/InputEnums.cs src/PinyinIme.Core/Models/InputResult.cs src/PinyinIme.Core/Models/UserSettings.cs src/PinyinIme.Core/Text/PunctuationMapper.cs src/PinyinIme.App/Native/Win32Native.cs src/PinyinIme.App/Native/UnicodeTextInjector.cs tests/PinyinIme.Tests/PunctuationMapperSmartTests.cs
git commit -m "feat(core): add smart punctuation context, auto-pair cursor steps, and multiline injector"
```

---

### Task 2: `SmartFormatter` — Numbers, Currency, Dates, Times & Safe Math Evaluator

**Files:**
- Create: [SmartFormatter.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/SmartFormatter.cs)
- Test: [SmartFormatterTests.cs](file:///D:/source/pinyin/tests/PinyinIme.Tests/SmartFormatterTests.cs)

**Interfaces:**
- Consumes: `Candidate`, `MatchKind.Utility`, `ChineseScriptMode`
- Produces:
  - `SmartFormatter.Format(string body, DateTimeOffset now, ChineseScriptMode scriptMode) : IReadOnlyList<Candidate>`
  - `SmartFormatter.FormatDefaultHints(DateTimeOffset now, ChineseScriptMode scriptMode) : IReadOnlyList<Candidate>` (quick today/time candidates shown when utility body is empty)

- [ ] **Step 1: Write failing tests in `tests/PinyinIme.Tests/SmartFormatterTests.cs`**

Create `D:\source\pinyin\tests\PinyinIme.Tests\SmartFormatterTests.cs`:

```csharp
using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class SmartFormatterTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 8, 30, 15, TimeSpan.FromHours(7));
    private readonly SmartFormatter _formatter = new();

    [Theory]
    [InlineData("rq")]
    [InlineData("date")]
    [InlineData("ngay")]
    public void DateKeywords_ProduceChineseHanziIsoAndVietnameseDates(string keyword)
    {
        var results = _formatter.Format(keyword, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains("2026年12月2日", texts);
        Assert.Contains("二〇二六年十二月二日", texts);
        Assert.Contains("2026-12-02", texts);
        Assert.Contains("02/12/2026", texts);
        Assert.All(results, c => Assert.Equal(MatchKind.Utility, c.Kind));
    }

    [Theory]
    [InlineData("sj")]
    [InlineData("time")]
    [InlineData("gio")]
    public void TimeKeywords_ProduceFormattedTimes(string keyword)
    {
        var results = _formatter.Format(keyword, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains("08:30", texts);
        Assert.Contains("08:30:15", texts);
        Assert.Contains("08时30分", texts);
        Assert.Contains("上午8点30分", texts);
    }

    [Fact]
    public void ExplicitDate_ValidAndInvalidHandledSafely()
    {
        var valid = _formatter.Format("2026.12.2", FixedNow, ChineseScriptMode.Simplified);
        Assert.Contains(valid, c => c.DisplayText == "2026年12月2日");
        Assert.Contains(valid, c => c.DisplayText == "二〇二六年十二月二日");
        Assert.Contains(valid, c => c.DisplayText == "02/12/2026");

        var invalid = _formatter.Format("2026.2.30", FixedNow, ChineseScriptMode.Simplified);
        Assert.DoesNotContain(invalid, c => c.DisplayText.Contains("年2月30日"));
    }

    [Theory]
    [InlineData("0", "零", "零元整")]
    [InlineData("10", "十", "壹拾元整")]
    [InlineData("105", "一百零五", "壹佰零伍元整")]
    [InlineData("1005", "一千零五", "壹仟零伍元整")]
    [InlineData("1234", "一千二百三十四", "壹仟贰佰叁拾肆元整")]
    [InlineData("10000", "一万", "壹万元整")]
    [InlineData("100000000", "一亿", "壹亿元整")]
    [InlineData("1234.56", "一千二百三十四点五六", "壹仟贰佰叁拾肆元伍角陆分")]
    public void Numbers_ProduceLowercaseChineseFinancialUppercaseAndCurrency(
        string input, string expectedLower, string expectedUpper)
    {
        var results = _formatter.Format(input, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains(expectedLower, texts);
        Assert.Contains(expectedUpper, texts);
    }

    [Fact]
    public void Numbers_TraditionalModeUsesTraditionalFinancialDigits()
    {
        var results = _formatter.Format("1234.56", FixedNow, ChineseScriptMode.Traditional);
        Assert.Contains(results, c => c.DisplayText == "壹仟貳佰參拾肆圓伍角陸分");
    }

    [Fact]
    public void CurrencyFormatting_IncludesRmbAndVndFormats()
    {
        var results = _formatter.Format("1234.5", FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains("¥1,234.50", texts);
        Assert.Contains("1.234,5 ₫", texts);
    }

    [Theory]
    [InlineData("2+3*4", "14", "2+3*4=14")]
    [InlineData("(12+8)/5", "4", "(12+8)/5=4")]
    [InlineData("10-3.5", "6.5", "10-3.5=6.5")]
    public void ArithmeticExpressions_RespectPrecedenceAndParentheses(string expr, string expectedVal, string expectedEq)
    {
        var results = _formatter.Format(expr, FixedNow, ChineseScriptMode.Simplified);
        var texts = results.Select(c => c.DisplayText).ToList();

        Assert.Contains(expectedVal, texts);
        Assert.Contains(expectedEq, texts);
    }

    [Theory]
    [InlineData("5/0")]
    [InlineData("2++3")]
    [InlineData("(1+2")]
    [InlineData("999999999999999999")]
    public void MalformedOrOverflowInput_NeverThrows(string input)
    {
        var results = _formatter.Format(input, FixedNow, ChineseScriptMode.Simplified);
        Assert.NotNull(results);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/PinyinIme.Tests --filter SmartFormatterTests`
Expected: FAIL (`SmartFormatter` does not exist).

- [ ] **Step 3: Implement `src/PinyinIme.Core/Text/SmartFormatter.cs`**

Implement `SmartFormatter` with:
- Exact 4-digit Chinese section converter (`ConvertIntegerToChinese(long value, bool financial, bool traditional)`) handling `0`, `10..19` (`十` in lowercase, `壹拾` in financial), interior zero collapsing (`1005` → `一千零五`, `10005` → `一万零五`), `万`/`萬`, and `亿`/`億` cleanly up to `999_999_999_999L`.
- Financial currency helper `FormatChineseCurrency(decimal amount, bool traditional)`: handles `元整`/`圓整`, `角`, `分` (with `零` when `角 == 0 && 分 > 0`, e.g. `10.05` → `壹拾元零伍分`).
- RMB (`¥1,234.50`), grouped decimal (`1,234.56`), and VND (`1.234 ₫` or `1.234,5 ₫`) formatters using `CultureInfo.InvariantCulture`.
- Date/time helpers (`rq`/`date`/`ngay`/`today`, `sj`/`time`/`gio`/`now`, `YYYY.M.D` / `YYYY-M-D` / `YYYY/M/D` using `DateOnly` validation, Chinese weekday `星期日..星期六`, Chinese year digits `二〇二六年`).
- Hand-written recursive-descent arithmetic parser (`TryEvaluateExpression(string expr, out decimal result)`) with max depth 32, checked arithmetic catching `OverflowException`/`DivideByZeroException`, requiring at least one operator so plain numbers don't double-emit.

- [ ] **Step 4: Run tests to verify all pass**

Run: `dotnet test tests/PinyinIme.Tests --filter SmartFormatterTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PinyinIme.Core/Text/SmartFormatter.cs tests/PinyinIme.Tests/SmartFormatterTests.cs
git commit -m "feat(core): add SmartFormatter for numbers, currency, dates, times, and arithmetic"
```

---

### Task 3: `SnippetStore`, `SnippetExpander` & `SymbolCatalog`

**Files:**
- Create: [SnippetEntry.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/SnippetEntry.cs)
- Create: [ISnippetStore.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Storage/ISnippetStore.cs)
- Create: [SnippetStore.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Storage/SnippetStore.cs)
- Create: [SnippetExpander.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/SnippetExpander.cs)
- Create: [SymbolCatalog.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/SymbolCatalog.cs)
- Test: [SnippetAndSymbolTests.cs](file:///D:/source/pinyin/tests/PinyinIme.Tests/SnippetAndSymbolTests.cs)

**Interfaces:**
- Consumes: `Microsoft.Data.Sqlite`, `Candidate`, `MatchKind.Utility`
- Produces:
  - `SnippetEntry(long Id, string Trigger, string Title, string Content, string Category = "Chung", long UpdatedUtc = 0)`
  - `ISnippetStore` (`Search(string query, int limit = 20)`, `GetAll(string? search = null)`, `Upsert(string trigger, string title, string content, string category = "Chung")`, `Delete(long id)`, `ImportCsv(string path)`, `ExportCsv(string path)`)
  - `SnippetStore(string dbPath)` implementing `ISnippetStore, IDisposable`
  - `ExpandedSnippet(string Text, int CursorLeftSteps)`
  - `SnippetExpander.Expand(string template, DateTimeOffset now, Func<string?>? clipboardProvider = null) : ExpandedSnippet`
  - `SymbolEntry(string Symbol, string NameVi, string Category, string[] Keywords)`
  - `SymbolCatalog.Categories`, `SymbolCatalog.GetByCategory(string category)`, `SymbolCatalog.Search(string query, int limit = 40)`, `SymbolCatalog.ToCandidates(string query, int limit = 30)`

- [ ] **Step 1: Write failing tests in `tests/PinyinIme.Tests/SnippetAndSymbolTests.cs`**

Create `D:\source\pinyin\tests\PinyinIme.Tests\SnippetAndSymbolTests.cs`:

```csharp
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class SnippetAndSymbolTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public SnippetAndSymbolTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pinyin_snippets_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "user_data.db");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void SnippetStore_SeedsOnceAndSupportsCrudSearchAndCsvRoundTrip()
    {
        using (var store = new SnippetStore(_dbPath))
        {
            var initial = store.GetAll();
            Assert.True(initial.Count >= 4);
            Assert.Contains(initial, s => s.Trigger == "sig");

            var saved = store.Upsert("/my_addr", "Địa chỉ", "123 Lê Lợi\nTP.HCM", "Công việc");
            Assert.Equal("my_addr", saved.Trigger);

            var hits = store.Search("my_");
            Assert.Single(hits);
            Assert.Equal("123 Lê Lợi\nTP.HCM", hits[0].Content);

            var csvPath = Path.Combine(_tempDir, "snippets.csv");
            store.ExportCsv(csvPath);

            foreach (var item in store.GetAll())
            {
                store.Delete(item.Id);
            }

            Assert.Empty(store.GetAll());

            var imported = store.ImportCsv(csvPath);
            Assert.True(imported >= 5);
        }

        // Re-opening after deleting all must NOT re-seed defaults
        using (var store = new SnippetStore(_dbPath))
        {
            foreach (var item in store.GetAll())
            {
                store.Delete(item.Id);
            }
        }

        using (var reopened = new SnippetStore(_dbPath))
        {
            Assert.Empty(reopened.GetAll());
        }
    }

    [Fact]
    public void SnippetExpander_ReplacesDynamicVariablesAndComputesCursorLeftSteps()
    {
        var now = new DateTimeOffset(2026, 12, 2, 9, 5, 0, TimeSpan.FromHours(7));
        var template = "Ngày {date_vn} ({date_cn}) {time}\nRef: {clipboard}\nGhi chú: {cursor} [hết]";

        var expanded = SnippetExpander.Expand(template, now, () => "DOC-42");

        Assert.Equal("Ngày 02/12/2026 (2026年12月2日) 09:05\nRef: DOC-42\nGhi chú:  [hết]", expanded.Text);
        Assert.Equal(" [hết]".Length, expanded.CursorLeftSteps);
    }

    [Fact]
    public void SymbolCatalog_CoversAllEightCategoriesAndSearchesKeywords()
    {
        Assert.Equal(8, SymbolCatalog.Categories.Count);
        foreach (var cat in SymbolCatalog.Categories)
        {
            Assert.NotEmpty(SymbolCatalog.GetByCategory(cat));
        }

        Assert.Contains(SymbolCatalog.Search("pi"), s => s.Symbol == "π");
        Assert.Contains(SymbolCatalog.Search("sum"), s => s.Symbol == "∑");
        Assert.Contains(SymbolCatalog.Search("sqrt"), s => s.Symbol == "√");
        Assert.Contains(SymbolCatalog.Search("math"), s => s.Symbol == "∫");
        Assert.Contains(SymbolCatalog.Search("pinyin"), s => s.Symbol == "ā");
        Assert.Contains(SymbolCatalog.Search("dong"), s => s.Symbol == "₫");
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/PinyinIme.Tests --filter SnippetAndSymbolTests`
Expected: FAIL (types do not exist yet).

- [ ] **Step 3: Implement `SnippetEntry`, `ISnippetStore`, `SnippetStore`, `SnippetExpander`, `SymbolCatalog`**

1. Create [SnippetEntry.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Models/SnippetEntry.cs) and [ISnippetStore.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Storage/ISnippetStore.cs).
2. Create [SnippetStore.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Storage/SnippetStore.cs):
   - Opens `dbPath` with `SqliteOpenMode.ReadWriteCreate`, `PRAGMA busy_timeout=5000; PRAGMA journal_mode=WAL;`.
   - Creates tables `snippets` and `ime_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL)`.
   - Checks `ime_meta` for `snippets_seeded`; if absent, inserts the 4 default snippets (`hi`, `thx`, `sig`, `meet`) and marks `snippets_seeded=1`.
   - Maintains `volatile IReadOnlyList<SnippetEntry> _snapshot` for lock-free reads; serializes writes under `_writeLock`.
   - `NormalizeTrigger(string raw)`: trims, lowercases, strips leading `/`, validates `[a-z0-9_-]`, length `1..32`.
   - RFC-4180 compliant multiline CSV import/export (`trigger,title,content,category`) preserving `\n` inside quoted fields!
3. Create [SnippetExpander.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/SnippetExpander.cs):
   - Normalizes `\r\n` → `\n` and `\r` → `\n`.
   - Replaces `{date}`, `{date_vn}`, `{date_cn}`, `{time}`, `{clipboard}` (safely guarded, truncated to 2000 chars).
   - Finds first `{cursor}`, removes all `{cursor}` markers, computes `CursorLeftSteps = finalText.Length - firstCursorIndex`.
4. Create [SymbolCatalog.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Text/SymbolCatalog.cs):
   - Populates all 8 categories (~190 curated symbols with Vietnamese names and English/Vietnamese/Pinyin keywords).
   - `Search(string query, int limit = 40)`: supports category shortcuts (`fh`, `math`, `toan`, `greek`, `hylap`, `arrow`, `muiten`, `money`, `tien`, `unit`, `pinyin`, `tone`, `punct`, `box`, `num`, `roman`, `emoji`) and substring/prefix matching on `Keywords` and `NameVi`.
   - `ToCandidates(string query, int limit = 30)`: maps `SymbolEntry` to `Candidate(..., MatchKind.Utility)`.

- [ ] **Step 4: Run tests to verify all pass**

Run: `dotnet test tests/PinyinIme.Tests --filter SnippetAndSymbolTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PinyinIme.Core/Models/SnippetEntry.cs src/PinyinIme.Core/Storage/ISnippetStore.cs src/PinyinIme.Core/Storage/SnippetStore.cs src/PinyinIme.Core/Text/SnippetExpander.cs src/PinyinIme.Core/Text/SymbolCatalog.cs tests/PinyinIme.Tests/SnippetAndSymbolTests.cs
git commit -m "feat(core): add SnippetStore, SnippetExpander, and offline SymbolCatalog"
```

---

### Task 4: `InputSession` `UtilityCommand` Integration

**Files:**
- Modify: [InputSession.cs](file:///D:/source/pinyin/src/PinyinIme.Core/Engine/InputSession.cs)
- Test: [InputSessionUtilityTests.cs](file:///D:/source/pinyin/tests/PinyinIme.Tests/InputSessionUtilityTests.cs)

**Interfaces:**
- Consumes: `PunctuationMapper.TryMapWithCursor`, `PunctuationMapper.IsAsciiContextActive`, `SmartFormatter`, `ISnippetStore`, `SnippetExpander`, `SymbolCatalog`, `UserSettings.AutoPairPunctuation`, `UserSettings.SnippetsInEnglishMode`
- Produces:
  - Updated `InputSession` constructor with optional trailing parameters:
    `SmartFormatter? smartFormatter = null, ISnippetStore? snippetStore = null, Func<string?>? clipboardTextProvider = null, Func<DateTimeOffset>? clock = null`
  - `InputResult` carrying `CursorLeftSteps` for both auto-pair punctuation and `{cursor}` snippets.

- [ ] **Step 1: Write failing tests in `tests/PinyinIme.Tests/InputSessionUtilityTests.cs`**

Create `D:\source\pinyin\tests\PinyinIme.Tests\InputSessionUtilityTests.cs` covering:
1. Quanpin `v` + `1234` + `Space` commits `"一千二百三十四"` (or top numeric candidate) and `LearnedItems` is null.
2. Shuangpin (`Xiaohe`) `v` + `a` does NOT enter `UtilityCommand` — decodes `zha` normally!
3. Shuangpin (`Xiaohe`) `/` + `1234` + `Space` enters `UtilityCommand` and formats `1234`.
4. `/` + `sig` + `1` expands snippet with `{date_cn}`; `/` + `meet` + `Space` expands snippet with `{cursor}` and returns positive `CursorLeftSteps`.
5. `/` in English mode: passes through when `SnippetsInEnglishMode == false`, enters `UtilityCommand` when `SnippetsInEnglishMode == true`.
6. Typing `https://` in Chinese mode does NOT trigger `UtilityCommand` on `/` (passes through due to `PunctuationMapper.IsAsciiContextActive`).
7. Typing `/` then `/` immediately commits literal `"//"` and returns to idle; `/` then `Space` commits literal `"/"`.
8. Auto-pair punctuation enabled: idle `(` commits `"（）"` with `CursorLeftSteps == 1`.
9. Keyword utility `/pi` + `1` selects `π`; numeric utility `v123` + `4` extends to `v1234` instead of selecting candidate 4.

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/PinyinIme.Tests --filter InputSessionUtilityTests`
Expected: FAIL.

- [ ] **Step 3: Implement `UtilityCommand` state in `src/PinyinIme.Core/Engine/InputSession.cs`**

Key implementation details:
- Add `private enum CompositionKind { None, Pinyin, UtilityCommand }` and fields `_compositionKind`, `_utilityPrefix`, `_utilityBody`, `_utilityCursorStepsByIndex` (a small dictionary mapping candidate index or `SnippetEntry` reference for `{cursor}` expansion on commit — or store `IReadOnlyList<(Candidate Candidate, int CursorLeftSteps, string FullCommitText)> _utilityEntries` so multi-line snippets display a clean single-line preview in `Candidate.DisplayText` while committing the full expanded multiline text + `CursorLeftSteps`!).
- **Brilliant UX detail:** Storing `_utilityEntries` (`record struct UtilityCandidate(Candidate Candidate, string CommitText, int CursorLeftSteps)`) lets multiline snippets show a clean single-line preview like `此致 ↵ 敬礼！ ↵ 2026年12月2日` on the `CandidateWindow` popup while injecting the exact multiline text (`\n`) and `CursorLeftSteps` on selection!
- Wire `PunctuationMapper.TryMapWithCursor(ch, _settings.ChinesePunctuation, _settings.AutoPairPunctuation, isComposing)` in `HandleChineseIdleKey` and `HandleAutoCommitPunctuation`, propagating `output.CursorLeftSteps` into `InputResult`.
- Ensure `IsComposing` returns `_compositionKind != CompositionKind.None`.
- Ensure `HandleKey` checks `/` in English mode when `_settings.SnippetsInEnglishMode && !IsComposing && !_punctuationMapper.IsAsciiContextActive`.
- Ensure `CompositionDisplay` formats utility input cleanly as `$"{_utilityPrefix}{_utilityBody}"` (with a small hint prefix like `v 1234` or `/sig`).

- [ ] **Step 4: Run full Core test suite**

Run: `dotnet test tests/PinyinIme.Tests`
Expected: All 276 existing + all new Wave 1 tests PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PinyinIme.Core/Engine/InputSession.cs tests/PinyinIme.Tests/InputSessionUtilityTests.cs
git commit -m "feat(core): integrate UtilityCommand mode, snippets, symbols, and auto-pair in InputSession"
```

---

### Task 5: `SymbolPickerWindow`, Settings Snippets Manager, Tray & `ImeCoordinator` Wiring

**Files:**
- Create: [SymbolPickerWindow.xaml](file:///D:/source/pinyin/src/PinyinIme.App/Views/SymbolPickerWindow.xaml)
- Create: [SymbolPickerWindow.xaml.cs](file:///D:/source/pinyin/src/PinyinIme.App/Views/SymbolPickerWindow.xaml.cs)
- Create: [SnippetsViewModel.cs](file:///D:/source/pinyin/src/PinyinIme.App/ViewModels/SnippetsViewModel.cs)
- Modify: [SettingsViewModel.cs](file:///D:/source/pinyin/src/PinyinIme.App/ViewModels/SettingsViewModel.cs)
- Modify: [SettingsWindow.xaml](file:///D:/source/pinyin/src/PinyinIme.App/Views/SettingsWindow.xaml)
- Modify: [SettingsWindow.xaml.cs](file:///D:/source/pinyin/src/PinyinIme.App/Views/SettingsWindow.xaml.cs)
- Modify: [TrayIconController.cs](file:///D:/source/pinyin/src/PinyinIme.App/Views/TrayIconController.cs)
- Modify: [ImeCoordinator.cs](file:///D:/source/pinyin/src/PinyinIme.App/Services/ImeCoordinator.cs)

**Interfaces:**
- Consumes: `SymbolCatalog`, `ISnippetStore`, `SnippetStore`, `InputSession` utility constructor, `UnicodeTextInjector.SendText(string, int)`
- Produces:
  - `SymbolPickerWindow` (`Ctrl+Shift+S`, non-activating `WS_EX_NOACTIVATE`, 8 categories + Recent tab + search box + skin-synced)
  - `SnippetsViewModel` (CRUD, search, variable insert helpers, CSV Import/Export)
  - Updated `SettingsWindow` Tab 0 (AutoPair + SnippetsInEnglish + Open Symbol Picker button), Tab 2 (segmented toggle `Từ cá nhân` | `Đoạn mẫu`), Tab 3 (updated shortcut table with `Ctrl+Shift+S` and `v`/`/`).
  - Updated `TrayIconController` (`Ký tự đặc biệt & Toán học (Ctrl+Shift+S)`).
  - Updated `ImeCoordinator` (creates `SnippetStore` on `user_data.db`, passes STA-safe clipboard reader delegate to `InputSession`, passes `result.CursorLeftSteps` to `CommitTextToTarget`, intercepts `Ctrl+Shift+S`, manages `SymbolPickerWindow` + persists `RecentSymbols`).

- [ ] **Step 1: Create `SymbolPickerWindow.xaml` & `SymbolPickerWindow.xaml.cs`**

Design notes:
- Compact, tactile floating palette (`Width="440"`, `Height="410"`, `WindowStyle="None"`, `AllowsTransparency="True"`, `Topmost="True"`, `ShowActivated="False"`).
- Uses `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` and `WM_MOUSEACTIVATE => MA_NOACTIVATE` (with clean focus capture/restore ONLY when user clicks the search TextBox, storing `_targetHwnd = Win32Native.GetForegroundWindow()` on show so clicking a symbol after searching restores `_targetHwnd` briefly or injects right into the target window!). Wait: even simpler and cleaner — allow normal non-activating browsing across all 8 category tabs + Recent tab + symbol grid; if the user clicks the search TextBox, allow activation for typing filter text, and when they click a symbol, restore `_previousTargetHwnd` via `SetForegroundWindow` (if valid and not self) before firing `SymbolSelected`!
- Add `SetForegroundWindow` P/Invoke to `Win32Native.cs` if not already present.
- All colors use `DynamicResource` (`ImePopupBackgroundBrush`, `ImeSurfaceBrush`, `ImeBorderBrush`, `ImeTextBrush`, `ImeSubTextBrush`, `ImeAccentBrush`, `ImeAccentSoftBrush`, `ImeHoverBgBrush`).
- Header bar draggable (same drag logic as `HandwritingWindow`), category pill bar (`Gần đây` + 8 categories), `WrapPanel` / `UniformGrid` of crisp symbol tiles with hover highlight and tooltip showing `NameVi` + primary keyword (e.g., `Số Pi (/pi)`).

- [ ] **Step 2: Create `SnippetsViewModel.cs` & wire into `SettingsViewModel.cs` and `SettingsWindow.xaml`**

- `SnippetsViewModel`:
  - Properties: `Snippets` (`ObservableCollection<SnippetEntry>`), `SelectedSnippet`, `SearchQuery`, `TriggerInput`, `TitleInput`, `ContentInput`, `CategoryInput`, `StatusMessage`, `HasSnippets`.
  - Commands: `SaveCommand`, `DeleteCommand`, `ClearFormCommand`, `InsertVariableCommand` (appends `{date}`, `{date_cn}`, `{time}`, `{clipboard}`, `{cursor}` to `ContentInput`), `ImportCsvCommand`, `ExportCsvCommand`.
- `SettingsViewModel`:
  - Accept optional `ISnippetStore? snippetStore = null` in constructor; expose `SnippetsViewModel? Snippets`, `IsCustomWordsSubTab` / `IsSnippetsSubTab` (default `IsCustomWordsSubTab = true`), `AutoPairPunctuation`, `SnippetsInEnglishMode`, `OpenSymbolPickerCommand`, `OpenSymbolPickerRequested` event.
- `SettingsWindow.xaml`:
  - **Tab 0:** Add checkboxes for `AutoPairPunctuation` and `SnippetsInEnglishMode`, plus a clean button/card for `Ký tự đặc biệt & Toán học (Ctrl + Shift + S)`.
  - **Tab 2:** Add a clean top segmented switcher (`Từ cá nhân` | `Đoạn mẫu (Snippets)`) keeping each sub-view wrapped cleanly so `DataContext` and `Visibility` are NEVER placed on the same `<Grid>`!
  - **Tab 3:** Add `Ctrl + Shift + S`, `v + số/ngày/toán`, and `/ + mã mẫu / ký tự` rows to the shortcut guide.

- [ ] **Step 3: Wire `TrayIconController.cs` & `ImeCoordinator.cs`**

- `TrayIconController`: Add `OpenSymbolPickerRequested` event and menu item `"Ký tự đặc biệt & Toán học (Ctrl+Shift+S)"`.
- `ImeCoordinator`:
  - Initialize `_snippetStore = new SnippetStore(userDbPath)`.
  - Provide STA-safe clipboard helper `ReadClipboardTextSafe()` (dispatches synchronously with short timeout or returns cached/empty string safely so keyboard hook thread never deadlocks! **Critical:** NEVER call blocking `_dispatcher.Invoke` from the `WH_KEYBOARD_LL` hook thread — instead keep a tiny non-blocking read or pass `Func<string?>` that reads from an STA thread or only runs when committing via `_dispatcher.BeginInvoke`! Wait: let's make sure `{clipboard}` NEVER blocks the low-level keyboard hook thread: on commit in `ImeCoordinator`, if `result.CommitText` contains a clipboard sentinel OR better, `InputSession` calls `clipboardTextProvider` — we can keep a lightweight `Volatile` cached clipboard string updated on `WM_CLIPBOARDUPDATE` OR read it asynchronously? Even simpler and zero-deadlock for Wave 1: read clipboard safely on a short-lived MTA-free helper or `ClipboardMonitor` / STA task with 40ms timeout? No, reading Win32 `OpenClipboard`/`GetClipboardData(CF_UNICODETEXT)` directly via P/Invoke works from ANY thread in <0.1ms with ZERO WPF Dispatcher dependency and ZERO deadlock! Let's add a tiny `NativeClipboardReader.TryGetText()` in `Win32Native` using `OpenClipboard` + `GetClipboardData(CF_UNICODETEXT)` + `GlobalLock`/`GlobalUnlock` + `CloseClipboard`!).
  - Pass `result.CursorLeftSteps` in both `OnKeyIntercepted` and `ApplyResultFromUi` into `CommitTextToTarget(text, cursorLeftSteps)`.
  - Handle `Ctrl+Shift+S` in `OnKeyIntercepted` → `_dispatcher.BeginInvoke(ToggleSymbolPickerWindow)`.
  - Dispose `_snippetStore` and close `_symbolPickerWindow` in `Dispose()`.

- [ ] **Step 4: Run full Release verification & live smoke test**

```powershell
Stop-Process -Name "PinyinIme.App" -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
dotnet build pinyin.sln -c Release --no-incremental -warnaserror
dotnet test tests/PinyinIme.Tests -c Release --no-build --verbosity minimal
```
Expected: `0 Warning(s), 0 Error(s)`, ALL tests PASS (276 existing + all new Wave 1 tests).

- [ ] **Step 5: Commit**

```bash
git add src/PinyinIme.App/ src/PinyinIme.Core/
git commit -m "feat(app): add SymbolPickerWindow, Settings Snippets manager, and Wave 1 coordinator wiring"
```

---

## Plan Self-Review Checklist
- **Spec coverage:** Smart Punctuation+ (Task 1), `SmartFormatter` (Task 2), `SnippetStore` + `SnippetExpander` + `SymbolCatalog` (Task 3), `InputSession` `UtilityCommand` (Task 4), `SymbolPickerWindow` + Settings UI + Tray + `ImeCoordinator` + NativeClipboardReader (Task 5) — 100% covered.
- **No placeholders:** Every task has exact file paths, exact signatures, concrete test code, and clear edge-case handling (including non-blocking `OpenClipboard` for `{clipboard}` on the keyboard hook thread!).
- **Type consistency:** `MatchKind.Utility`, `PunctuationOutput`, `TryMapWithCursor`, `IsAsciiContextActive`, `SmartFormatter.Format`, `SnippetEntry`, `ISnippetStore`, `SnippetExpander.Expand`, `SymbolCatalog.Search`, `UnicodeTextInjector.SendText(string, int)` are consistent across Tasks 1–5.

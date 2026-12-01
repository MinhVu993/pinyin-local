# Pinyin Việt IME Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build **Pinyin Việt IME**, a lightweight 100% offline Windows system-wide Chinese Pinyin-to-Hanzi IME in C# WPF (.NET 8) tailored for Vietnamese learners, featuring a global keyboard hook, floating non-activating candidate window (Learning & Compact modes, Light/Dark themes), Viterbi sentence building, initial-consonant abbreviations, user frequency learning, custom dictionary management, Simplified/Traditional OpenCC conversion, and smart Chinese punctuation.

**Architecture:** The solution (`pinyin.sln`) separates pure testable IME logic (`PinyinIme.Core`, `net8.0`) from Windows OS integration and WPF presentation (`PinyinIme.App`, `net8.0-windows`). A one-time Python build tool (`tools/build_dict.py`) compiles open-source Rime-Ice, CVDICT, and Hán-Việt wordlists into a pre-indexed read-only SQLite database (`data/pinyin_dict.db`), while user frequency learning and custom words persist in `%AppData%\PinyinIme\user_data.db`. Every keystroke passes through `KeyboardHookService` (`WH_KEYBOARD_LL`, ignoring `LLKHF_INJECTED` and `0x5059494D` self-injection events) into `InputSession`, emitting UI updates asynchronously to `CandidateWindow` (`WS_EX_NOACTIVATE`) and Unicode commits via `SendInput`.

**Architecture Diagram:**

```mermaid
flowchart TD
    subgraph Native["PinyinIme.App / Native"]
        HOOK["KeyboardHookService (WH_KEYBOARD_LL)"]
        FOCUS["MouseFocusMonitor (WinEvent + MouseHook)"]
        CARET["CaretLocator (UIA -> GUIThreadInfo -> Fallback)"]
        INJECT["UnicodeTextInjector (SendInput + PYIM Tag)"]
    end

    subgraph Core["PinyinIme.Core (net8.0)"]
        SESSION["InputSession (State Machine)"]
        SEG["SyllableSegmenter + PinyinTable + ToneConverter"]
        ENGINE["CandidateEngine + SentenceBuilder (DAG/Viterbi)"]
        DICT["DictionaryRepository (pinyin_dict.db + LRU Cache)"]
        USER["UserLexiconStore (user_data.db)"]
        TEXT["ScriptConverter (OpenccNetLib) + PunctuationMapper"]
    end

    subgraph UI["PinyinIme.App / WPF UI & Services"]
        COORD["ImeCoordinator + Async Learning Channel"]
        POPUP["CandidateWindow (Learning/Compact, Light/Dark)"]
        TRAY["TrayIconController (NotifyIcon)"]
        SETTINGS["SettingsWindow (4 Tabs + Live Preview)"]
    end

    HOOK --> COORD
    FOCUS --> COORD
    COORD --> SESSION
    SESSION --> SEG
    SEG --> ENGINE
    ENGINE --> DICT
    ENGINE --> USER
    ENGINE --> TEXT
    SESSION --> TEXT
    COORD --> CARET
    CARET --> POPUP
    COORD --> INJECT
    COORD --> TRAY
    TRAY --> SETTINGS
    SETTINGS --> USER
```

**Tech Stack:** .NET 8 (`net8.0`, `net8.0-windows`), C# 12, WPF + `System.Windows.Forms.NotifyIcon`, `Microsoft.Data.Sqlite`, `OpenccNetLib`, xUnit, Python 3.13 (offline dictionary builder only).

## Global Constraints

- Target frameworks: `net8.0` for `PinyinIme.Core` and `PinyinIme.Tests`; `net8.0-windows` with `<UseWPF>true</UseWPF>` and `<UseWindowsForms>true</UseWindowsForms>` for `PinyinIme.App`.
- `PinyinIme.Core` MUST NOT reference WPF, WinForms, or Win32 P/Invoke APIs — 100% unit-testable pure C#.
- Nullable reference types enabled (`<Nullable>enable</Nullable>`) and zero compiler errors across all projects.
- Self-injection magic tag MUST be `0x5059494D` (`"PYIM"`); `KeyboardHookService` MUST immediately call `CallNextHookEx` for any event with `LLKHF_INJECTED` or `dwExtraInfo == 0x5059494D`.
- `WH_KEYBOARD_LL` callback MUST stay lightweight (`< 15ms`): never perform UI rendering, UI Automation caret queries, or SQLite writes synchronously inside the hook callback — dispatch UI/caret via `Dispatcher.BeginInvoke` and learning writes via a background `Channel<LearningEvent>`.
- `CandidateWindow` MUST set `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` and `ShowActivated="False"` so it never steals keyboard focus from the target application.
- Single-instance synchronization MUST use `Local\PinyinVietIme_SingleInstance` (`Mutex`) and `Local\PinyinVietIme_ShowSettings` (`EventWaitHandle`).
- All SQLite schemas, index names, and scoring formulas MUST match [2026-12-01-pinyin-ime-design.md](file:///D:/source/pinyin/docs/superpowers/specs/2026-12-01-pinyin-ime-design.md).
- Tests MUST NOT depend on internet access; `PinyinIme.Tests` uses deterministic local SQLite fixtures (and validates `data/pinyin_dict.db` when present).

---

### Task 1: Solution Scaffolding, Core Domain Models & Offline Dictionary Builder

**Files:**
- Delete: `Form1.cs`, `Form1.Designer.cs`, `Form1.resx`, `Program.cs`, `pinyin.csproj`, `pinyin.csproj.user`
- Modify: `pinyin.sln`
- Create: `src/PinyinIme.Core/PinyinIme.Core.csproj`
- Create: `src/PinyinIme.Core/Models/InputEnums.cs`
- Create: `src/PinyinIme.Core/Models/DomainModels.cs`
- Create: `src/PinyinIme.Core/Models/UserSettings.cs`
- Create: `src/PinyinIme.Core/Models/ImeKeyEvent.cs`
- Create: `src/PinyinIme.Core/Models/InputResult.cs`
- Create: `src/PinyinIme.App/PinyinIme.App.csproj`
- Create: `src/PinyinIme.App/App.xaml`
- Create: `src/PinyinIme.App/App.xaml.cs`
- Create: `tests/PinyinIme.Tests/PinyinIme.Tests.csproj`
- Create: `tools/build_dict.py`
- Generate: `data/pinyin_dict.db`
- Test: `tests/PinyinIme.Tests/DictionarySchemaTests.cs`

**Interfaces:**
- Consumes: Design spec §2, §3.3
- Produces:
  - Solution layout (`PinyinIme.Core`, `PinyinIme.App`, `PinyinIme.Tests`)
  - Shared domain records/enums: `InputLanguageMode`, `ChineseScriptMode`, `CandidateDisplayMode`, `ThemePreference`, `MatchKind`, `ImeKey`, `Candidate`, `CustomWord`, `UserFreqEntry`, `DictEntry`, `CharReading`, `SyllableToken`, `SegmentationPath`, `UserSettings`, `ImeKeyEvent`, `InputResult`
  - Compiled offline SQLite database `data/pinyin_dict.db` with `entries` and `char_readings` tables & required indexes

- [ ] **Step 1: Replace blank WinForms scaffold with 3-project .NET 8 solution**

Remove the empty WinForms template files (`Form1.cs`, `Form1.Designer.cs`, `Form1.resx`, `Program.cs`, `pinyin.csproj`, `pinyin.csproj.user`), create `src/PinyinIme.Core/PinyinIme.Core.csproj` (`net8.0`, packages `Microsoft.Data.Sqlite` and `OpenccNetLib`), `src/PinyinIme.App/PinyinIme.App.csproj` (`net8.0-windows`, `UseWPF=true`, `UseWindowsForms=true`, copies `../../data/pinyin_dict.db` to `data/pinyin_dict.db` if present), minimal `App.xaml`/`App.xaml.cs`, and `tests/PinyinIme.Tests/PinyinIme.Tests.csproj` (`net8.0`, xUnit), and rebuild `pinyin.sln` referencing all 3 projects.

```xml
<!-- src/PinyinIme.Core/PinyinIme.Core.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Data.Sqlite" Version="8.0.11" />
    <PackageReference Include="OpenccNetLib" Version="1.6.1" />
  </ItemGroup>
</Project>
```

```xml
<!-- src/PinyinIme.App/PinyinIme.App.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net8.0-windows</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <UseWPF>true</UseWPF>
    <UseWindowsForms>true</UseWindowsForms>
    <ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\PinyinIme.Core\PinyinIme.Core.csproj" />
  </ItemGroup>
  <ItemGroup>
    <Content Include="..\..\data\pinyin_dict.db" Link="data\pinyin_dict.db" CopyToOutputDirectory="PreserveNewest" Condition="Exists('..\..\data\pinyin_dict.db')" />
  </ItemGroup>
</Project>
```

*(If `OpenccNetLib` latest version on NuGet differs from `1.6.1`, install with `dotnet add src/PinyinIme.Core package OpenccNetLib` so NuGet pins the exact available version.)*

- [ ] **Step 2: Create Core domain models (`src/PinyinIme.Core/Models/*.cs`)**

Create `InputEnums.cs`, `DomainModels.cs`, `UserSettings.cs`, `ImeKeyEvent.cs`, and `InputResult.cs` with exact types:
- `InputEnums.cs`: `InputLanguageMode { English, Chinese }`, `ChineseScriptMode { Simplified, Traditional }`, `CandidateDisplayMode { Learning, Compact }`, `ThemePreference { System, Light, Dark }`, `MatchKind { CustomWord, ExactFull, ViterbiSentence, ExactAbbreviation, Prefix, SingleChar }`, `ImeKey` enum (`A`..`Z`, `D0`..`D9`, `Space`, `Enter`, `Escape`, `Backspace`, `Up`, `Down`, `Left`, `Right`, `PageUp`, `PageDown`, `Minus`, `Equals`, `Apostrophe`, `Comma`, `Period`, `Slash`, `Semicolon`, `OpenBracket`, `CloseBracket`, `Backslash`, `Shift`, `Other`).
- `DomainModels.cs`:
  ```csharp
  namespace PinyinIme.Core.Models;

  public sealed record Candidate(
      string SimplifiedText,
      string DisplayText,
      string PinyinPlain,
      string PinyinTone,
      string HanViet,
      string MeaningVi,
      int ConsumedSyllables,
      double Score,
      MatchKind Kind);

  public sealed record CustomWord(
      long Id,
      string PinyinPlain,
      string Phrase,
      string HanViet,
      string MeaningVi,
      int Priority = 100);

  public sealed record UserFreqEntry(
      string Phrase,
      string PinyinPlain,
      int UseCount,
      long LastUsedUtc);

  public sealed record DictEntry(
      string Simplified,
      string PinyinPlain,
      string PinyinTone,
      string Initials,
      int CharLen,
      int Freq,
      string HanViet,
      string MeaningVi);

  public sealed record CharReading(
      string Char,
      string PinyinPlain,
      string PinyinTone,
      string HanViet,
      string MeaningVi,
      int Freq);

  public sealed record SyllableToken(
      string Text,
      bool IsInitialOnly,
      int StartIndex,
      int Length);

  public sealed record SegmentationPath(
      IReadOnlyList<SyllableToken> Tokens,
      int FullSyllableCount);
  ```
- `UserSettings.cs`: Properties with sensible defaults matching spec (`ScriptMode = Simplified`, `DisplayMode = Learning`, `Theme = System`, `ChinesePunctuation = true`, `EnableLearning = true`, `ShiftToggleEnabled = true`, `StartWithWindows = false`, `ShowPinyinTone = true`, `ShowHanViet = true`, `ShowVietnameseMeaning = true`, `ShowCompactFooterGloss = true`, `FontSize = 16`, `PageSize = 5`, `ManualAnchorX = null`, `ManualAnchorY = null`), plus `Clone()` and `Clamp()` (`FontSize` clamped `12..24`, `PageSize` clamped `5..9`).
- `ImeKeyEvent.cs` & `InputResult.cs`: Exact immutable records matching spec §2.

- [ ] **Step 3: Write failing test `tests/PinyinIme.Tests/DictionarySchemaTests.cs`**

```csharp
using Microsoft.Data.Sqlite;
using Xunit;

namespace PinyinIme.Tests;

public sealed class DictionarySchemaTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "pinyin.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Cannot locate repo root");
    }

    [Fact]
    public void CompiledDictionary_ExistsAndContainsRequiredTablesIndexesAndCoreEntries()
    {
        var dbPath = Path.Combine(FindRepoRoot(), "data", "pinyin_dict.db");
        Assert.True(File.Exists(dbPath), $"Expected compiled dictionary at {dbPath}");

        using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
        conn.Open();

        // Check indexes exist
        using var idxCmd = conn.CreateCommand();
        idxCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='index'";
        var indexes = new HashSet<string>();
        using (var r = idxCmd.ExecuteReader())
            while (r.Read()) indexes.Add(r.GetString(0));

        Assert.Contains("idx_entries_pinyin", indexes);
        Assert.Contains("idx_entries_initials", indexes);
        Assert.Contains("idx_entries_text", indexes);
        Assert.Contains("idx_char_pinyin", indexes);

        // Verify key phrases & Vietnamese annotations
        using var qCmd = conn.CreateCommand();
        qCmd.CommandText = "SELECT simplified, pinyin_tone, initials, hanviet, meaning_vi FROM entries WHERE pinyin_plain = 'ni hao' AND simplified = '你好' LIMIT 1";
        using var reader = qCmd.ExecuteReader();
        Assert.True(reader.Read(), "Missing '你好' entry");
        Assert.Equal("nǐ hǎo", reader.GetString(1));
        Assert.Equal("n h", reader.GetString(2));
        Assert.False(string.IsNullOrWhiteSpace(reader.GetString(3)), "Missing Han-Viet for 你好");
        Assert.False(string.IsNullOrWhiteSpace(reader.GetString(4)), "Missing Vietnamese meaning for 你好");
    }
}
```

- [ ] **Step 4: Run test to verify RED**

Run: `dotnet test tests/PinyinIme.Tests --filter DictionarySchemaTests`
Expected: FAIL because `data/pinyin_dict.db` does not exist yet.

- [ ] **Step 5: Implement `tools/build_dict.py` and compile `data/pinyin_dict.db`**

Write `tools/build_dict.py` (Python 3 stdlib only: `urllib.request`, `sqlite3`, `csv`, `ast`, `re`, `pathlib`, `argparse`) that:
1. Downloads (caching in `tools/raw_data/`) the 4 verified open-source files:
   - `https://raw.githubusercontent.com/iDvel/rime-ice/main/cn_dicts/8105.dict.yaml`
   - `https://raw.githubusercontent.com/iDvel/rime-ice/main/cn_dicts/base.dict.yaml`
   - `https://raw.githubusercontent.com/ph0ngp/CVDICT/main/CVDICT.u8`
   - `https://raw.githubusercontent.com/ph0ngp/hanviet-pinyin-wordlist/main/hanviet.csv`
2. Parses `CVDICT.u8` lines (`Trad Simp [pin1 yin1] /meaning1/meaning2/`):
   - Builds Traditional→Simplified char map (from single-char and aligned multi-char pairs).
   - Converts numbered Pinyin (`ni3 hao3`, `lu:4` / `lv4`, `r5`) → `pinyin_plain` (`ni hao`, `lv`), `pinyin_tone` (`nǐ hǎo`, `lǜ`), and `initials` (`n h`, `l` using `zh/ch/sh` detection or first letter).
   - Cleans Vietnamese meanings: strips CEDICT cross-refs like `(CL:...)`, takes first 1–2 concise glosses, trims to `<= 45` chars cleanly on word boundaries.
3. Parses `hanviet.csv` (`char,hanviet,pinyin`, where `hanviet` is Python list literal parsed via `ast.literal_eval`):
   - Maps both Traditional char AND its Simplified counterpart (from CVDICT) to `(char, pinyin_plain) -> hanviet` and fallback `char -> best_hanviet`.
4. Parses Rime-Ice `8105.dict.yaml` (single chars) and `base.dict.yaml` (phrases, skipping YAML header up to `...`):
   - Merges Rime-Ice frequencies with CVDICT phrases/meanings/toned-pinyin and synthesizes `hanviet` (per-char lookup joined by space) and `pinyin_tone` (per-char best reading fallback when a Rime phrase isn't directly in CVDICT).
   - Filters out non-Chinese junk/digits-only entries, deduplicates by `(simplified, pinyin_plain)` keeping highest frequency and richest metadata.
5. Writes `data/pinyin_dict.db` with exact SQLite schema & indexes from Spec §3.3, runs `ANALYZE; VACUUM;`.

Run: `python tools/build_dict.py`
Expected: Creates `data/pinyin_dict.db` (tens of thousands of modern phrases + 8,105+ chars with frequencies, tone-marked Pinyin, Hán-Việt, and Vietnamese meanings) with exit code 0.

- [ ] **Step 6: Run test & build to verify GREEN, then commit**

Run: `dotnet build pinyin.sln && dotnet test tests/PinyinIme.Tests`
Expected: Build 0 errors, `DictionarySchemaTests` PASS.

Commit:
```bash
git add -A
git commit -m "feat: scaffold .NET 8 solution, core models, and offline dictionary builder"
```

---

### Task 2: Pinyin Syllable Table, Tone Converter & DP Syllable Segmenter

**Files:**
- Create: `src/PinyinIme.Core/Pinyin/PinyinTable.cs`
- Create: `src/PinyinIme.Core/Pinyin/ToneConverter.cs`
- Create: `src/PinyinIme.Core/Pinyin/SyllableSegmenter.cs`
- Test: `tests/PinyinIme.Tests/SyllableSegmenterTests.cs`

**Interfaces:**
- Consumes: `SyllableToken`, `SegmentationPath` from `PinyinIme.Core.Models`
- Produces:
  - `PinyinTable.IsValidSyllable(string s)`, `PinyinTable.IsValidInitial(string s)`, `PinyinTable.NormalizeSyllable(string s)`, `PinyinTable.GetInitial(string syllable)`
  - `ToneConverter.NumberedToTone(string numberedSyllable)`, `ToneConverter.NumberedPhraseToTone(string numberedPhrase)`, `ToneConverter.StripToneToPlain(string toneOrNumbered)`
  - `SyllableSegmenter.Segment(string rawInput, int maxPaths = 4) -> IReadOnlyList<SegmentationPath>`
  - `SyllableSegmenter.FormatForDisplay(string rawInput, SegmentationPath? bestPath) -> string`

- [ ] **Step 1: Write failing tests in `tests/PinyinIme.Tests/SyllableSegmenterTests.cs`**

Test all required behaviors:
- `Segment("nihao")` → top path `["ni", "hao"]` (2 full syllables)
- `Segment("woxiangqubeijing")` → top path `["wo", "xiang", "qu", "bei", "jing"]`
- `Segment("lvse")` & `Segment("nvren")` → `["lv", "se"]`, `["nv", "ren"]`
- `Segment("xi'an")` → `["xi", "an"]` (NOT `["xian"]`) vs `Segment("xian")` → `["xian"]`
- `Segment("nh")` → `["n", "h"]` with `IsInitialOnly = true`
- `Segment("zg")` → `["z", "g"]` and `Segment("zhg")` → includes `["zh", "g"]`
- `Segment("nih")` → `["ni", "h"]` (mixed full + initial)
- `Segment("ni123")` / input > 64 chars → safely sanitizes/truncates to 64 chars without throwing
- `ToneConverter.NumberedToTone("ni3")` == `"nǐ"`, `"lv4"` == `"lǜ"`, `"lu:4"` == `"lǜ"`, `"liu2"` == `"liú"`, `"guai4"` == `"guài"`, `"de5"` == `"de"`
- `FormatForDisplay("nihao", best)` == `"ni'hao"`

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests/PinyinIme.Tests --filter SyllableSegmenterTests`
Expected: FAIL (types not defined).

- [ ] **Step 3: Implement `PinyinTable.cs`, `ToneConverter.cs`, and `SyllableSegmenter.cs`**

- `PinyinTable.cs`: Complete static `HashSet<string>` of all ~410 standard Mandarin Pinyin syllables (including `lv`, `lve`, `nv`, `nve`, `er`, `hm`, `hng`, `m`, `n`, `ng`, `r`), valid single initials (`b..w` excluding `a,e,i,o,u,v`) and double initials (`zh`, `ch`, `sh`), plus `GetInitial(string syllable)` returning the first letter (or `zh/ch/sh`? Note: to match `data/pinyin_dict.db`'s `initials` column consistently, define `GetInitial` as returning the **first letter** `'z'` for `zhong` and `'n'` for `ni`, while `SyllableSegmenter` also supports `zh/ch/sh` initial tokens which `DictionaryRepository` maps to `pinyin_plain LIKE 'zh%'` or first-letter index filter! Specifically: in `build_dict.py`, `initials` stores first letter per syllable separated by space (`"z g"` for `zhong guo`), so `zg` hits `idx_entries_initials` directly AND `zhg` checks `initials = 'z g'` filtered by `pinyin_plain` starting with `'zh'`! Document and implement this cleanly).
- `ToneConverter.cs`: Implements official Hanyu Pinyin tone placement rule (`a`/`e` always gets mark; `ou` puts mark on `o`; otherwise last vowel `i/u/ü`, handling `v`/`u:` → `ü`).
- `SyllableSegmenter.cs`: Splits on explicit `'` first (preserving boundaries), runs DP over each contiguous lowercase `[a-z]` segment up to 64 chars total, scoring candidate segmentations by (1) full character coverage, (2) fewest tokens, (3) most full syllables over initial-only tokens, (4) longest-match preference, returning top `maxPaths` deduplicated `SegmentationPath`s.

- [ ] **Step 4: Run test to verify GREEN, then commit**

Run: `dotnet test tests/PinyinIme.Tests --filter SyllableSegmenterTests`
Expected: All tests PASS.

Commit:
```bash
git add src/PinyinIme.Core/Pinyin tests/PinyinIme.Tests/SyllableSegmenterTests.cs
git commit -m "feat(core): add PinyinTable, ToneConverter, and DP SyllableSegmenter"
```

---

### Task 3: Script Converter (`OpenccNetLib`) & Smart Punctuation Mapper

**Files:**
- Create: `src/PinyinIme.Core/Text/IScriptConverter.cs`
- Create: `src/PinyinIme.Core/Text/ScriptConverter.cs`
- Create: `src/PinyinIme.Core/Text/PunctuationMapper.cs`
- Test: `tests/PinyinIme.Tests/ScriptAndPunctuationTests.cs`

**Interfaces:**
- Consumes: `ChineseScriptMode` (`PinyinIme.Core.Models`), `OpenccNetLib`
- Produces:
  - `IScriptConverter.Convert(string text, ChineseScriptMode mode) -> string`
  - `PunctuationMapper.TryMap(char inputChar, bool chinesePunctuationEnabled, bool isComposing) -> string?`
  - `PunctuationMapper.IsComposingAutoCommitPunctuation(char ch) -> bool`
  - `PunctuationMapper.NotifyCommittedText(string text)`, `PunctuationMapper.NotifyDigitOrAsciiChar(char ch)`, `PunctuationMapper.ResetState()`

- [ ] **Step 1: Write failing tests in `tests/PinyinIme.Tests/ScriptAndPunctuationTests.cs`**

Test:
- `ScriptConverter.Convert("头发", Simplified)` == `"头发"`
- `ScriptConverter.Convert("头发", Traditional)` == `"頭髮"`
- `ScriptConverter.Convert("发现", Traditional)` == `"發現"` (verifies context-aware `发` conversion!)
- `ScriptConverter.Convert("汉字转换", Traditional)` == `"漢字轉換"`
- `PunctuationMapper` maps `, . ? ! : ; \ ( ) [ ] < > ^ _` to `， 。 ？ ！ ： ； 、 （ ） 【 】 《 》 …… ——`
- Smart quotes: first `"` → `“`, second `"` → `”`, third `"` → `“`; same for `'` → `‘` / `’` when not composing
- While composing (`isComposing: true`), `'` returns `null` (handled as syllable separator) and `-`/`=` return `null` (handled as pagination)
- Decimal rule: after `NotifyDigitOrAsciiChar('3')`, `TryMap('.', true, false)` returns `"."` (ASCII period); after `NotifyCommittedText("你好")`, `TryMap('.', true, false)` returns `"。"`
- When `chinesePunctuationEnabled: false`, `TryMap(',', false, false)` returns `null` (passthrough)

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests/PinyinIme.Tests --filter ScriptAndPunctuationTests`
Expected: FAIL (types not defined).

- [ ] **Step 3: Implement `IScriptConverter.cs`, `ScriptConverter.cs`, and `PunctuationMapper.cs`**

- `ScriptConverter.cs`: Uses `Lazy<Opencc>` with `"s2t"` protected for thread safety (check whether `Opencc.Convert` is thread-safe or guard with a lightweight lock if needed; `Opencc` instance creation is once and conversion is fast).
- `PunctuationMapper.cs`: Clean lookup table + `_doubleQuoteOpen`, `_singleQuoteOpen`, `_lastWasDigit` flags.

- [ ] **Step 4: Run test to verify GREEN, then commit**

Run: `dotnet test tests/PinyinIme.Tests --filter ScriptAndPunctuationTests`
Expected: All tests PASS.

Commit:
```bash
git add src/PinyinIme.Core/Text tests/PinyinIme.Tests/ScriptAndPunctuationTests.cs
git commit -m "feat(core): add OpenCC ScriptConverter and smart PunctuationMapper"
```

---

### Task 4: SQLite Repositories (`DictionaryRepository` & `UserLexiconStore`)

**Files:**
- Create: `src/PinyinIme.Core/Storage/IDictionaryRepository.cs`
- Create: `src/PinyinIme.Core/Storage/DictionaryRepository.cs`
- Create: `src/PinyinIme.Core/Storage/IUserLexiconStore.cs`
- Create: `src/PinyinIme.Core/Storage/UserLexiconStore.cs`
- Create: `tests/PinyinIme.Tests/TestDictionaryFixture.cs`
- Test: `tests/PinyinIme.Tests/StorageTests.cs`

**Interfaces:**
- Consumes: `DictEntry`, `CharReading`, `CustomWord`, `UserFreqEntry`, `SyllableToken` (`PinyinIme.Core.Models`), `PinyinTable` (`PinyinIme.Core.Pinyin`)
- Produces:
  - `IDictionaryRepository`: `QueryByPinyin`, `QueryByInitials`, `QueryByMixedTokens`, `GetCharReadings`, `GetBestReadingForChar`, `Dispose`
  - `IUserLexiconStore`: `GetFrequenciesByPinyin`, `RecordUsage`, `ClearHistory`, `GetCustomWordsByPinyin`, `GetAllCustomWords`, `AddCustomWord`, `UpdateCustomWord`, `DeleteCustomWord`, `ImportCustomWordsCsv`, `ExportCustomWordsCsv`, `RecoveredFromCorruption` flag, `Dispose`

- [ ] **Step 1: Write `TestDictionaryFixture.cs` and failing `tests/PinyinIme.Tests/StorageTests.cs`**

`TestDictionaryFixture` creates a temporary SQLite DB with exact Spec §3.3 schema populated with deterministic entries (`我`, `想`, `去`, `北`, `京`, `我想`, `北京`, `你好`, `拟好`, `妮好`, `中国`, `整个`, `西安`, `先`, `绿色`, `头发`, `发现`, etc.) so all unit tests run in `< 50ms` offline.

`StorageTests.cs` tests:
- `DictionaryRepository.QueryByPinyin("ni hao")` returns `你好` first with tone/Hán-Việt/Vietnamese meaning
- `DictionaryRepository.QueryByInitials("n h", 2)` returns `你好`
- `DictionaryRepository.QueryByMixedTokens([SyllableToken("ni", false), SyllableToken("h", true)])` returns `你好`
- `DictionaryRepository.QueryByMixedTokens([SyllableToken("zh", true), SyllableToken("g", true)])` returns `中国` and excludes `整个` only if `zh` doesn't match (wait: `zheng ge` ALSO starts with `zh` and `g`, so BOTH `中国` and `整个` match `zhg`, whereas `zuo guo` does NOT match `zhg`! Test explicitly asserts `中国` matches and `祖国` (`zu guo`) is excluded!)
- `DictionaryRepository.GetBestReadingForChar("你", "ni")` returns `nǐ` / `nễ`
- `UserLexiconStore.RecordUsage("拟好", "ni hao")` increments `UseCount` from 1 to 2 across calls and updates `LastUsedUtc`
- `UserLexiconStore` CRUD (`AddCustomWord`, `GetCustomWordsByPinyin`, `UpdateCustomWord`, `DeleteCustomWord`, `GetAllCustomWords(search)`)
- `UserLexiconStore` CSV round-trip (`ExportCustomWordsCsv` → `ImportCustomWordsCsv` including commas/quotes in Vietnamese meaning)
- `UserLexiconStore` corrupt DB file recovery: write garbage bytes `"NOT A SQLITE DB"` to temp file → opening `UserLexiconStore` backs it up to `*.bak.*`, sets `RecoveredFromCorruption == true`, and initializes a clean usable database without throwing!

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests/PinyinIme.Tests --filter StorageTests`
Expected: FAIL (classes not defined).

- [ ] **Step 3: Implement `DictionaryRepository.cs` and `UserLexiconStore.cs`**

- `DictionaryRepository.cs`:
  - Opens read-only `SqliteConnection` (guarded by `lock` for thread safety since `SqliteConnection` is not concurrent-safe).
  - Preloads `char_readings` into RAM dictionaries (`_charsByPinyin` and `_readingsByChar`) at construction for zero-I/O single-char and Hán-Việt synthesis.
  - Maintains bounded thread-safe LRU cache (capacity 4,096) for `QueryByPinyin`, `QueryByInitials`, and `QueryByMixedTokens`.
  - For `QueryByMixedTokens`, computes first-letter `initials` key (`string.Join(' ', tokens.Select(t => t.Text[0]))`), queries `idx_entries_initials` with over-fetch limit, then filters each candidate's syllable tokens against exact full-syllable or prefix match (`zh` matches `zhong`, `zheng` but NOT `zu`).
- `UserLexiconStore.cs`:
  - Validates SQLite integrity on open (`PRAGMA quick_check` + schema ensure); on `SqliteException`, disposes connection (`SqliteConnection.ClearAllPools()`), moves corrupt file to `<path>.bak.<yyyyMMddHHmmss>`, sets `RecoveredFromCorruption = true`, and recreates schema.
  - Uses parameterized SQL everywhere (zero SQL injection), WAL journal mode for safe fast background writes, RFC 4180 CSV escaping for import/export.

- [ ] **Step 4: Run test to verify GREEN, then commit**

Run: `dotnet test tests/PinyinIme.Tests --filter StorageTests`
Expected: All tests PASS.

Commit:
```bash
git add src/PinyinIme.Core/Storage tests/PinyinIme.Tests/TestDictionaryFixture.cs tests/PinyinIme.Tests/StorageTests.cs
git commit -m "feat(core): implement DictionaryRepository with LRU cache and resilient UserLexiconStore"
```

---

### Task 5: Candidate Engine, Viterbi Sentence Builder & Input Session State Machine

**Files:**
- Create: `src/PinyinIme.Core/Engine/SentenceBuilder.cs`
- Create: `src/PinyinIme.Core/Engine/CandidateEngine.cs`
- Create: `src/PinyinIme.Core/Engine/InputSession.cs`
- Test: `tests/PinyinIme.Tests/CandidateEngineTests.cs`
- Test: `tests/PinyinIme.Tests/InputSessionTests.cs`

**Interfaces:**
- Consumes: `SyllableSegmenter`, `IDictionaryRepository`, `IUserLexiconStore`, `IScriptConverter`, `PunctuationMapper`, all `PinyinIme.Core.Models`
- Produces:
  - `SentenceBuilder.BuildSentence(IReadOnlyList<SyllableToken> tokens, bool enableLearning, long nowUtc) -> Candidate?`
  - `CandidateEngine.GenerateCandidates(string rawPinyin, UserSettings settings, long? nowUtc = null) -> (SegmentationPath? BestPath, IReadOnlyList<Candidate> Candidates)`
  - `InputSession`:
    - Properties: `LanguageMode`, `IsComposing`, `RawPinyin`, `PendingCommittedText`, `Settings`
    - Methods: `HandleKey(ImeKeyEvent keyEvent) -> InputResult`, `SelectCandidateOnPage(int indexOnPage) -> InputResult`, `NextPage() -> InputResult`, `PreviousPage() -> InputResult`, `CancelComposition() -> InputResult`, `ToggleLanguageMode() -> InputResult`, `ToggleScriptMode() -> InputResult`, `ToggleDisplayMode() -> InputResult`, `ToggleChinesePunctuation() -> InputResult`, `UpdateSettings(UserSettings newSettings)`

- [ ] **Step 1: Write failing tests in `CandidateEngineTests.cs` and `InputSessionTests.cs`**

`CandidateEngineTests.cs`:
- Exact phrase match (`"nihao"`) ranks `你好` #1 with Pinyin tone, Hán-Việt, and Vietnamese meaning
- Custom word (`"pyv"` → `"拼音越"`) always ranks #1 ahead of standard dictionary entries
- Long sentence (`"woxiangqubeijing"`) builds Viterbi sentence `"我想去北京"` as #1 with synthesized tone-marked Pinyin (`wǒ xiǎng qù běi jīng`) and Hán-Việt (`ngã tưởng khứ bắc kinh`)
- Abbreviation (`"nh"`) returns `"你好"` among top candidates
- Prefix candidates appear after full matches so user can partial-commit `"我想"` from `"woxiangqubeijing"`
- User frequency learning boosts `"拟好"` above `"你好"` after repeated `RecordUsage("拟好", "ni hao")`
- Traditional mode converts `"toufa"` → `"頭髮"` and `"faxian"` → `"發現"`
- Exact scoring formula verification: `RecencyBonus` (+1.5 within 24h, linear decay to 0 at 30 days)

`InputSessionTests.cs`:
- Typing `n,i,h,a,o` then `Space` commits `"你好"` and emits learning event `("你好", "ni hao")`
- Typing `n,i,h,a,o` then `2` selects candidate #2 (`"拟好"`)
- Typing `n,i,h,a,o` then `Enter` commits raw `"nihao"` without learning
- Typing `n,i,h,a,o` then `Esc` cancels composition and hides popup
- Typing `n,i,h,a,o` then `,` commits `"你好，"` (highlighted candidate + CN comma)
- Partial commit flow: typing `w,o,x,i,a,n,g,q,u,b,e,i,j,i,n,g` → picking `"我想"` (consumes 2 syllables) keeps `"qubeijing"` with `PendingCommittedText = "我想"` → pressing `Backspace` undoes partial commit back to full `"woxiangqubeijing"` → picking `"我想"` then `"去北京"` commits `"我想去北京"` and emits learning events!
- `Shift` tap (`KeyDown(Shift)` at t=1000, `KeyUp(Shift)` at t=1150, no intervening key) toggles CN ↔ EN; `Shift+A` (`KeyDown(Shift)` → `KeyDown(A)` → `KeyUp(A)` → `KeyUp(Shift)`) does NOT toggle; slow `Shift` hold (> 400ms) does NOT toggle
- `CapsLock` ON in CN mode when idle passes uppercase `A` through (`Handled = false`)
- Hotkeys: `Ctrl+Space` toggles CN↔EN (committing raw pinyin if composing), `Ctrl+Shift+F` toggles Simplified↔Traditional, `Ctrl+.` toggles CN punctuation, `Ctrl+Shift+L` toggles Learning↔Compact
- Pagination: `=` / `PageDown` moves to page 2, `-` / `PageUp` moves back to page 1; `Down`/`Up` moves highlight wrapping/paging cleanly

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test tests/PinyinIme.Tests --filter "CandidateEngineTests|InputSessionTests"`
Expected: FAIL (classes not defined).

- [ ] **Step 3: Implement `SentenceBuilder.cs`, `CandidateEngine.cs`, and `InputSession.cs`**

Implement exact scoring formula from Spec §3.2:
```csharp
public static double ComputeScore(int baseFreq, int userCount, long lastUsedUtc, long nowUtc, double matchTypeBonus)
{
    double baseScore = Math.Log10(Math.Max(0, baseFreq) + 10.0);
    double userScore = userCount > 0 ? 2.5 * Math.Log10(userCount + 1.0) : 0.0;
    double recencyBonus = 0.0;
    if (userCount > 0 && lastUsedUtc > 0)
    {
        double ageHours = Math.Max(0.0, (nowUtc - lastUsedUtc) / 3600.0);
        if (ageHours <= 24.0) recencyBonus = 1.5;
        else if (ageHours < 30.0 * 24.0)
            recencyBonus = 1.5 * (1.0 - (ageHours - 24.0) / (29.0 * 24.0));
    }
    return baseScore + userScore + recencyBonus + matchTypeBonus;
}
```
- `SentenceBuilder`: Builds DAG over `0..n` with edge spans `1..min(6, n-i)`, queries best dictionary/user phrase for each span, computes dynamic programming best path with phrase-length reward, skips emitting if the single full-span phrase already equals the Viterbi result (avoids duplicate #1/#2), and synthesizes `PinyinTone`, `HanViet`, and `MeaningVi`.
- `CandidateEngine`: Merges Custom Words (highest priority, `MatchKind.CustomWord`), exact full-pinyin matches (`+4.0`), Viterbi sentence (`+3.5`), exact initial-abbreviation / mixed matches (`+2.0`), and prefix/first-syllable matches (`+0.5 * k / n`), deduplicates by `SimplifiedText` keeping highest score, applies `ScriptConverter.Convert(text, settings.ScriptMode)`.
- `InputSession`: Maintains partial-commit undo stack `Stack<(string CommittedText, string ConsumedRawPrefix, string PinyinPlain)>` so `Backspace` gracefully reverts the last partial commit when `RawPinyin` is empty or at boundary, and tracks `Shift` down timestamp + `_otherKeyWhileShiftDown` flag accurately.

- [ ] **Step 4: Run tests to verify GREEN, then commit**

Run: `dotnet test tests/PinyinIme.Tests`
Expected: All Core tests PASS.

Commit:
```bash
git add src/PinyinIme.Core/Engine tests/PinyinIme.Tests/CandidateEngineTests.cs tests/PinyinIme.Tests/InputSessionTests.cs
git commit -m "feat(core): implement Viterbi SentenceBuilder, CandidateEngine, and InputSession"
```

---

### Task 6: Windows Native Layer (`PinyinIme.App/Native`) & App Infrastructure Services

**Files:**
- Create: `src/PinyinIme.Core/Services/SettingsStore.cs`
- Create: `src/PinyinIme.Core/Services/PopupPositionCalculator.cs`
- Create: `src/PinyinIme.App/Native/Win32Native.cs`
- Create: `src/PinyinIme.App/Native/KeyboardHookService.cs`
- Create: `src/PinyinIme.App/Native/UnicodeTextInjector.cs`
- Create: `src/PinyinIme.App/Native/CaretLocator.cs`
- Create: `src/PinyinIme.App/Native/MouseFocusMonitor.cs`
- Create: `src/PinyinIme.App/Services/StartupService.cs`
- Create: `src/PinyinIme.App/Services/SingleInstanceGuard.cs`
- Create: `src/PinyinIme.App/Services/AdminElevationHelper.cs`
- Test: `tests/PinyinIme.Tests/AppServicesAndPositionTests.cs`

**Interfaces:**
- Consumes: `ImeKeyEvent`, `ImeKey`, `UserSettings` (`PinyinIme.Core.Models`)
- Produces:
  - `PopupPositionCalculator.ComputeWindowTopLeft(RectDip caretDip, SizeDip popupSize, RectDip monitorWorkAreaDip) -> PointDip` (pure math in `PinyinIme.Core.Services`)
  - `SettingsStore`: `Load() -> (UserSettings Settings, bool RecoveredFromCorruption)`, `Save(UserSettings settings)` (pure JSON in `PinyinIme.Core.Services`)
  - `KeyboardHookService`: `event Func<ImeKeyEvent, bool>? KeyIntercepted`, `Install()`, `Uninstall()`, `Dispose()`
  - `UnicodeTextInjector.SendText(string text)` (uses `KEYEVENTF_UNICODE` + `dwExtraInfo = 0x5059494D`)
  - `CaretLocator.TryGetCaretScreenDip(Point? manualAnchor) -> (RectDip CaretDip, RectDip MonitorWorkAreaDip)`
  - `MouseFocusMonitor`: `event Action? FocusOrOutsideClickLost`, `SetExcludedWindowHandle(IntPtr hwnd)`, `Start()`, `Stop()`
  - `StartupService`: `IsEnabled()`, `SetEnabled(bool enabled)`
  - `SingleInstanceGuard`: `IsPrimaryInstance`, `SignalExistingInstance()`, `event Action? ShowSettingsRequested`
  - `AdminElevationHelper`: `IsRunningAsAdministrator()`, `RestartAsAdministrator()`

- [ ] **Step 1: Add `PopupPositionCalculator` + `SettingsService` failing tests**

Note: To keep `PinyinIme.Tests` targeting `net8.0` without needing WPF test runner, place pure `PopupPositionCalculator` and `SettingsSerializer` (or put `SettingsService` JSON load/save/corrupt-backup logic) in `PinyinIme.Core/Services/` (zero WPF dependency!) and let `PinyinIme.App` call them!
Wait — that's even cleaner architecturally! Put:
- `src/PinyinIme.Core/Services/SettingsStore.cs` (JSON load/save + corrupt `.bak.<timestamp>` recovery, pure `System.Text.Json`)
- `src/PinyinIme.Core/Services/PopupPositionCalculator.cs` (pure `RectDip`/`SizeDip`/`PointDip` edge-clamping & flip-above logic)
And test both directly in `tests/PinyinIme.Tests/AppServicesAndPositionTests.cs`!

Test cases:
- `SettingsStore.Save` + `Load` round-trips all `UserSettings` fields and clamps invalid values (`FontSize = 99` → `24`, `PageSize = 2` → `5`)
- `SettingsStore.Load` on corrupt JSON `"{bad json"` creates `.bak.*` backup file, returns defaults, and sets `RecoveredFromCorruption == true`
- `PopupPositionCalculator`:
  - Normal position places popup `6` DIP below caret bottom
  - Near bottom edge of monitor flips popup `6` DIP above caret top
  - Near right edge clamps X leftwards within monitor work area
  - Multi-monitor negative coordinates (secondary monitor to the left: `X = -1920..0`) clamps correctly inside that monitor's bounds

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests/PinyinIme.Tests --filter AppServicesAndPositionTests`
Expected: FAIL (classes not defined).

- [ ] **Step 3: Implement `SettingsStore`, `PopupPositionCalculator`, all `Native/` classes, and `App/Services/`**

Key native implementation guarantees:
- `Win32Native.cs`: Exact P/Invoke structs (`KBDLLHOOKSTRUCT`, `MSLLHOOKSTRUCT`, `INPUT` with proper 64-bit union size including `MOUSEINPUT` so `Marshal.SizeOf<INPUT>()` is 40 bytes on x64 and 28 bytes on x86 — critical Windows `SendInput` bug prevention!), `GUITHREADINFO`, `MONITORINFO`, `POINT`, `RECT`, `GetDpiForMonitor` (`shcore.dll` with fallback 96 DPI).
- `KeyboardHookService.cs`:
  - Constant `public static readonly IntPtr SelfInjectExtraInfo = new(0x5059494D);`
  - Immediately returns `CallNextHookEx` if `(kb.flags & LLKHF_INJECTED) != 0` or `kb.dwExtraInfo == SelfInjectExtraInfo`.
  - Translates Win32 VK code + modifier states (`GetKeyState(VK_SHIFT/CONTROL/MENU/LWIN/RWIN/CAPITAL)`) into `ImeKeyEvent`.
  - Passes through all `Alt`/`Win` chords and all non-IME `Ctrl` chords immediately.
  - Keeps delegate rooted in a field so GC never collects the hook callback!
- `UnicodeTextInjector.cs`: Sends all `INPUT` records in a single atomic `SendInput` batch (supports UTF-16 surrogate pairs cleanly!).
- `CaretLocator.cs`:
  - Tier 1: `System.Windows.Automation.AutomationElement.FocusedElement` → `TextPattern2.GetCaretRange` / `TextPattern.GetSelection` executed on a dedicated STA helper task with `30ms` timeout (never stalls UI or hook!).
  - Tier 2: `GetGUIThreadInfo(0, ref info)` → `ClientToScreen(info.hwndCaret, ...)`.
  - Tier 3: Manual anchor point if set, else `GetCursorPos` offset slightly below cursor.
  - Converts physical pixels → DIP using `GetDpiForMonitor(MonitorFromPoint(...))` and returns work area DIP for `PopupPositionCalculator`.
- `MouseFocusMonitor.cs`: Uses `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` + `WH_MOUSE_LL` (checking `WM_LBUTTONDOWN`/`WM_RBUTTONDOWN` outside `CandidateWindow` rect via `GetWindowRect`).
- `SingleInstanceGuard.cs`: `Mutex(true, "Local\\PinyinVietIme_SingleInstance", out bool createdNew)` + `EventWaitHandle(false, EventResetMode.AutoReset, "Local\\PinyinVietIme_ShowSettings")` background waiter.

- [ ] **Step 4: Build entire solution & run tests to verify GREEN, then commit**

Run: `dotnet build pinyin.sln && dotnet test tests/PinyinIme.Tests`
Expected: Build 0 errors, all tests PASS.

Commit:
```bash
git add src/PinyinIme.Core/Services src/PinyinIme.App/Native src/PinyinIme.App/Services tests/PinyinIme.Tests/AppServicesAndPositionTests.cs
git commit -m "feat(app): add Windows native hook, Unicode injector, caret locator, and core services"
```

---

### Task 7: WPF Themes, Floating Candidate Window & System Tray Controller

**Files:**
- Create: `src/PinyinIme.App/Themes/LightTheme.xaml`
- Create: `src/PinyinIme.App/Themes/DarkTheme.xaml`
- Create: `src/PinyinIme.App/Themes/SharedStyles.xaml`
- Create: `src/PinyinIme.App/Services/ThemeManager.cs`
- Create: `src/PinyinIme.App/ViewModels/ObservableObject.cs`
- Create: `src/PinyinIme.App/ViewModels/RelayCommand.cs`
- Create: `src/PinyinIme.App/ViewModels/CandidateItemViewModel.cs`
- Create: `src/PinyinIme.App/ViewModels/CandidateViewModel.cs`
- Create: `src/PinyinIme.App/Views/CandidateWindow.xaml`
- Create: `src/PinyinIme.App/Views/CandidateWindow.xaml.cs`
- Create: `src/PinyinIme.App/Views/TrayIconController.cs`
- Modify: `src/PinyinIme.App/App.xaml`
- Test: `tests/PinyinIme.Tests/CandidatePresentationTests.cs`

**Interfaces:**
- Consumes: `Candidate`, `InputResult`, `UserSettings`, `CandidateDisplayMode`, `ThemePreference`, `PopupPositionCalculator`, `Win32Native`
- Produces:
  - `ThemeManager.ApplyTheme(ThemePreference preference)` + `IsSystemDarkMode()`
  - `CandidateViewModel.UpdateFromResult(InputResult result, UserSettings settings)`
  - `CandidateWindow`: `ShowAt(RectDip caretDip, RectDip workAreaDip)`, `HidePopup()`, `Handle` (`IntPtr`), events `CandidateClicked(int index)`, `PageChanged(int delta)`, `AnchorDragged(double x, double y)`
  - `TrayIconController`: `UpdateState(InputLanguageMode lang, ChineseScriptMode script, CandidateDisplayMode display, bool cnPunct)`, `ShowBalloon(string title, string message)`, events `ToggleLanguageRequested`, `ToggleScriptRequested`, `ToggleDisplayModeRequested`, `TogglePunctuationRequested`, `OpenSettingsRequested`, `RestartAsAdminRequested`, `ExitRequested`

- [ ] **Step 1: Write `CandidateViewModel` & presentation formatting tests**

Keep pure formatting/projection logic cleanly testable (e.g., `CandidateGlossFormatter` in `PinyinIme.Core/Text/CandidateGlossFormatter.cs` that formats `[PinyinTone · HanViet · MeaningVi]` respecting `ShowPinyinTone`, `ShowHanViet`, `ShowVietnameseMeaning` so empty segments never leave stray `·` separators!). Write failing tests in `tests/PinyinIme.Tests/CandidatePresentationTests.cs` verifying:
- All 3 toggles ON → `"nǐ hǎo · nễ hảo · xin chào"`
- `ShowHanViet = false` → `"nǐ hǎo · xin chào"` (no double separator `· ·`)
- Missing Vietnamese meaning → `"nǐ hǎo · nễ hảo"` (no trailing `·`)
- All 3 toggles OFF → `""`

- [ ] **Step 2: Run test to verify RED**

Run: `dotnet test tests/PinyinIme.Tests --filter CandidatePresentationTests`
Expected: FAIL.

- [ ] **Step 3: Implement `CandidateGlossFormatter`, WPF Themes, `CandidateWindow`, and `TrayIconController`**

- **Themes (`LightTheme.xaml`, `DarkTheme.xaml`, `SharedStyles.xaml`):**
  - Clean Windows 11 Fluent palette matching the approved interactive mockup:
    - Light: Surface `#FFFFFF`, CardBg `#FAFAFA`, Border `#DCE1E8`, Text `#111827`, SubText `#4B5563`, Muted `#6B7280`, Accent `#2563EB`, AccentSoft `#EFF6FF`, BadgeBg `#F1F5F9`.
    - Dark: Surface `#1E2128`, CardBg `#17191F`, Border `#323744`, Text `#F3F4F6`, SubText `#CBD5E1`, Muted `#94A3B8`, Accent `#60A5FA`, AccentSoft `#263B59`, BadgeBg `#2B303C`.
  - `ThemeManager` swaps merged `ResourceDictionary` at runtime (detecting Windows `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme` when `ThemePreference.System`).
- **`CandidateWindow.xaml` & `.xaml.cs`:**
  - `WindowStyle="None"`, `AllowsTransparency="True"`, `Background="Transparent"`, `ShowActivated="False"`, `Topmost="True"`, `SizeToContent="WidthAndHeight"`, `ResizeMode="NoResize"`.
  - In `OnSourceInitialized`, applies `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` and intercepts `WM_MOUSEACTIVATE` returning `MA_NOACTIVATE` so clicking a candidate or dragging the header NEVER activates the popup or steals focus from Word/Chrome!
  - Top composition bar: shows `PendingCommittedText` + `CompositionDisplay`, mode badge (`Học` / `Gọn`), script badge (`简` / `繁`), punctuation badge (`。` / `En.`), pagination `1/4 ‹ ›`.
  - **Learning Mode (Vertical):** Each candidate row shows accent left indicator pill when selected, index `1..9`, Hanzi (`FontSize` bound to `UserSettings.FontSize`), tone-marked Pinyin in accent color, Hán-Việt in muted tone, and Vietnamese meaning neatly truncated.
  - **Compact Mode (Horizontal):** WrapPanel/horizontal StackPanel of `1 你好  2 拟好 ...` + optional thin footer line showing `SelectedGloss` for the highlighted candidate only.
  - Mouse wheel up/down triggers `PageChanged(-1/+1)`; left-dragging header raises `AnchorDragged`.
- **`TrayIconController.cs`:**
  - Dynamically renders crisp 32x32 anti-aliased GDI+ rounded-square `Icon`s (`中` in white on `#2563EB`, `EN` in white on `#64748B`), properly destroying native `HICON` handles via `DestroyIcon` to avoid GDI leaks!
  - Left-click toggles CN/EN; right-click opens clean `ContextMenuStrip` with checked state synchronized for Simplified/Traditional, Learning/Compact, CN Punctuation, Settings, Restart as Admin, Exit.

- [ ] **Step 4: Build & test to verify GREEN, then commit**

Run: `dotnet build pinyin.sln && dotnet test tests/PinyinIme.Tests`
Expected: Build 0 errors, all tests PASS.

Commit:
```bash
git add src/PinyinIme.Core/Text/CandidateGlossFormatter.cs src/PinyinIme.App/Themes src/PinyinIme.App/Services/ThemeManager.cs src/PinyinIme.App/ViewModels src/PinyinIme.App/Views/CandidateWindow* src/PinyinIme.App/Views/TrayIconController.cs src/PinyinIme.App/App.xaml tests/PinyinIme.Tests/CandidatePresentationTests.cs
git commit -m "feat(ui): implement Fluent themes, non-activating CandidateWindow, and System Tray"
```

---

### Task 8: Settings Dashboard, Custom Dictionary Manager, Test Sandbox & Full App Wiring (`ImeCoordinator`)

**Files:**
- Create: `src/PinyinIme.App/ViewModels/SettingsViewModel.cs`
- Create: `src/PinyinIme.App/ViewModels/CustomDictViewModel.cs`
- Create: `src/PinyinIme.App/Views/SettingsWindow.xaml`
- Create: `src/PinyinIme.App/Views/SettingsWindow.xaml.cs`
- Create: `src/PinyinIme.App/Services/ImeCoordinator.cs`
- Modify: `src/PinyinIme.App/App.xaml.cs`
- Test: `tests/PinyinIme.Tests/EndToEndCoreFlowTests.cs`

**Interfaces:**
- Consumes: Every Core engine/storage/text component + Every App native/UI/service component
- Produces:
  - Complete 4-tab `SettingsWindow` (Chung & Phím tắt, Giao diện + Live Preview, Từ điển cá nhân CRUD + CSV Import/Export, Thử gõ & Trợ giúp)
  - `ImeCoordinator`: Orchestrates full lifecycle (dictionary load with graceful missing-DB alert, background `Channel<(string Phrase, string PinyinPlain)>` learning writer, hook ↔ `InputSession` ↔ `CandidateWindow` / `UnicodeTextInjector` / `CaretLocator` / `MouseFocusMonitor` / `TrayIconController` / `SettingsWindow`)
  - Fully working `PinyinIme.App.exe`

- [ ] **Step 1: Write failing end-to-end Core integration test (`tests/PinyinIme.Tests/EndToEndCoreFlowTests.cs`)**

Tests full real-world typing flows against the **real compiled `data/pinyin_dict.db`** + temp `user_data.db`:
- Typing `n,i,h,a,o,Space` → commits `"你好"` (with Pinyin tone `"nǐ hǎo"`, Hán-Việt, Vietnamese meaning present in popup before commit)
- Typing `w,o,x,i,a,n,g,q,u,b,e,i,j,i,n,g,Space` → commits `"我想去北京"`
- Typing `n,h` → popup contains `"你好"`
- Typing `x,i,',a,n` → top candidate is `"西安"` (not `"先"`)
- Typing `l,v,s,e,Space` → commits `"绿色"` (and in Traditional mode `"綠色"`)
- Adding custom word `("pyv", "拼音越", "bính âm việt", "bộ gõ Pinyin Việt")` → typing `p,y,v,Space` commits `"拼音越"` immediately

- [ ] **Step 2: Run test to verify RED/baseline**

Run: `dotnet test tests/PinyinIme.Tests --filter EndToEndCoreFlowTests`

- [ ] **Step 3: Implement `SettingsViewModel`, `CustomDictViewModel`, `SettingsWindow`, `ImeCoordinator`, and `App.xaml.cs`**

- **`SettingsWindow.xaml` & `.xaml.cs`:**
  - Clean 2-column Fluent layout: left navigation rail (210px, 4 nav tabs + live status indicator badge `Đang bật: Trung (简)` / `Tiếng Anh`) + right scrollable content pane with rounded cards:
    - Tab 1 (*Chung & Phím tắt*): Simplified/Traditional segmented choice, CN punctuation toggle, Auto-learning toggle, Shift tap toggle, Start with Windows toggle, Restart as Administrator button (with current privilege indicator), Reset Anchor Position button.
    - Tab 2 (*Giao diện*): Live embedded preview card mirroring `CandidateWindow` styles in real time! Theme selector (Hệ thống/Sáng/Tối), Display Mode (Học tập/Gọn), 3 Vietnamese annotation checkboxes (Pinyin có dấu, Hán-Việt, Nghĩa tiếng Việt), Compact footer gloss checkbox, Font Size slider (12–24px), Page Size selector (5–9).
    - Tab 3 (*Từ điển cá nhân*): Search box, DataGrid of custom words (`Pinyin`, `Chữ Hán`, `Hán-Việt`, `Nghĩa Việt`, `Ưu tiên`), Add/Edit inline form + Delete button, Import CSV / Export CSV (via `OpenFileDialog`/`SaveFileDialog`), Clear Learning History button with confirmation dialog.
    - Tab 4 (*Thử gõ & Trợ giúp*): Large multi-line `TextBox` styled nicely for instant IME testing, clean shortcut reference table, and concise note about running alongside UniKey/EVKey or elevated Admin windows.
  - Closing `SettingsWindow` hides it to System Tray (`Cancel = true; Hide();`) instead of terminating the IME unless the app is shutting down!
- **`ImeCoordinator.cs` & `App.xaml.cs`:**
  - `App.OnStartup`:
    1. Set `ShutdownMode = ShutdownMode.OnExplicitShutdown`.
    2. Acquire `SingleInstanceGuard`; if secondary instance, signal primary to open Settings and exit cleanly.
    3. Initialize `ImeCoordinator`: loads `SettingsStore` (shows tray balloon if recovered from corrupt JSON), applies theme via `ThemeManager`, checks `data/pinyin_dict.db` existence (shows clear Vietnamese `MessageBox` if missing), opens `UserLexiconStore` (shows tray balloon if recovered from corrupt DB), starts background `Channel` consumer for `RecordUsage`, wires `InputSession`, `CandidateWindow`, `TrayIconController`, `MouseFocusMonitor`, `KeyboardHookService`.
    4. Shows `SettingsWindow` on first launch (or starts minimized to tray with subtle tray balloon `"Pinyin Việt đang chạy dưới khay hệ thống — Nhấn Shift hoặc Ctrl+Space để đổi Trung/Anh"`).
    5. Clean disposal of hooks, tray icon, SQLite stores, and mutex on exit.

- [ ] **Step 4: Build, run all tests, and perform live Windows launch smoke test**

Run:
1. `dotnet build pinyin.sln -c Release`
2. `dotnet test tests/PinyinIme.Tests --verbosity normal`
3. Smoke-launch `src/PinyinIme.App/bin/Release/net8.0-windows/PinyinIme.App.exe` for 4 seconds, verify process stays alive with zero crash/unhandled exception, then terminate cleanly.

Commit:
```bash
git add src/PinyinIme.App tests/PinyinIme.Tests/EndToEndCoreFlowTests.cs
git commit -m "feat(app): build SettingsWindow, CustomDictManager, and ImeCoordinator"
```

---

## Plan Self-Review Checklist
- [x] Every spec section (§1–§6) mapped to concrete tasks (Tasks 1–8).
- [x] Zero placeholders (`TBD`/`TODO`/"add appropriate error handling").
- [x] All interfaces, namespaces, DTO names, SQLite columns, and hotkey bindings verified consistent across all 8 tasks.
- [x] `PinyinIme.Core` remains 100% independent of WPF/Win32.

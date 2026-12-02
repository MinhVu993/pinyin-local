# 3-Language UI Localization Implementation Plan

**Goal:** Add instant runtime UI localization (`Tiếng Việt`, `English`, `简体中文`) across all windows, ViewModels, System Tray, and dialogs with 100% key parity verified by automated tests.

**Architecture:** `UiLanguage` enum lives in `PinyinIme.Core` (`UserSettings` + `SettingsStore`). `PinyinIme.App` hosts `LocalizationManager` and three WPF `ResourceDictionary` files (`Strings.vi.xaml`, `Strings.en.xaml`, `Strings.zh.xaml`) swapped live inside `Application.Current.Resources.MergedDictionaries`, with `{DynamicResource Str_...}` in XAML and `LocalizationManager.Get/Format` + `LanguageChanged` in C#.

**Global Constraints:**
- `PinyinIme.Core` MUST remain pure `net8.0` with zero WPF/WinForms/Win32 references.
- `dotnet build pinyin.sln -c Release --no-incremental -warnaserror` MUST succeed with `0 Warning(s), 0 Error(s)`.
- All existing 475 tests plus all new localization parity & settings tests MUST pass.
- All WPF UI elements MUST retain existing `DynamicResource` theme brushes and `StaticResource` fonts.

## Tasks
1. **Task 1 — Core `UiLanguage`, `LocalizationManager`, & 3-Language Dictionaries (`Strings.vi/en/zh.xaml`) + `UiLocalizationTests`:**
   - Add `UiLanguage` enum (`InputEnums.cs`), `UserSettings.UiLanguage` (`UserSettings.cs`), sanitize check (`SettingsStore.cs`).
   - Create `Localization/Strings.vi.xaml`, `Strings.en.xaml`, `Strings.zh.xaml` and `Localization/LocalizationManager.cs`; merge `Strings.vi.xaml` in `App.xaml`.
   - Create `tests/PinyinIme.Tests/UiLocalizationTests.cs` verifying `UiLanguage` persistence/clamp AND 100% key/placeholder/non-empty parity across all 3 XAML dictionaries.
2. **Task 2 — Localize `SettingsWindow` (5 tabs + Language selector), `SettingsViewModel`, `CustomDictViewModel`, `SnippetsViewModel`, `SkinCardViewModel`:**
   - Replace hardcoded Vietnamese UI text in `SettingsWindow.xaml` with `{DynamicResource Str_...}` and add the 3-language `ComboBox` in Tab 0.
   - Localize all dynamic strings in `SettingsViewModel`, `CustomDictViewModel`, `SnippetsViewModel` (making the "All" category filter language-independent), and `SkinCardViewModel` (localized skin display names/categories).
3. **Task 3 — Localize `CandidateWindow`/`CandidateViewModel`, `SnippetPaletteWindow`/`SnippetPaletteViewModel`, `HandwritingWindow`, `VoiceWindow`, `TrayIconController` (with Language submenu), and `ImeCoordinator`:**
   - Wire `{DynamicResource Str_...}` and `LocalizationManager.Get/Format` across all popup/tool windows, Tray menu (including new `Language` submenu), and `ImeCoordinator` (startup apply, live language switching from Settings & Tray, localized balloons/MessageBoxes).
   - Final Release build (`0 Warning(s), 0 Error(s)`), full test suite, and live launch verification.

# 3-Language UI Localization Design Spec (Vietnamese / English / Simplified Chinese)

**Date:** 2026-12-02  
**Project:** Pinyin Việt IME (`D:\source\pinyin`)  
**Base Commit:** `8a9f4e8` (`feat/snippets-text-expander`)  
**Scope:** Runtime-switchable 3-language UI localization (`Tiếng Việt`, `English`, `简体中文`) across all WPF windows, ViewModels, System Tray menu/tooltips/balloons, and error/status dialogs, persisted in `settings.json` with zero app restart required.

---

## 1. Goals & Constraints

1. **Instant runtime language switching:** Selecting `Tiếng Việt`, `English`, or `简体中文` from Settings Tab 0 or the System Tray immediately updates all open WPF windows, ViewModels, and the System Tray menu without restarting the app.
2. **Default language:** `UiLanguage.Vietnamese` (preserves 100% existing default behavior for current users).
3. **Chinese UI variant:** Simplified Chinese (`简体中文`).
4. **Core purity:** `PinyinIme.Core` remains pure `net8.0` with zero WPF/WinForms/Win32 references; it only defines `UiLanguage` enum and persists it in `UserSettings` / `SettingsStore`.
5. **100% key parity:** All 3 WPF `ResourceDictionary` files (`Strings.vi.xaml`, `Strings.en.xaml`, `Strings.zh.xaml`) share the exact same key set, verified by an automated unit test (`UiLocalizationTests`).
6. **Build quality:** `dotnet build pinyin.sln -c Release --no-incremental -warnaserror` produces `0 Warning(s), 0 Error(s)` and all tests pass.

---

## 2. Architecture

- **Core (`PinyinIme.Core`):**
  - `public enum UiLanguage { Vietnamese, English, Chinese }` in `InputEnums.cs`.
  - `public UiLanguage UiLanguage { get; set; } = UiLanguage.Vietnamese;` in `UserSettings.cs` (included in `Clone()`, `Clamp()`, and `SettingsStore.Sanitize()`).
- **App (`PinyinIme.App/Localization/`):**
  - `Strings.vi.xaml`, `Strings.en.xaml`, `Strings.zh.xaml` (`ResourceDictionary` with `sys:String` entries keyed `Str_*`).
  - `LocalizationManager.cs`:
    - Swaps the active localization `ResourceDictionary` inside `Application.Current.Resources.MergedDictionaries` (matching `ThemeManager`'s marker-key pattern).
    - Exposes `CurrentLanguage`, `ApplyLanguage(UiLanguage)`, `Get(string key)`, `Format(string key, params object[] args)`, and `event Action<UiLanguage>? LanguageChanged`.
    - Falls back cleanly to `Strings.vi.xaml` if a key is missing in the active dictionary, and finally to `key` if running headless without `Application.Current`.
- **UI & Wiring:**
  - `App.xaml` merges `Localization/Strings.vi.xaml` by default.
  - `ImeCoordinator.Initialize()` calls `LocalizationManager.ApplyLanguage(_settings.UiLanguage)` immediately after loading settings.
  - `SettingsWindow` Tab 0 adds a **Ngôn ngữ giao diện / Interface Language / 界面语言** `ComboBox` (`Tiếng Việt`, `English`, `简体中文`), and `TrayIconController` adds a **Language** submenu with checkmarks.
  - All XAML static labels use `{DynamicResource Str_...}`; all dynamic ViewModel/code-behind/Tray/MessageBox strings use `LocalizationManager.Get` / `Format` and refresh on `LanguageChanged`.
  - Dictionary gloss columns (Hán-Việt & Vietnamese meaning from `pinyin_dict.db`) remain dictionary content as-is; UI labels and badges (`Học`/`Gọn`/`Mẫu` ↔ `Learn`/`Compact`/`Snip` ↔ `学习`/`精简`/`短语`) localize cleanly.

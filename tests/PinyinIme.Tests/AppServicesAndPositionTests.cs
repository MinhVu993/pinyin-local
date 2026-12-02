using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using Xunit;

namespace PinyinIme.Tests;

public sealed class AppServicesAndPositionTests : IDisposable
{
    private readonly string _tempDir;

    public AppServicesAndPositionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "PinyinImeTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors on locked temp files.
        }
    }

    [Fact]
    public void SettingsStore_DefaultFilePath_PointsToAppDataPinyinImeSettingsJson()
    {
        var path = SettingsStore.DefaultFilePath;

        Assert.EndsWith(Path.Combine("PinyinIme", "settings.json"), path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SettingsStore_LoadMissingFile_ReturnsDefaultsWithoutCorruption()
    {
        var filePath = Path.Combine(_tempDir, "missing", "settings.json");
        var store = new SettingsStore(filePath);

        var (settings, recovered, backupPath) = store.Load();

        Assert.False(recovered);
        Assert.Null(backupPath);
        Assert.Equal(ChineseScriptMode.Simplified, settings.ScriptMode);
        Assert.Equal(CandidateDisplayMode.Learning, settings.DisplayMode);
        Assert.Equal(ThemePreference.System, settings.Theme);
        Assert.Equal(16, settings.FontSize);
        Assert.Equal(5, settings.PageSize);
    }

    [Fact]
    public void SettingsStore_SaveAndLoad_RoundTripsAllProperties()
    {
        var filePath = Path.Combine(_tempDir, "nested", "settings.json");
        var store = new SettingsStore(filePath);
        var original = new UserSettings
        {
            ScriptMode = ChineseScriptMode.Traditional,
            DisplayMode = CandidateDisplayMode.Compact,
            Theme = ThemePreference.Dark,
            ChinesePunctuation = false,
            EnableLearning = false,
            ShiftToggleEnabled = false,
            StartWithWindows = true,
            ShowPinyinTone = false,
            ShowHanViet = false,
            ShowVietnameseMeaning = false,
            ShowCompactFooterGloss = false,
            FontSize = 20,
            PageSize = 8,
            ManualAnchorX = 412.5,
            ManualAnchorY = 620.25
        };

        store.Save(original);
        var (loaded, recovered, backupPath) = store.Load();

        Assert.False(recovered);
        Assert.Null(backupPath);
        Assert.Equal(ChineseScriptMode.Traditional, loaded.ScriptMode);
        Assert.Equal(CandidateDisplayMode.Compact, loaded.DisplayMode);
        Assert.Equal(ThemePreference.Dark, loaded.Theme);
        Assert.False(loaded.ChinesePunctuation);
        Assert.False(loaded.EnableLearning);
        Assert.False(loaded.ShiftToggleEnabled);
        Assert.True(loaded.StartWithWindows);
        Assert.False(loaded.ShowPinyinTone);
        Assert.False(loaded.ShowHanViet);
        Assert.False(loaded.ShowVietnameseMeaning);
        Assert.False(loaded.ShowCompactFooterGloss);
        Assert.Equal(20, loaded.FontSize);
        Assert.Equal(8, loaded.PageSize);
        Assert.Equal(412.5, loaded.ManualAnchorX);
        Assert.Equal(620.25, loaded.ManualAnchorY);
    }

    [Fact]
    public void SettingsStore_SaveAndLoad_ClampsOutOfRangeAndInvalidValues()
    {
        var filePath = Path.Combine(_tempDir, "clamp_settings.json");
        var store = new SettingsStore(filePath);
        var invalid = new UserSettings
        {
            FontSize = 99,
            PageSize = 2,
            ManualAnchorX = double.NaN,
            ManualAnchorY = double.PositiveInfinity,
            ScriptMode = (ChineseScriptMode)999,
            DisplayMode = (CandidateDisplayMode)42,
            Theme = (ThemePreference)(-1)
        };

        store.Save(invalid);
        var (loaded, recovered, backupPath) = store.Load();

        Assert.False(recovered);
        Assert.Null(backupPath);
        Assert.Equal(UserSettings.MaxFontSize, loaded.FontSize);
        Assert.Equal(UserSettings.MinPageSize, loaded.PageSize);
        Assert.Null(loaded.ManualAnchorX);
        Assert.Null(loaded.ManualAnchorY);
        Assert.Equal(ChineseScriptMode.Simplified, loaded.ScriptMode);
        Assert.Equal(CandidateDisplayMode.Learning, loaded.DisplayMode);
        Assert.Equal(ThemePreference.System, loaded.Theme);
    }

    [Fact]
    public void SettingsStore_LoadFromRawJsonWithInvalidEnumsAndBounds_SanitizesValues()
    {
        var filePath = Path.Combine(_tempDir, "raw_invalid.json");
        File.WriteAllText(filePath, """
            {
              "ScriptMode": 999,
              "DisplayMode": 77,
              "Theme": -5,
              "FontSize": 4,
              "PageSize": 25
            }
            """);

        var store = new SettingsStore(filePath);
        var (loaded, recovered, _) = store.Load();

        Assert.False(recovered);
        Assert.Equal(UserSettings.MinFontSize, loaded.FontSize);
        Assert.Equal(UserSettings.MaxPageSize, loaded.PageSize);
        Assert.Equal(ChineseScriptMode.Simplified, loaded.ScriptMode);
        Assert.Equal(CandidateDisplayMode.Learning, loaded.DisplayMode);
        Assert.Equal(ThemePreference.System, loaded.Theme);
    }

    [Fact]
    public void SettingsStore_LoadCorruptJson_BacksUpFileAndRecoversDefaults()
    {
        var filePath = Path.Combine(_tempDir, "corrupt.json");
        const string badContent = "{bad json";
        File.WriteAllText(filePath, badContent);

        var store = new SettingsStore(filePath);
        var (settings, recovered, backupPath) = store.Load();

        Assert.True(recovered);
        Assert.NotNull(backupPath);
        Assert.True(File.Exists(backupPath));
        Assert.StartsWith(filePath + ".bak.", backupPath, StringComparison.Ordinal);
        Assert.Equal(badContent, File.ReadAllText(backupPath!));
        Assert.Equal(16, settings.FontSize);
        Assert.Equal(5, settings.PageSize);
        Assert.Equal(ChineseScriptMode.Simplified, settings.ScriptMode);

        // Fresh default settings should now be saved cleanly at original path.
        var (reloaded, recoveredAgain, backupAgain) = store.Load();
        Assert.False(recoveredAgain);
        Assert.Null(backupAgain);
        Assert.Equal(16, reloaded.FontSize);
    }

    [Fact]
    public void SettingsStore_LoadNullJson_TriggersCorruptionRecovery()
    {
        var filePath = Path.Combine(_tempDir, "null.json");
        File.WriteAllText(filePath, "null");

        var store = new SettingsStore(filePath);
        var (settings, recovered, backupPath) = store.Load();

        Assert.True(recovered);
        Assert.NotNull(backupPath);
        Assert.True(File.Exists(backupPath));
        Assert.Equal(16, settings.FontSize);
    }

    [Fact]
    public void PopupPositionCalculator_NormalPlacement_PlacesBelowCaretWithGap()
    {
        var caret = new RectDip(200, 300, 2, 20);
        var popup = new SizeDip(320, 180);
        var workArea = new RectDip(0, 0, 1920, 1040);

        var pos = PopupPositionCalculator.ComputeWindowTopLeft(caret, popup, workArea);

        Assert.Equal(new PointDip(200, 326), pos);
    }

    [Fact]
    public void PopupPositionCalculator_BottomEdge_FlipsAboveCaret()
    {
        var caret = new RectDip(200, 900, 2, 20); // Bottom = 920; 920 + 6 + 180 = 1106 > 1040
        var popup = new SizeDip(320, 180);
        var workArea = new RectDip(0, 0, 1920, 1040);

        var pos = PopupPositionCalculator.ComputeWindowTopLeft(caret, popup, workArea);

        // 900 - 6 - 180 = 714
        Assert.Equal(new PointDip(200, 714), pos);
    }

    [Fact]
    public void PopupPositionCalculator_RightEdge_ClampsInsideWorkArea()
    {
        var caret = new RectDip(1750, 300, 2, 20);
        var popup = new SizeDip(320, 180);
        var workArea = new RectDip(0, 0, 1920, 1040);

        var pos = PopupPositionCalculator.ComputeWindowTopLeft(caret, popup, workArea);

        Assert.Equal(new PointDip(1600, 326), pos);
    }

    [Fact]
    public void PopupPositionCalculator_LeftEdge_ClampsInsideWorkArea()
    {
        var caret = new RectDip(-25, 300, 2, 20);
        var popup = new SizeDip(320, 180);
        var workArea = new RectDip(0, 0, 1920, 1040);

        var pos = PopupPositionCalculator.ComputeWindowTopLeft(caret, popup, workArea);

        Assert.Equal(new PointDip(0, 326), pos);
    }

    [Fact]
    public void PopupPositionCalculator_MultiMonitorNegativeX_ComputesAndClampsCorrectly()
    {
        var workArea = new RectDip(-1920, 0, 1920, 1040); // Left = -1920, Right = 0
        var popup = new SizeDip(320, 180);

        var normal = PopupPositionCalculator.ComputeWindowTopLeft(
            new RectDip(-1000, 300, 2, 20), popup, workArea);
        Assert.Equal(new PointDip(-1000, 326), normal);

        var clampedRight = PopupPositionCalculator.ComputeWindowTopLeft(
            new RectDip(-100, 300, 2, 20), popup, workArea);
        Assert.Equal(new PointDip(-320, 326), clampedRight);

        var clampedLeft = PopupPositionCalculator.ComputeWindowTopLeft(
            new RectDip(-1950, 300, 2, 20), popup, workArea);
        Assert.Equal(new PointDip(-1920, 326), clampedLeft);
    }

    [Fact]
    public void PopupPositionCalculator_TopEdgeAndOversizedPopup_ClampsToWorkAreaTopAndLeft()
    {
        // Flipped above caret near top of small work area -> clamps Y to workArea.Top
        var smallWorkArea = new RectDip(100, 50, 400, 200);
        var caretNearMiddle = new RectDip(150, 140, 2, 20); // Bottom = 160; 160 + 6 + 180 = 346 > 250; flip = 140 - 6 - 180 = -46 < 50
        var tallPopup = new SizeDip(320, 180);

        var flippedClamped = PopupPositionCalculator.ComputeWindowTopLeft(caretNearMiddle, tallPopup, smallWorkArea);
        Assert.Equal(new PointDip(150, 50), flippedClamped);

        // Popup larger than entire work area -> clamps to (workArea.Left, workArea.Top)
        var oversizedPopup = new SizeDip(600, 350);
        var oversizedClamped = PopupPositionCalculator.ComputeWindowTopLeft(caretNearMiddle, oversizedPopup, smallWorkArea);
        Assert.Equal(new PointDip(100, 50), oversizedClamped);
    }
}

using System.Text.RegularExpressions;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using Xunit;

namespace PinyinIme.Tests;

public sealed class SkinCatalogAndSettingsTests : IDisposable
{
    private readonly string _tempDir;

    public SkinCatalogAndSettingsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_skin_test_{Guid.NewGuid():N}");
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
            // Ignore temp cleanup errors.
        }
    }

    [Fact]
    public void SkinCatalog_ContainsTenCuratedSkinsWithValidHexColorsAndDefaults()
    {
        var hexRegex = new Regex("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$");

        Assert.Equal(10, SkinCatalog.AllSkins.Count);
        Assert.Equal(11, SkinCatalog.AllChoices.Count);
        Assert.Equal(SkinCatalog.SystemSkinId, SkinCatalog.AllChoices[0].Id);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var skin in SkinCatalog.AllSkins)
        {
            Assert.True(ids.Add(skin.Id), $"Duplicate skin ID: {skin.Id}");
            Assert.False(string.IsNullOrWhiteSpace(skin.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(skin.Category));
            Assert.InRange(skin.DefaultOpacity, UserSettings.MinPopupOpacity, UserSettings.MaxPopupOpacity);
            Assert.InRange(skin.DefaultCornerRadius, UserSettings.MinPopupCornerRadius, UserSettings.MaxPopupCornerRadius);

            string[] colors =
            [
                skin.SurfaceBg, skin.SurfaceBgEnd, skin.WindowBg, skin.SidebarBg,
                skin.HeaderBg, skin.HeaderBgEnd, skin.BorderColor, skin.DividerColor,
                skin.TextColor, skin.SubTextColor, skin.MutedColor, skin.AccentColor,
                skin.AccentSoftColor, skin.BadgeBgColor, skin.BadgeTextColor,
                skin.HoverBgColor, skin.ShadowColor
            ];

            foreach (var c in colors)
            {
                Assert.Matches(hexRegex, c);
            }
        }
    }

    [Fact]
    public void SkinCatalog_Resolve_HandlesSystemKnownAndUnknownIdsSafely()
    {
        var lightSys = SkinCatalog.Resolve(SkinCatalog.SystemSkinId, systemIsDark: false);
        var darkSys = SkinCatalog.Resolve(SkinCatalog.SystemSkinId, systemIsDark: true);
        Assert.Equal("fluent-light", lightSys.Id);
        Assert.Equal("fluent-dark", darkSys.Id);

        var ink = SkinCatalog.Resolve("ink-wash", systemIsDark: true);
        Assert.Equal("ink-wash", ink.Id);
        Assert.False(ink.IsDark);

        var cyber = SkinCatalog.Resolve("cyber-neon", systemIsDark: false);
        Assert.Equal("cyber-neon", cyber.Id);
        Assert.True(cyber.IsDark);

        var fallback = SkinCatalog.Resolve("does-not-exist", systemIsDark: true);
        Assert.Equal("fluent-dark", fallback.Id);
    }

    [Fact]
    public void UserSettings_ClampAndClone_PreserveAndBoundSkinFields()
    {
        var settings = new UserSettings
        {
            SkinId = "invalid-skin",
            PopupOpacity = 0.2,
            PopupCornerRadius = 99
        };

        settings.Clamp();
        Assert.Equal(SkinCatalog.SystemSkinId, settings.SkinId);
        Assert.Equal(UserSettings.MinPopupOpacity, settings.PopupOpacity);
        Assert.Equal(UserSettings.MaxPopupCornerRadius, settings.PopupCornerRadius);

        settings.SkinId = "sakura-blossom";
        settings.PopupOpacity = double.NaN;
        settings.PopupCornerRadius = -5;
        settings.Clamp();
        Assert.Equal("sakura-blossom", settings.SkinId);
        Assert.Equal(UserSettings.DefaultPopupOpacity, settings.PopupOpacity);
        Assert.Equal(UserSettings.MinPopupCornerRadius, settings.PopupCornerRadius);

        var clone = settings.Clone();
        Assert.Equal("sakura-blossom", clone.SkinId);
        Assert.Equal(settings.PopupOpacity, clone.PopupOpacity);
        Assert.Equal(settings.PopupCornerRadius, clone.PopupCornerRadius);
    }

    [Fact]
    public void SettingsStore_MigratesLegacyThemeWithoutSkinId_AndRoundTripsNewSkinFields()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(path, """{ "Theme": "Dark", "FontSize": 18 }""");

        var store = new SettingsStore(path);
        var (loaded, recovered, _) = store.Load();
        Assert.False(recovered);
        Assert.Equal("fluent-dark", loaded.SkinId);
        Assert.Equal(18, loaded.FontSize);

        loaded.SkinId = "imperial-gold";
        loaded.PopupOpacity = 0.88;
        loaded.PopupCornerRadius = 18;
        store.Save(loaded);

        var (reloaded, recovered2, _) = store.Load();
        Assert.False(recovered2);
        Assert.Equal("imperial-gold", reloaded.SkinId);
        Assert.Equal(0.88, reloaded.PopupOpacity, precision: 2);
        Assert.Equal(18, reloaded.PopupCornerRadius);
    }
}


using System.Text.RegularExpressions;
using System.Xml.Linq;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using Xunit;

namespace PinyinIme.Tests;

public sealed class UiLocalizationTests : IDisposable
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace SysNs = "clr-namespace:System;assembly=mscorlib";
    private static readonly Regex PlaceholderRegex = new(@"\{(\d+)(?:[^}]*)\}", RegexOptions.Compiled);

    private readonly string _tempDir;

    public UiLocalizationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_i18n_test_{Guid.NewGuid():N}");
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
    public void UserSettings_UiLanguage_DefaultsToVietnamese_ClonesAndClampsInvalidValues()
    {
        var defaults = new UserSettings();
        Assert.Equal(UiLanguage.Vietnamese, defaults.UiLanguage);

        defaults.UiLanguage = UiLanguage.Chinese;
        var clone = defaults.Clone();
        Assert.Equal(UiLanguage.Chinese, clone.UiLanguage);

        defaults.UiLanguage = UiLanguage.English;
        Assert.Equal(UiLanguage.Chinese, clone.UiLanguage);
        Assert.Equal(UiLanguage.English, defaults.Clone().UiLanguage);

        var invalid = new UserSettings { UiLanguage = (UiLanguage)999 };
        invalid.Clamp();
        Assert.Equal(UiLanguage.Vietnamese, invalid.UiLanguage);
    }

    [Fact]
    public void SettingsStore_RoundTripsUiLanguage_AndDefaultsLegacySettingsToVietnamese()
    {
        var path = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(path, """{ "FontSize": 18, "PageSize": 7 }""");

        var store = new SettingsStore(path);
        var (legacy, recovered, _) = store.Load();
        Assert.False(recovered);
        Assert.Equal(UiLanguage.Vietnamese, legacy.UiLanguage);

        legacy.UiLanguage = UiLanguage.English;
        store.Save(legacy);
        var (enLoaded, enRecovered, _) = store.Load();
        Assert.False(enRecovered);
        Assert.Equal(UiLanguage.English, enLoaded.UiLanguage);

        enLoaded.UiLanguage = UiLanguage.Chinese;
        store.Save(enLoaded);
        var (zhLoaded, zhRecovered, _) = store.Load();
        Assert.False(zhRecovered);
        Assert.Equal(UiLanguage.Chinese, zhLoaded.UiLanguage);

        // Invalid enum value saved in JSON should sanitize back to Vietnamese.
        File.WriteAllText(path, """{ "UiLanguage": 999 }""");
        var (sanitized, sanitizedRecovered, _) = store.Load();
        Assert.False(sanitizedRecovered);
        Assert.Equal(UiLanguage.Vietnamese, sanitized.UiLanguage);
    }

    [Fact]
    public void ResourceDictionaries_HaveFullKeyParity_ValidPlaceholders_AndDistinctTranslations()
    {
        var repoRoot = FindRepoRoot();
        var locDir = Path.Combine(repoRoot, "src", "PinyinIme.App", "Localization");

        var viPath = Path.Combine(locDir, "Strings.vi.xaml");
        var enPath = Path.Combine(locDir, "Strings.en.xaml");
        var zhPath = Path.Combine(locDir, "Strings.zh.xaml");

        Assert.True(File.Exists(viPath), $"Missing {viPath}");
        Assert.True(File.Exists(enPath), $"Missing {enPath}");
        Assert.True(File.Exists(zhPath), $"Missing {zhPath}");

        var vi = ParseStringDictionary(viPath);
        var en = ParseStringDictionary(enPath);
        var zh = ParseStringDictionary(zhPath);

        Assert.NotEmpty(vi);

        AssertKeySetParity("vi", vi, "en", en);
        AssertKeySetParity("vi", vi, "zh", zh);

        foreach (var key in vi.Keys)
        {
            var viPlaceholders = ExtractPlaceholderIndices(vi[key]);
            var enPlaceholders = ExtractPlaceholderIndices(en[key]);
            var zhPlaceholders = ExtractPlaceholderIndices(zh[key]);

            Assert.True(
                viPlaceholders.SetEquals(enPlaceholders),
                $"Format placeholder mismatch for key '{key}' between vi ({string.Join(",", viPlaceholders)}) and en ({string.Join(",", enPlaceholders)}).");
            Assert.True(
                viPlaceholders.SetEquals(zhPlaceholders),
                $"Format placeholder mismatch for key '{key}' between vi ({string.Join(",", viPlaceholders)}) and zh ({string.Join(",", zhPlaceholders)}).");
        }

        // Verify core UI labels are genuinely translated in en and zh (not copy-pasted Vietnamese).
        string[] coreKeys = ["Str_Settings_Title", "Str_Nav_General", "Str_Tray_Exit"];
        foreach (var key in coreKeys)
        {
            Assert.True(vi.ContainsKey(key), $"Core key '{key}' missing from Strings.vi.xaml");
            Assert.NotEqual(vi[key], en[key]);
            Assert.NotEqual(vi[key], zh[key]);
            Assert.NotEqual(en[key], zh[key]);
            Assert.True(ContainsCjkCharacter(zh[key]), $"Chinese translation for '{key}' ('{zh[key]}') should contain Chinese characters.");
        }

        // Verify all skins in SkinCatalog have matching localization keys.
        foreach (var choice in SkinCatalog.AllChoices)
        {
            var skinKey = $"Str_SkinName_{choice.Id.ToLowerInvariant().Replace('-', '_')}";
            Assert.True(vi.ContainsKey(skinKey), $"Missing skin key '{skinKey}' in Strings.vi.xaml");
            Assert.True(en.ContainsKey(skinKey), $"Missing skin key '{skinKey}' in Strings.en.xaml");
            Assert.True(zh.ContainsKey(skinKey), $"Missing skin key '{skinKey}' in Strings.zh.xaml");
        }
    }

    private static Dictionary<string, string> ParseStringDictionary(string filePath)
    {
        var doc = XDocument.Load(filePath);
        Assert.NotNull(doc.Root);

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in doc.Root!.Elements(SysNs + "String"))
        {
            var key = element.Attribute(XamlNs + "Key")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(key), $"Found sys:String without x:Key in {Path.GetFileName(filePath)}");
            Assert.True(result.TryAdd(key!, element.Value), $"Duplicate x:Key '{key}' in {Path.GetFileName(filePath)}");
            Assert.False(string.IsNullOrWhiteSpace(element.Value), $"Empty or whitespace value for key '{key}' in {Path.GetFileName(filePath)}");
        }

        return result;
    }

    private static void AssertKeySetParity(
        string leftName,
        Dictionary<string, string> left,
        string rightName,
        Dictionary<string, string> right)
    {
        var missingInRight = left.Keys.Except(right.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var extraInRight = right.Keys.Except(left.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.True(
            missingInRight.Count == 0 && extraInRight.Count == 0,
            $"Key parity mismatch between {leftName} and {rightName}. " +
            $"Missing in {rightName}: [{string.Join(", ", missingInRight)}]. " +
            $"Extra in {rightName}: [{string.Join(", ", extraInRight)}].");
    }

    private static HashSet<int> ExtractPlaceholderIndices(string value)
    {
        var indices = new HashSet<int>();
        foreach (Match match in PlaceholderRegex.Matches(value))
        {
            if (int.TryParse(match.Groups[1].Value, out var index))
            {
                indices.Add(index);
            }
        }

        return indices;
    }

    private static bool ContainsCjkCharacter(string text)
        => text.Any(ch => ch >= '\u4E00' && ch <= '\u9FFF');

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "pinyin.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException($"Could not locate pinyin.sln walking up from {AppContext.BaseDirectory}");
    }
}

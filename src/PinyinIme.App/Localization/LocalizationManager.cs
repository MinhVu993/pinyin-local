using System.Globalization;
using System.Windows;
using PinyinIme.Core.Models;

namespace PinyinIme.App.Localization;

public static class LocalizationManager
{
    private const string LocalizationMarkerKey = "__PinyinImeUiLanguage";

    private static readonly object FallbackLock = new();
    private static ResourceDictionary? _cachedFallbackDictionary;
    private static bool _fallbackLoadAttempted;

    public static UiLanguage CurrentLanguage { get; private set; } = UiLanguage.Vietnamese;

    public static event Action<UiLanguage>? LanguageChanged;

    public static string GetResourceUri(UiLanguage language) => language switch
    {
        UiLanguage.English => "Localization/Strings.en.xaml",
        UiLanguage.Chinese => "Localization/Strings.zh.xaml",
        _ => "Localization/Strings.vi.xaml"
    };

    public static void ApplyLanguage(UiLanguage language)
    {
        var normalized = Enum.IsDefined(language) ? language : UiLanguage.Vietnamese;
        var app = System.Windows.Application.Current;
        if (app is null)
        {
            CurrentLanguage = normalized;
            LanguageChanged?.Invoke(normalized);
            return;
        }

        void SwapDictionary()
        {
            var dict = new ResourceDictionary
            {
                Source = new Uri(GetResourceUri(normalized), UriKind.Relative)
            };
            dict[LocalizationMarkerKey] = normalized.ToString();

            var merged = app.Resources.MergedDictionaries;
            var replaced = false;

            for (var i = 0; i < merged.Count; i++)
            {
                var existing = merged[i];
                var source = existing.Source?.OriginalString;
                var isOldLocalization = existing.Contains(LocalizationMarkerKey) ||
                                        (source is not null &&
                                         (source.EndsWith("Strings.vi.xaml", StringComparison.OrdinalIgnoreCase) ||
                                          source.EndsWith("Strings.en.xaml", StringComparison.OrdinalIgnoreCase) ||
                                          source.EndsWith("Strings.zh.xaml", StringComparison.OrdinalIgnoreCase)));
                if (isOldLocalization)
                {
                    merged[i] = dict;
                    replaced = true;
                    break;
                }
            }

            if (!replaced)
            {
                merged.Add(dict);
            }

            CurrentLanguage = normalized;
            LanguageChanged?.Invoke(normalized);
        }

        if (app.Dispatcher.CheckAccess())
        {
            SwapDictionary();
        }
        else
        {
            app.Dispatcher.Invoke(SwapDictionary);
        }
    }

    public static string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        var found = TryGet(key);
        return found ?? key;
    }

    public static string Format(string key, params object[] args)
    {
        var template = Get(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    public static string GetSkinDisplayName(string skinId, string fallback)
    {
        if (string.IsNullOrWhiteSpace(skinId))
        {
            return fallback;
        }

        var normalizedSegment = skinId.Trim().ToLowerInvariant().Replace('-', '_');
        var found = TryGet($"Str_SkinName_{normalizedSegment}");
        return string.IsNullOrEmpty(found) ? fallback : found;
    }

    public static string GetSkinCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return string.Empty;
        }

        var key = category.Trim() switch
        {
            "Tự động" => "Str_SkinCat_Auto",
            "Cơ bản" => "Str_SkinCat_Basic",
            "Á Đông" => "Str_SkinCat_EastAsia",
            "Pastel" => "Str_SkinCat_Pastel",
            "Neon" => "Str_SkinCat_Neon",
            "Đêm" => "Str_SkinCat_Night",
            "Hiện đại" => "Str_SkinCat_Modern",
            _ => null
        };

        if (key is null)
        {
            return category;
        }

        var found = TryGet(key);
        return string.IsNullOrEmpty(found) ? category : found;
    }

    private static string? TryGet(string key)
    {
        var app = System.Windows.Application.Current;
        if (app is not null && app.TryFindResource(key) is string resourceValue)
        {
            return resourceValue;
        }

        var fallbackDict = GetFallbackDictionary();
        if (fallbackDict is not null && fallbackDict.Contains(key) && fallbackDict[key] is string fallbackValue)
        {
            return fallbackValue;
        }

        return null;
    }

    private static ResourceDictionary? GetFallbackDictionary()
    {
        if (_fallbackLoadAttempted)
        {
            return _cachedFallbackDictionary;
        }

        lock (FallbackLock)
        {
            if (_fallbackLoadAttempted)
            {
                return _cachedFallbackDictionary;
            }

            _fallbackLoadAttempted = true;
            try
            {
                _cachedFallbackDictionary = new ResourceDictionary
                {
                    Source = new Uri(
                        "pack://application:,,,/PinyinIme.App;component/Localization/Strings.vi.xaml",
                        UriKind.Absolute)
                };
            }
            catch
            {
                _cachedFallbackDictionary = null;
            }

            return _cachedFallbackDictionary;
        }
    }
}

using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PinyinIme.Core.Models;

namespace PinyinIme.App.Services;

public static class ThemeManager
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";
    private const string DynamicSkinMarkerKey = "__PinyinImeDynamicSkin";

    public static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            var value = key?.GetValue(AppsUseLightThemeValue);
            return value is int intVal && intVal == 0;
        }
        catch
        {
            return false;
        }
    }

    public static void ApplyTheme(ThemePreference preference)
    {
        var skinId = preference switch
        {
            ThemePreference.Light => SkinCatalog.FluentLightId,
            ThemePreference.Dark => SkinCatalog.FluentDarkId,
            _ => SkinCatalog.SystemSkinId
        };

        ApplySkin(skinId);
    }

    public static SkinDefinition ApplySkin(string? skinId)
    {
        var resolved = SkinCatalog.Resolve(skinId, IsSystemDarkMode());
        var app = System.Windows.Application.Current;
        if (app is null)
        {
            return resolved;
        }

        void SwapDictionary()
        {
            var dict = BuildSkinDictionary(resolved);
            var merged = app.Resources.MergedDictionaries;

            for (var i = 0; i < merged.Count; i++)
            {
                var existing = merged[i];
                var source = existing.Source?.OriginalString;
                var isOldSkin = existing.Contains(DynamicSkinMarkerKey) ||
                                (source is not null &&
                                 (source.EndsWith("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                                  source.EndsWith("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase)));
                if (isOldSkin)
                {
                    merged[i] = dict;
                    return;
                }
            }

            merged.Insert(0, dict);
        }

        if (app.Dispatcher.CheckAccess())
        {
            SwapDictionary();
        }
        else
        {
            app.Dispatcher.Invoke(SwapDictionary);
        }

        return resolved;
    }

    public static ResourceDictionary BuildSkinDictionary(SkinDefinition skin)
    {
        var dict = new ResourceDictionary
        {
            [DynamicSkinMarkerKey] = skin.Id,
            ["ImeSurfaceBrush"] = CreateSolidBrush(skin.SurfaceBg),
            ["ImeWindowBgBrush"] = CreateSolidBrush(skin.WindowBg),
            ["ImeSidebarBgBrush"] = CreateSolidBrush(skin.SidebarBg),
            ["ImeBorderBrush"] = CreateSolidBrush(skin.BorderColor),
            ["ImeDividerBrush"] = CreateSolidBrush(skin.DividerColor),
            ["ImeTextBrush"] = CreateSolidBrush(skin.TextColor),
            ["ImeSubTextBrush"] = CreateSolidBrush(skin.SubTextColor),
            ["ImeMutedBrush"] = CreateSolidBrush(skin.MutedColor),
            ["ImeAccentBrush"] = CreateSolidBrush(skin.AccentColor),
            ["ImeAccentSoftBrush"] = CreateSolidBrush(skin.AccentSoftColor),
            ["ImeBadgeBgBrush"] = CreateSolidBrush(skin.BadgeBgColor),
            ["ImeBadgeTextBrush"] = CreateSolidBrush(skin.BadgeTextColor),
            ["ImeHoverBgBrush"] = CreateSolidBrush(skin.HoverBgColor),
            ["ImeShadowColor"] = ParseColor(skin.ShadowColor),
            ["ImePopupBackgroundBrush"] = CreateGradientBrush(
                skin.SurfaceBg,
                skin.SurfaceBgEnd,
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1)),
            ["ImeHeaderBackgroundBrush"] = CreateGradientBrush(
                skin.HeaderBg,
                skin.HeaderBgEnd,
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 0))
        };

        return dict;
    }

    public static SolidColorBrush CreateSolidBrush(string hex)
    {
        var brush = new SolidColorBrush(ParseColor(hex));
        brush.Freeze();
        return brush;
    }

    public static LinearGradientBrush CreateGradientBrush(
        string startHex,
        string endHex,
        System.Windows.Point startPoint,
        System.Windows.Point endPoint)
    {
        var brush = new LinearGradientBrush(ParseColor(startHex), ParseColor(endHex), startPoint, endPoint);
        brush.Freeze();
        return brush;
    }

    public static System.Windows.Media.Color ParseColor(string hex)
    {
        return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
    }
}

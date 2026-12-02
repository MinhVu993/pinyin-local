using System.Windows;
using Microsoft.Win32;
using PinyinIme.Core.Models;

namespace PinyinIme.App.Services;

public static class ThemeManager
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    private static readonly Uri LightThemeUri = new("Themes/LightTheme.xaml", UriKind.Relative);
    private static readonly Uri DarkThemeUri = new("Themes/DarkTheme.xaml", UriKind.Relative);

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
        var app = System.Windows.Application.Current;
        if (app is null)
        {
            return;
        }

        var useDark = preference switch
        {
            ThemePreference.Dark => true,
            ThemePreference.Light => false,
            _ => IsSystemDarkMode()
        };

        void SwapDictionary()
        {
            var merged = app.Resources.MergedDictionaries;
            var targetUri = useDark ? DarkThemeUri : LightThemeUri;

            for (var i = 0; i < merged.Count; i++)
            {
                var source = merged[i].Source?.OriginalString;
                if (source is not null &&
                    (source.EndsWith("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                     source.EndsWith("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    if (string.Equals(source, targetUri.OriginalString, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    merged[i] = new ResourceDictionary { Source = targetUri };
                    return;
                }
            }

            merged.Insert(0, new ResourceDictionary { Source = targetUri });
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
}

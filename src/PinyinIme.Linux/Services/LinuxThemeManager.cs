using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using PinyinIme.Core.Models;

namespace PinyinIme.Linux.Services;

/// <summary>
/// Resolves any of the 10 built-in skins (plus "system") from <see cref="SkinCatalog"/>
/// and applies dynamic <see cref="SolidColorBrush"/> resources and <see cref="ThemeVariant"/>
/// to the active Avalonia application.
/// </summary>
public static class LinuxThemeManager
{
    public static SkinDefinition ApplySkin(string? skinId)
    {
        var app = Application.Current;
        var isSystemDark = app?.ActualThemeVariant == ThemeVariant.Dark;
        var skin = SkinCatalog.Resolve(skinId, isSystemDark);

        if (app is null)
        {
            return skin;
        }

        app.RequestedThemeVariant = skin.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;

        var res = app.Resources;
        res["ImeSurfaceBrush"] = CreateBrush(skin.SurfaceBg);
        res["ImeWindowBgBrush"] = CreateBrush(skin.WindowBg);
        res["ImeSidebarBgBrush"] = CreateBrush(skin.SidebarBg);
        res["ImeBorderBrush"] = CreateBrush(skin.BorderColor);
        res["ImeDividerBrush"] = CreateBrush(skin.DividerColor);
        res["ImeTextBrush"] = CreateBrush(skin.TextColor);
        res["ImeSubTextBrush"] = CreateBrush(skin.SubTextColor);
        res["ImeMutedBrush"] = CreateBrush(skin.MutedColor);
        res["ImeAccentBrush"] = CreateBrush(skin.AccentColor);
        res["ImeAccentSoftBrush"] = CreateBrush(skin.AccentSoftColor);
        res["ImeBadgeBgBrush"] = CreateBrush(skin.BadgeBgColor);
        res["ImeBadgeTextBrush"] = CreateBrush(skin.BadgeTextColor);
        res["ImeHoverBgBrush"] = CreateBrush(skin.HoverBgColor);

        return skin;
    }

    public static SolidColorBrush CreateBrush(string hex) => new(Color.Parse(hex));
}

namespace PinyinIme.Core.Models;

public sealed record SkinDefinition(
    string Id,
    string DisplayName,
    string Category,
    bool IsDark,
    string SurfaceBg,
    string SurfaceBgEnd,
    string WindowBg,
    string SidebarBg,
    string HeaderBg,
    string HeaderBgEnd,
    string BorderColor,
    string DividerColor,
    string TextColor,
    string SubTextColor,
    string MutedColor,
    string AccentColor,
    string AccentSoftColor,
    string BadgeBgColor,
    string BadgeTextColor,
    string HoverBgColor,
    string ShadowColor,
    double DefaultOpacity,
    int DefaultCornerRadius);

public sealed record SkinChoice(
    string Id,
    string DisplayName,
    string Category,
    string PreviewBg,
    string PreviewAccent,
    string PreviewBorder);

public static class SkinCatalog
{
    public const string SystemSkinId = "system";
    public const string FluentLightId = "fluent-light";
    public const string FluentDarkId = "fluent-dark";

    private static readonly SkinDefinition FluentLight = new(
        Id: FluentLightId,
        DisplayName: "Sáng Thanh Lịch",
        Category: "Cơ bản",
        IsDark: false,
        SurfaceBg: "#FFFFFF",
        SurfaceBgEnd: "#F8FAFC",
        WindowBg: "#FAFAFA",
        SidebarBg: "#F3F4F6",
        HeaderBg: "#FFFFFF",
        HeaderBgEnd: "#F8FAFC",
        BorderColor: "#DCE1E8",
        DividerColor: "#EEF2F6",
        TextColor: "#111827",
        SubTextColor: "#4B5563",
        MutedColor: "#6B7280",
        AccentColor: "#2563EB",
        AccentSoftColor: "#EFF6FF",
        BadgeBgColor: "#F1F5F9",
        BadgeTextColor: "#334155",
        HoverBgColor: "#F8FAFC",
        ShadowColor: "#220F172A",
        DefaultOpacity: 0.98,
        DefaultCornerRadius: 12);

    private static readonly SkinDefinition FluentDark = new(
        Id: FluentDarkId,
        DisplayName: "Đêm Tối Giản",
        Category: "Cơ bản",
        IsDark: true,
        SurfaceBg: "#1E2128",
        SurfaceBgEnd: "#181B22",
        WindowBg: "#17191F",
        SidebarBg: "#1A1D24",
        HeaderBg: "#222630",
        HeaderBgEnd: "#1E2128",
        BorderColor: "#323744",
        DividerColor: "#2C313D",
        TextColor: "#F3F4F6",
        SubTextColor: "#CBD5E1",
        MutedColor: "#94A3B8",
        AccentColor: "#60A5FA",
        AccentSoftColor: "#263B59",
        BadgeBgColor: "#2B303C",
        BadgeTextColor: "#CBD5E1",
        HoverBgColor: "#252932",
        ShadowColor: "#80000000",
        DefaultOpacity: 0.97,
        DefaultCornerRadius: 12);

    public static IReadOnlyList<SkinDefinition> AllSkins { get; } =
    [
        FluentLight,
        FluentDark,
        new SkinDefinition(
            Id: "ink-wash",
            DisplayName: "Thủy Mặc Giang Nam",
            Category: "Á Đông",
            IsDark: false,
            SurfaceBg: "#F7F3EA",
            SurfaceBgEnd: "#EDE6D6",
            WindowBg: "#F4EFE4",
            SidebarBg: "#ECE5D5",
            HeaderBg: "#F3ECDD",
            HeaderBgEnd: "#EAE0CA",
            BorderColor: "#D6CBB8",
            DividerColor: "#E3DAC8",
            TextColor: "#1F2328",
            SubTextColor: "#4A463F",
            MutedColor: "#787166",
            AccentColor: "#B91C1C",
            AccentSoftColor: "#F6E2DF",
            BadgeBgColor: "#E6DEC9",
            BadgeTextColor: "#4A4035",
            HoverBgColor: "#EFE8D8",
            ShadowColor: "#292D2314",
            DefaultOpacity: 0.97,
            DefaultCornerRadius: 10),
        new SkinDefinition(
            Id: "imperial-gold",
            DisplayName: "Cố Cung Chu Sa",
            Category: "Á Đông",
            IsDark: true,
            SurfaceBg: "#2A1215",
            SurfaceBgEnd: "#1B0A0D",
            WindowBg: "#1A0B0E",
            SidebarBg: "#220E11",
            HeaderBg: "#3A161B",
            HeaderBgEnd: "#281013",
            BorderColor: "#6B3A2C",
            DividerColor: "#451E22",
            TextColor: "#FBF5E6",
            SubTextColor: "#E7D5B8",
            MutedColor: "#B89A78",
            AccentColor: "#F59E0B",
            AccentSoftColor: "#4A2716",
            BadgeBgColor: "#421B20",
            BadgeTextColor: "#FCD34D",
            HoverBgColor: "#36171C",
            ShadowColor: "#88000000",
            DefaultOpacity: 0.97,
            DefaultCornerRadius: 10),
        new SkinDefinition(
            Id: "sakura-blossom",
            DisplayName: "Hoa Anh Đào",
            Category: "Pastel",
            IsDark: false,
            SurfaceBg: "#FFF7FA",
            SurfaceBgEnd: "#FCE8F3",
            WindowBg: "#FFF4F8",
            SidebarBg: "#FDEBF3",
            HeaderBg: "#FFF0F6",
            HeaderBgEnd: "#FDE2EE",
            BorderColor: "#F5C2D7",
            DividerColor: "#F9D6E6",
            TextColor: "#3B1728",
            SubTextColor: "#6E3550",
            MutedColor: "#9B627E",
            AccentColor: "#DB2777",
            AccentSoftColor: "#FCE0EE",
            BadgeBgColor: "#FAD8EA",
            BadgeTextColor: "#9D174D",
            HoverBgColor: "#FDEBF3",
            ShadowColor: "#269D174D",
            DefaultOpacity: 0.96,
            DefaultCornerRadius: 16),
        new SkinDefinition(
            Id: "jade-mist",
            DisplayName: "Ngọc Bích Thanh Nhã",
            Category: "Á Đông",
            IsDark: false,
            SurfaceBg: "#F2FCF9",
            SurfaceBgEnd: "#E3F6F0",
            WindowBg: "#EFFAF6",
            SidebarBg: "#E6F6F1",
            HeaderBg: "#E9F9F4",
            HeaderBgEnd: "#DCF3EC",
            BorderColor: "#B7E4D8",
            DividerColor: "#D0EDE5",
            TextColor: "#11322A",
            SubTextColor: "#2F5E53",
            MutedColor: "#5D8A7E",
            AccentColor: "#0D9488",
            AccentSoftColor: "#D5F2EA",
            BadgeBgColor: "#CCF0E6",
            BadgeTextColor: "#115E59",
            HoverBgColor: "#E4F7F1",
            ShadowColor: "#240D9488",
            DefaultOpacity: 0.96,
            DefaultCornerRadius: 14),
        new SkinDefinition(
            Id: "matcha-latte",
            DisplayName: "Trà Sữa Matcha",
            Category: "Pastel",
            IsDark: false,
            SurfaceBg: "#F6F8EE",
            SurfaceBgEnd: "#EBF1DD",
            WindowBg: "#F3F6EA",
            SidebarBg: "#EBF0DD",
            HeaderBg: "#F1F5E5",
            HeaderBgEnd: "#E5EDD3",
            BorderColor: "#CDD9B3",
            DividerColor: "#DDE6C8",
            TextColor: "#24301B",
            SubTextColor: "#4C5E3E",
            MutedColor: "#758766",
            AccentColor: "#5B8A3C",
            AccentSoftColor: "#E1EBC9",
            BadgeBgColor: "#DCE7C1",
            BadgeTextColor: "#3B5E24",
            HoverBgColor: "#ECF2DE",
            ShadowColor: "#243B5E24",
            DefaultOpacity: 0.97,
            DefaultCornerRadius: 14),
        new SkinDefinition(
            Id: "cyber-neon",
            DisplayName: "Cyberpunk Neon",
            Category: "Neon",
            IsDark: true,
            SurfaceBg: "#110D22",
            SurfaceBgEnd: "#191130",
            WindowBg: "#0D0A1A",
            SidebarBg: "#130E26",
            HeaderBg: "#1A1233",
            HeaderBgEnd: "#120D24",
            BorderColor: "#22D3EE",
            DividerColor: "#2E1F54",
            TextColor: "#F1F5F9",
            SubTextColor: "#CBD5E1",
            MutedColor: "#94A3B8",
            AccentColor: "#22D3EE",
            AccentSoftColor: "#3B1B4A",
            BadgeBgColor: "#27184A",
            BadgeTextColor: "#F472B6",
            HoverBgColor: "#1E153B",
            ShadowColor: "#5522D3EE",
            DefaultOpacity: 0.95,
            DefaultCornerRadius: 10),
        new SkinDefinition(
            Id: "nord-aurora",
            DisplayName: "Cực Quang Nord",
            Category: "Đêm",
            IsDark: true,
            SurfaceBg: "#242933",
            SurfaceBgEnd: "#2E3440",
            WindowBg: "#1F242D",
            SidebarBg: "#242933",
            HeaderBg: "#2B303C",
            HeaderBgEnd: "#242933",
            BorderColor: "#434C5E",
            DividerColor: "#3B4252",
            TextColor: "#ECEFF4",
            SubTextColor: "#D8DEE9",
            MutedColor: "#9AA5B8",
            AccentColor: "#88C0D0",
            AccentSoftColor: "#354454",
            BadgeBgColor: "#3B4252",
            BadgeTextColor: "#88C0D0",
            HoverBgColor: "#323846",
            ShadowColor: "#75000000",
            DefaultOpacity: 0.96,
            DefaultCornerRadius: 12),
        new SkinDefinition(
            Id: "frosted-glass",
            DisplayName: "Kính Mờ Sương Mai",
            Category: "Hiện đại",
            IsDark: false,
            SurfaceBg: "#F7FBFF",
            SurfaceBgEnd: "#EAF3FF",
            WindowBg: "#F4F9FF",
            SidebarBg: "#EDF4FE",
            HeaderBg: "#FFFFFF",
            HeaderBgEnd: "#EDF5FF",
            BorderColor: "#BFDBFE",
            DividerColor: "#DBEAFE",
            TextColor: "#0F172A",
            SubTextColor: "#334155",
            MutedColor: "#64748B",
            AccentColor: "#3B82F6",
            AccentSoftColor: "#DBEAFE",
            BadgeBgColor: "#E0ECFF",
            BadgeTextColor: "#1D4ED8",
            HoverBgColor: "#EFF6FF",
            ShadowColor: "#2B2563EB",
            DefaultOpacity: 0.88,
            DefaultCornerRadius: 18)
    ];

    private static readonly Dictionary<string, SkinDefinition> SkinsById =
        AllSkins.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<SkinChoice> AllChoices { get; } = BuildChoices();

    private static IReadOnlyList<SkinChoice> BuildChoices()
    {
        var list = new List<SkinChoice>(AllSkins.Count + 1)
        {
            new(SystemSkinId, "Theo Windows", "Tự động", "#FFFFFF", "#2563EB", "#94A3B8")
        };

        foreach (var skin in AllSkins)
        {
            list.Add(new SkinChoice(
                skin.Id,
                skin.DisplayName,
                skin.Category,
                skin.SurfaceBg,
                skin.AccentColor,
                skin.BorderColor));
        }

        return list;
    }

    public static bool IsValidSkinId(string? skinId)
    {
        if (string.IsNullOrWhiteSpace(skinId))
        {
            return false;
        }

        var trimmed = skinId.Trim();
        return string.Equals(trimmed, SystemSkinId, StringComparison.OrdinalIgnoreCase)
               || SkinsById.ContainsKey(trimmed);
    }

    public static string NormalizeSkinId(string? skinId)
    {
        if (string.IsNullOrWhiteSpace(skinId))
        {
            return SystemSkinId;
        }

        var trimmed = skinId.Trim();
        if (string.Equals(trimmed, SystemSkinId, StringComparison.OrdinalIgnoreCase))
        {
            return SystemSkinId;
        }

        return SkinsById.TryGetValue(trimmed, out var skin) ? skin.Id : SystemSkinId;
    }

    public static SkinDefinition Resolve(string? skinId, bool systemIsDark)
    {
        if (!string.IsNullOrWhiteSpace(skinId) &&
            !string.Equals(skinId.Trim(), SystemSkinId, StringComparison.OrdinalIgnoreCase) &&
            SkinsById.TryGetValue(skinId.Trim(), out var found))
        {
            return found;
        }

        return systemIsDark ? FluentDark : FluentLight;
    }

    public static SkinDefinition? TryGetExplicitSkin(string? skinId)
    {
        if (string.IsNullOrWhiteSpace(skinId))
        {
            return null;
        }

        return SkinsById.TryGetValue(skinId.Trim(), out var found) ? found : null;
    }
}


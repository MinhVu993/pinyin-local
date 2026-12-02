using System.Windows.Media;
using PinyinIme.App.Localization;
using PinyinIme.App.Services;
using PinyinIme.Core.Models;

namespace PinyinIme.App.ViewModels;

public sealed class SkinCardViewModel : ObservableObject
{
    private readonly string _rawDisplayName;
    private readonly string _rawCategory;
    private bool _isSelected;

    public SkinCardViewModel(SkinChoice choice, bool isSelected)
    {
        Id = choice.Id;
        _rawDisplayName = choice.DisplayName;
        _rawCategory = choice.Category;
        _isSelected = isSelected;

        var explicitSkin = SkinCatalog.TryGetExplicitSkin(choice.Id);
        if (explicitSkin is not null)
        {
            SwatchBgBrush = ThemeManager.CreateGradientBrush(
                explicitSkin.SurfaceBg,
                explicitSkin.SurfaceBgEnd,
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1));
            SwatchHeaderBrush = ThemeManager.CreateGradientBrush(
                explicitSkin.HeaderBg,
                explicitSkin.HeaderBgEnd,
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 0));
            SwatchAccentBrush = ThemeManager.CreateSolidBrush(explicitSkin.AccentColor);
            SwatchBorderBrush = ThemeManager.CreateSolidBrush(explicitSkin.BorderColor);
            SwatchTextBrush = ThemeManager.CreateSolidBrush(explicitSkin.TextColor);
        }
        else
        {
            // "Theo Windows" dual Light/Dark diagonal preview swatch
            SwatchBgBrush = ThemeManager.CreateGradientBrush(
                "#FFFFFF",
                "#1E2128",
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1));
            SwatchHeaderBrush = ThemeManager.CreateGradientBrush(
                "#F3F4F6",
                "#222630",
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 0));
            SwatchAccentBrush = ThemeManager.CreateSolidBrush("#2563EB");
            SwatchBorderBrush = ThemeManager.CreateSolidBrush("#94A3B8");
            SwatchTextBrush = ThemeManager.CreateSolidBrush("#111827");
        }
    }

    public string Id { get; }
    public string DisplayName => LocalizationManager.GetSkinDisplayName(Id, _rawDisplayName);
    public string Category => LocalizationManager.GetSkinCategory(_rawCategory);
    public System.Windows.Media.Brush SwatchBgBrush { get; }
    public System.Windows.Media.Brush SwatchHeaderBrush { get; }
    public System.Windows.Media.Brush SwatchAccentBrush { get; }
    public System.Windows.Media.Brush SwatchBorderBrush { get; }
    public System.Windows.Media.Brush SwatchTextBrush { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Category));
    }
}


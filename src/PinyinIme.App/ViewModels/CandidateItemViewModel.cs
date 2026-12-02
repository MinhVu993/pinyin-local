namespace PinyinIme.App.ViewModels;

public sealed class CandidateItemViewModel : ObservableObject
{
    private int _indexOnPage;
    private string _displayNumber = string.Empty;
    private string _displayText = string.Empty;
    private string _pinyinTone = string.Empty;
    private string _hanViet = string.Empty;
    private string _meaningVi = string.Empty;
    private bool _showPinyinTone = true;
    private bool _showHanViet = true;
    private bool _showVietnameseMeaning = true;
    private bool _isSelected;
    private double _fontSize = 16;

    public int IndexOnPage
    {
        get => _indexOnPage;
        set => SetProperty(ref _indexOnPage, value);
    }

    public string DisplayNumber
    {
        get => _displayNumber;
        set => SetProperty(ref _displayNumber, value);
    }

    public string DisplayText
    {
        get => _displayText;
        set => SetProperty(ref _displayText, value);
    }

    public string PinyinTone
    {
        get => _pinyinTone;
        set
        {
            if (SetProperty(ref _pinyinTone, value))
            {
                OnPropertyChanged(nameof(HasPinyinTone));
                OnPropertyChanged(nameof(IsPinyinVisible));
                OnPropertyChanged(nameof(ShowHanVietSeparator));
                OnPropertyChanged(nameof(ShowMeaningSeparator));
            }
        }
    }

    public string HanViet
    {
        get => _hanViet;
        set
        {
            if (SetProperty(ref _hanViet, value))
            {
                OnPropertyChanged(nameof(HasHanViet));
                OnPropertyChanged(nameof(IsHanVietVisible));
                OnPropertyChanged(nameof(ShowHanVietSeparator));
                OnPropertyChanged(nameof(ShowMeaningSeparator));
            }
        }
    }

    public string MeaningVi
    {
        get => _meaningVi;
        set
        {
            if (SetProperty(ref _meaningVi, value))
            {
                OnPropertyChanged(nameof(HasMeaningVi));
                OnPropertyChanged(nameof(IsMeaningVisible));
                OnPropertyChanged(nameof(ShowMeaningSeparator));
            }
        }
    }

    public bool HasPinyinTone => !string.IsNullOrWhiteSpace(_pinyinTone);
    public bool HasHanViet => !string.IsNullOrWhiteSpace(_hanViet);
    public bool HasMeaningVi => !string.IsNullOrWhiteSpace(_meaningVi);

    public bool ShowPinyinTone
    {
        get => _showPinyinTone;
        set
        {
            if (SetProperty(ref _showPinyinTone, value))
            {
                OnPropertyChanged(nameof(IsPinyinVisible));
                OnPropertyChanged(nameof(ShowHanVietSeparator));
                OnPropertyChanged(nameof(ShowMeaningSeparator));
            }
        }
    }

    public bool ShowHanViet
    {
        get => _showHanViet;
        set
        {
            if (SetProperty(ref _showHanViet, value))
            {
                OnPropertyChanged(nameof(IsHanVietVisible));
                OnPropertyChanged(nameof(ShowHanVietSeparator));
                OnPropertyChanged(nameof(ShowMeaningSeparator));
            }
        }
    }

    public bool ShowVietnameseMeaning
    {
        get => _showVietnameseMeaning;
        set
        {
            if (SetProperty(ref _showVietnameseMeaning, value))
            {
                OnPropertyChanged(nameof(IsMeaningVisible));
                OnPropertyChanged(nameof(ShowMeaningSeparator));
            }
        }
    }

    public bool IsPinyinVisible => _showPinyinTone && HasPinyinTone;
    public bool IsHanVietVisible => _showHanViet && HasHanViet;
    public bool IsMeaningVisible => _showVietnameseMeaning && HasMeaningVi;

    public bool ShowHanVietSeparator => IsHanVietVisible && IsPinyinVisible;
    public bool ShowMeaningSeparator => IsMeaningVisible && (IsPinyinVisible || IsHanVietVisible);

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public double FontSize
    {
        get => _fontSize;
        set => SetProperty(ref _fontSize, value);
    }
}

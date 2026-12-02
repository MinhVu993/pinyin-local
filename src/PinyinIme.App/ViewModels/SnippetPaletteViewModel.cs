using System.Collections.ObjectModel;
using PinyinIme.App.Localization;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.App.ViewModels;

public sealed record SnippetPaletteItem(
    SnippetEntry Entry,
    string TriggerDisplay,
    string Title,
    string Category,
    string SingleLinePreview);

public sealed class SnippetPaletteCategoryChip : ObservableObject
{
    private bool _isSelected;

    public SnippetPaletteCategoryChip(string name, bool isSelected = false)
    {
        Name = name;
        _isSelected = isSelected;
    }

    public string Name { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class SnippetPaletteViewModel : ObservableObject
{
    private const int MaxAllCategoryResults = 100;
    private const int SingleLinePreviewMaxChars = 64;

    private static string AllCategoryLabel => LocalizationManager.Get("Str_Common_All");

    private static bool IsAllCategory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var trimmed = value.Trim();
        return string.Equals(trimmed, AllCategoryLabel, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Tất cả", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "All", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "全部", StringComparison.OrdinalIgnoreCase);
    }

    private readonly ISnippetStore _snippetStore;
    private readonly IScriptConverter _scriptConverter;
    private readonly Func<string?>? _clipboardTextProvider;

    private ChineseScriptMode _scriptMode = ChineseScriptMode.Simplified;
    private string _searchQuery = string.Empty;
    private string _selectedCategory;
    private bool _isAllCategorySelected = true;
    private SnippetPaletteItem? _selectedItem;
    private string _livePreviewText = string.Empty;

    public SnippetPaletteViewModel(
        ISnippetStore snippetStore,
        IScriptConverter scriptConverter,
        Func<string?>? clipboardTextProvider = null)
    {
        _snippetStore = snippetStore ?? throw new ArgumentNullException(nameof(snippetStore));
        _scriptConverter = scriptConverter ?? throw new ArgumentNullException(nameof(scriptConverter));
        _clipboardTextProvider = clipboardTextProvider;
        _selectedCategory = AllCategoryLabel;

        SelectCategoryCommand = new RelayCommand<string>(SelectCategory);
        CommitSelectedCommand = new RelayCommand(CommitSelected, () => SelectedItem is not null);
    }

    public event Action<SnippetEntry, ExpandedSnippet>? SnippetCommitted;

    public ObservableCollection<SnippetPaletteCategoryChip> CategoryChips { get; } = new();

    public ObservableCollection<SnippetPaletteItem> Items { get; } = new();

    public RelayCommand<string> SelectCategoryCommand { get; }

    public RelayCommand CommitSelectedCommand { get; }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            var normalized = value ?? string.Empty;
            if (SetProperty(ref _searchQuery, normalized))
            {
                RebuildItems();
            }
        }
    }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            var isAll = IsAllCategory(value);
            var normalized = isAll ? AllCategoryLabel : value!.Trim();
            if (_isAllCategorySelected != isAll || !string.Equals(_selectedCategory, normalized, StringComparison.Ordinal))
            {
                _isAllCategorySelected = isAll;
                _selectedCategory = normalized;
                OnPropertyChanged();
                SyncCategoryChipSelection();
                RebuildItems();
            }
        }
    }

    public SnippetPaletteItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(HasNoSelection));
                UpdateLivePreview();
                CommitSelectedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string LivePreviewText
    {
        get => _livePreviewText;
        private set => SetProperty(ref _livePreviewText, value);
    }

    public bool HasItems => Items.Count > 0;

    public bool IsEmpty => Items.Count == 0;

    public bool HasSelection => SelectedItem is not null;

    public bool HasNoSelection => SelectedItem is null;

    public string ResultCountText => LocalizationManager.Format("Str_Palette_ResultCountFormat", Items.Count);

    public void RefreshLocalizedStrings()
    {
        if (_isAllCategorySelected)
        {
            _selectedCategory = AllCategoryLabel;
            OnPropertyChanged(nameof(SelectedCategory));
        }

        RebuildCategoryChips();
        OnPropertyChanged(nameof(ResultCountText));
        UpdateLivePreview();
    }

    public void Refresh(ChineseScriptMode scriptMode, bool clearQuery = true)
    {
        _scriptMode = scriptMode;

        if (clearQuery)
        {
            if (_searchQuery.Length > 0)
            {
                _searchQuery = string.Empty;
                OnPropertyChanged(nameof(SearchQuery));
            }

            if (!_isAllCategorySelected || !string.Equals(_selectedCategory, AllCategoryLabel, StringComparison.Ordinal))
            {
                _isAllCategorySelected = true;
                _selectedCategory = AllCategoryLabel;
                OnPropertyChanged(nameof(SelectedCategory));
            }
        }
        else if (_isAllCategorySelected && !string.Equals(_selectedCategory, AllCategoryLabel, StringComparison.Ordinal))
        {
            _selectedCategory = AllCategoryLabel;
            OnPropertyChanged(nameof(SelectedCategory));
        }

        RebuildCategoryChips();
        RebuildItems();
    }

    public void MoveSelection(int delta)
    {
        if (Items.Count == 0)
        {
            SelectedItem = null;
            return;
        }

        var currentIndex = SelectedItem is null ? -1 : Items.IndexOf(SelectedItem);
        int nextIndex;
        if (currentIndex < 0)
        {
            nextIndex = delta >= 0 ? 0 : Items.Count - 1;
        }
        else
        {
            nextIndex = ((currentIndex + delta) % Items.Count + Items.Count) % Items.Count;
        }

        SelectedItem = Items[nextIndex];
    }

    public void CommitSelected()
    {
        if (SelectedItem is null)
        {
            return;
        }

        var entry = SelectedItem.Entry;
        var expanded = SnippetExpander.Expand(
            entry.Content,
            DateTimeOffset.Now,
            _scriptMode,
            _scriptConverter,
            _clipboardTextProvider);

        SnippetCommitted?.Invoke(entry, expanded);
    }

    private void SelectCategory(string? category)
    {
        SelectedCategory = IsAllCategory(category) ? AllCategoryLabel : category!;
    }

    private void RebuildCategoryChips()
    {
        var categories = _snippetStore.GetCategories();
        var allLabel = AllCategoryLabel;
        var activeFound = _isAllCategorySelected;

        CategoryChips.Clear();
        CategoryChips.Add(new SnippetPaletteCategoryChip(allLabel, isSelected: activeFound));

        for (var i = 0; i < categories.Count; i++)
        {
            var category = categories[i];
            if (string.IsNullOrWhiteSpace(category) || IsAllCategory(category))
            {
                continue;
            }

            var isMatch = !activeFound
                && string.Equals(category, _selectedCategory, StringComparison.OrdinalIgnoreCase);
            if (isMatch)
            {
                activeFound = true;
            }

            CategoryChips.Add(new SnippetPaletteCategoryChip(category, isSelected: isMatch));
        }

        if (!activeFound)
        {
            _isAllCategorySelected = true;
            _selectedCategory = allLabel;
            OnPropertyChanged(nameof(SelectedCategory));
            if (CategoryChips.Count > 0)
            {
                CategoryChips[0].IsSelected = true;
            }
        }
    }

    private void SyncCategoryChipSelection()
    {
        for (var i = 0; i < CategoryChips.Count; i++)
        {
            var chip = CategoryChips[i];
            chip.IsSelected = i == 0
                ? _isAllCategorySelected
                : (!_isAllCategorySelected && string.Equals(chip.Name, _selectedCategory, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void RebuildItems()
    {
        var matches = QueryMatchingEntries();

        Items.Clear();
        for (var i = 0; i < matches.Count; i++)
        {
            var entry = matches[i];
            var rawPreview = SnippetExpander.BuildSingleLineSnippetPreview(entry.Content, SingleLinePreviewMaxChars);
            var convertedPreview = _scriptConverter.Convert(rawPreview, _scriptMode);

            Items.Add(new SnippetPaletteItem(
                Entry: entry,
                TriggerDisplay: "/" + entry.Trigger,
                Title: entry.Title,
                Category: entry.Category,
                SingleLinePreview: convertedPreview));
        }

        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ResultCountText));

        var nextSelection = Items.Count > 0 ? Items[0] : null;
        if (!EqualityComparer<SnippetPaletteItem?>.Default.Equals(_selectedItem, nextSelection))
        {
            SelectedItem = nextSelection;
        }
        else
        {
            OnPropertyChanged(nameof(SelectedItem));
            UpdateLivePreview();
            CommitSelectedCommand.RaiseCanExecuteChanged();
        }
    }

    private IReadOnlyList<SnippetEntry> QueryMatchingEntries()
    {
        if (_isAllCategorySelected)
        {
            return _snippetStore.SearchForCommand(_searchQuery, maxResults: MaxAllCategoryResults);
        }

        var ranked = _snippetStore.SearchForCommand(_searchQuery, maxResults: int.MaxValue);
        var filtered = new List<SnippetEntry>(Math.Min(ranked.Count, MaxAllCategoryResults));
        for (var i = 0; i < ranked.Count && filtered.Count < MaxAllCategoryResults; i++)
        {
            if (string.Equals(ranked[i].Category, _selectedCategory, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(ranked[i]);
            }
        }

        return filtered;
    }

    private void UpdateLivePreview()
    {
        if (SelectedItem is null)
        {
            LivePreviewText = string.Empty;
            return;
        }

        LivePreviewText = SnippetExpander.FormatPreview(
            SelectedItem.Entry.Content,
            DateTimeOffset.Now,
            _scriptMode,
            _scriptConverter,
            clipboardProvider: static () => LocalizationManager.Get("Str_Common_ClipboardPlaceholder"));
    }
}

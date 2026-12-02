using System.Collections.ObjectModel;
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
    public const string AllCategory = "Tất cả";

    private const int MaxAllCategoryResults = 100;
    private const int MaxRankedCategoryPool = 200;
    private const int SingleLinePreviewMaxChars = 64;

    private readonly ISnippetStore _snippetStore;
    private readonly IScriptConverter _scriptConverter;
    private readonly Func<string?>? _clipboardTextProvider;

    private ChineseScriptMode _scriptMode = ChineseScriptMode.Simplified;
    private string _searchQuery = string.Empty;
    private string _selectedCategory = AllCategory;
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
            var normalized = string.IsNullOrWhiteSpace(value) ? AllCategory : value.Trim();
            if (SetProperty(ref _selectedCategory, normalized))
            {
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

    public string ResultCountText => $"{Items.Count} mẫu";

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

            if (!string.Equals(_selectedCategory, AllCategory, StringComparison.OrdinalIgnoreCase))
            {
                _selectedCategory = AllCategory;
                OnPropertyChanged(nameof(SelectedCategory));
            }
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
        SelectedCategory = string.IsNullOrWhiteSpace(category) ? AllCategory : category;
    }

    private void RebuildCategoryChips()
    {
        var categories = _snippetStore.GetCategories();
        var activeFound = string.Equals(_selectedCategory, AllCategory, StringComparison.OrdinalIgnoreCase);

        CategoryChips.Clear();
        CategoryChips.Add(new SnippetPaletteCategoryChip(AllCategory, isSelected: activeFound));

        for (var i = 0; i < categories.Count; i++)
        {
            var category = categories[i];
            if (string.IsNullOrWhiteSpace(category)
                || string.Equals(category, AllCategory, StringComparison.OrdinalIgnoreCase))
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
            _selectedCategory = AllCategory;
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
            chip.IsSelected = string.Equals(chip.Name, _selectedCategory, StringComparison.OrdinalIgnoreCase);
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
        var isAll = string.IsNullOrWhiteSpace(_selectedCategory)
            || string.Equals(_selectedCategory, AllCategory, StringComparison.OrdinalIgnoreCase);

        if (isAll)
        {
            return _snippetStore.SearchForCommand(_searchQuery, maxResults: MaxAllCategoryResults);
        }

        var ranked = _snippetStore.SearchForCommand(_searchQuery, maxResults: MaxRankedCategoryPool);
        var filtered = new List<SnippetEntry>(Math.Min(ranked.Count, MaxAllCategoryResults));
        for (var i = 0; i < ranked.Count && filtered.Count < MaxAllCategoryResults; i++)
        {
            if (string.Equals(ranked[i].Category, _selectedCategory, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(ranked[i]);
            }
        }

        if (filtered.Count == 0 && ranked.Count >= MaxRankedCategoryPool)
        {
            var fallback = _snippetStore.GetAll(
                category: _selectedCategory,
                search: string.IsNullOrWhiteSpace(_searchQuery) ? null : _searchQuery);
            for (var i = 0; i < fallback.Count && filtered.Count < MaxAllCategoryResults; i++)
            {
                filtered.Add(fallback[i]);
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
            clipboardProvider: static () => "[Clipboard]");
    }
}

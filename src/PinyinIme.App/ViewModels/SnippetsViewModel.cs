using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using PinyinIme.App.Localization;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.App.ViewModels;

public sealed class SnippetsViewModel : ObservableObject
{
    private const int SingleLinePreviewMaxChars = 56;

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
    private readonly Func<ChineseScriptMode> _getScriptMode;

    private SnippetListItem? _selectedSnippet;
    private string _searchQuery = string.Empty;
    private string _selectedFilterCategory;
    private bool _isAllCategorySelected = true;
    private string _editTrigger = string.Empty;
    private string _editTitle = string.Empty;
    private string _editCategory = SnippetEntry.DefaultCategory;
    private string _editContent = string.Empty;
    private string _livePreviewText;
    private string _statusMessage = string.Empty;
    private bool _isTriggerManuallyEdited;
    private bool _isAutoUpdatingTrigger;
    private ChineseScriptMode _lastPreviewScriptMode;
    private bool _isReloading;

    public SnippetsViewModel(
        ISnippetStore snippetStore,
        IScriptConverter scriptConverter,
        Func<ChineseScriptMode> getScriptMode)
    {
        _snippetStore = snippetStore ?? throw new ArgumentNullException(nameof(snippetStore));
        _scriptConverter = scriptConverter ?? throw new ArgumentNullException(nameof(scriptConverter));
        _getScriptMode = getScriptMode ?? throw new ArgumentNullException(nameof(getScriptMode));

        _selectedFilterCategory = AllCategoryLabel;
        _livePreviewText = LocalizationManager.Get("Str_Snippets_PreviewEmpty");

        SaveCommand = new RelayCommand(Save);
        DeleteSelectedCommand = new RelayCommand(DeleteSelected, () => SelectedSnippet is not null);
        NewSnippetCommand = new RelayCommand(NewSnippet);
        ImportCommand = new RelayCommand(Import);
        ExportCommand = new RelayCommand(Export);
        OpenJsonFileCommand = new RelayCommand(OpenJsonFile);

        _lastPreviewScriptMode = _getScriptMode();
        ReloadSnippetsCore(targetSelectId: null, preserveFormEdits: false);
    }

    public event Action? SnippetsChanged;

    public ObservableCollection<SnippetListItem> Snippets { get; } = new();

    public ObservableCollection<string> FilterCategories { get; } = new();

    public ObservableCollection<string> EditableCategories { get; } = new();

    public RelayCommand SaveCommand { get; }
    public RelayCommand DeleteSelectedCommand { get; }
    public RelayCommand NewSnippetCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand OpenJsonFileCommand { get; }

    public SnippetListItem? SelectedSnippet
    {
        get => _selectedSnippet;
        set
        {
            if (_isReloading)
            {
                return;
            }

            if (SetProperty(ref _selectedSnippet, value))
            {
                if (value is not null)
                {
                    PopulateFormFromEntry(value.Entry);
                }

                OnPropertyChanged(nameof(IsEditingExisting));
                OnPropertyChanged(nameof(SaveButtonText));
                DeleteSelectedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsEditingExisting => SelectedSnippet is not null;

    public string SaveButtonText => IsEditingExisting
        ? LocalizationManager.Get("Str_Snippets_BtnUpdate")
        : LocalizationManager.Get("Str_Snippets_BtnSaveNew");

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            var normalized = value ?? string.Empty;
            if (SetProperty(ref _searchQuery, normalized))
            {
                ReloadSnippets(preserveFormEdits: true);
            }
        }
    }

    public string SelectedFilterCategory
    {
        get => _selectedFilterCategory;
        set
        {
            if (_isReloading)
            {
                return;
            }

            var isAll = IsAllCategory(value);
            var normalized = isAll ? AllCategoryLabel : value!.Trim();
            if (SetProperty(ref _selectedFilterCategory, normalized) || _isAllCategorySelected != isAll)
            {
                _isAllCategorySelected = isAll;
                ReloadSnippets(preserveFormEdits: true);
            }
        }
    }

    public string EditTrigger
    {
        get => _editTrigger;
        set
        {
            var normalized = value ?? string.Empty;
            if (SetProperty(ref _editTrigger, normalized) && !_isAutoUpdatingTrigger)
            {
                _isTriggerManuallyEdited = !string.IsNullOrWhiteSpace(normalized);
            }
        }
    }

    public string EditTitle
    {
        get => _editTitle;
        set
        {
            var normalized = value ?? string.Empty;
            if (SetProperty(ref _editTitle, normalized))
            {
                TryAutoSuggestTrigger();
            }
        }
    }

    public string EditCategory
    {
        get => _editCategory;
        set
        {
            if (_isReloading)
            {
                return;
            }

            SetProperty(ref _editCategory, value ?? string.Empty);
        }
    }

    public string EditContent
    {
        get => _editContent;
        set
        {
            var normalized = value ?? string.Empty;
            if (SetProperty(ref _editContent, normalized))
            {
                RefreshPreview();
                TryAutoSuggestTrigger();
            }
        }
    }

    public string LivePreviewText
    {
        get => _livePreviewText;
        private set => SetProperty(ref _livePreviewText, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value ?? string.Empty);
    }

    public string SnippetCountText => LocalizationManager.Format("Str_Snippets_CountFormat", Snippets.Count);

    internal ISnippetStore SnippetStore => _snippetStore;

    public string JsonFilePath => _snippetStore.FilePath;

    public void NotifyExternalCategoriesChanged()
    {
        ReloadSnippetsCore(targetSelectId: _selectedSnippet?.Entry.Id, preserveFormEdits: true);

        var currentEditCat = (_editCategory ?? string.Empty).Trim();
        string? matched = null;
        for (var i = 0; i < EditableCategories.Count; i++)
        {
            if (string.Equals(EditableCategories[i], currentEditCat, StringComparison.OrdinalIgnoreCase))
            {
                matched = EditableCategories[i];
                break;
            }
        }

        if (matched is not null)
        {
            if (!string.Equals(_editCategory, matched, StringComparison.Ordinal))
            {
                EditCategory = matched;
            }
        }
        else
        {
            EditCategory = _selectedSnippet is not null
                ? _selectedSnippet.Entry.Category
                : SnippetEntry.DefaultCategory;
        }

        SnippetsChanged?.Invoke();
    }

    public void RefreshLocalization()
    {
        var allLabel = AllCategoryLabel;
        _isReloading = true;
        try
        {
            if (FilterCategories.Count > 0)
            {
                if (!string.Equals(FilterCategories[0], allLabel, StringComparison.Ordinal))
                {
                    FilterCategories[0] = allLabel;
                }
            }
            else
            {
                FilterCategories.Add(allLabel);
            }

            if (_isAllCategorySelected)
            {
                _selectedFilterCategory = allLabel;
            }
        }
        finally
        {
            _isReloading = false;
        }

        OnPropertyChanged(nameof(SelectedFilterCategory));
        OnPropertyChanged(nameof(SaveButtonText));
        OnPropertyChanged(nameof(SnippetCountText));
        StatusMessage = string.Empty;
        UpdateLivePreview(_getScriptMode());
    }

    public void ReloadSnippets(bool preserveFormEdits = false)
    {
        ReloadSnippetsCore(targetSelectId: null, preserveFormEdits: preserveFormEdits);
    }

    public void RefreshPreview()
    {
        var scriptMode = _getScriptMode();
        UpdateLivePreview(scriptMode);

        if (_lastPreviewScriptMode != scriptMode)
        {
            _lastPreviewScriptMode = scriptMode;
            for (var i = 0; i < Snippets.Count; i++)
            {
                Snippets[i].SingleLinePreview = BuildSingleLinePreview(Snippets[i].Entry.Content, scriptMode);
            }
        }
    }

    private void ReloadSnippetsCore(string? targetSelectId, bool preserveFormEdits)
    {
        var effectiveSelectId = targetSelectId ?? _selectedSnippet?.Entry.Id;
        var scriptMode = _getScriptMode();

        SnippetListItem? reselect = null;
        bool filterCollectionRebuilt;
        bool editableCollectionRebuilt;

        _isReloading = true;
        try
        {
            (filterCollectionRebuilt, editableCollectionRebuilt) = ReloadCategories();
            var entries = QueryMatchingEntries();

            Snippets.Clear();
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var item = new SnippetListItem(entry, BuildSingleLinePreview(entry.Content, scriptMode));
                Snippets.Add(item);

                if (effectiveSelectId is not null
                    && string.Equals(entry.Id, effectiveSelectId, StringComparison.Ordinal))
                {
                    reselect = item;
                }
            }

            _lastPreviewScriptMode = scriptMode;
            _selectedSnippet = reselect;
        }
        finally
        {
            _isReloading = false;
        }

        if (filterCollectionRebuilt)
        {
            OnPropertyChanged(nameof(SelectedFilterCategory));
        }

        if (editableCollectionRebuilt)
        {
            OnPropertyChanged(nameof(EditCategory));
        }

        OnPropertyChanged(nameof(SnippetCountText));
        OnPropertyChanged(nameof(SelectedSnippet));
        OnPropertyChanged(nameof(IsEditingExisting));
        OnPropertyChanged(nameof(SaveButtonText));
        DeleteSelectedCommand.RaiseCanExecuteChanged();

        if (!preserveFormEdits && reselect is not null)
        {
            PopulateFormFromEntry(reselect.Entry);
        }
        else
        {
            UpdateLivePreview(scriptMode);
        }
    }

    private (bool FilterChanged, bool EditableChanged) ReloadCategories()
    {
        var allLabel = AllCategoryLabel;
        var storeCategories = _snippetStore.GetCategories();

        var nextFilter = new List<string>(storeCategories.Count + 1) { allLabel };
        var seenFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { allLabel };
        for (var i = 0; i < storeCategories.Count; i++)
        {
            var category = storeCategories[i];
            if (!string.IsNullOrWhiteSpace(category) && !IsAllCategory(category) && seenFilter.Add(category))
            {
                nextFilter.Add(category);
            }
        }

        var filterChanged = SyncCollectionIfDifferent(FilterCategories, nextFilter);

        var matchedFilter = allLabel;
        if (!_isAllCategorySelected)
        {
            var found = false;
            for (var i = 0; i < FilterCategories.Count; i++)
            {
                if (string.Equals(FilterCategories[i], _selectedFilterCategory, StringComparison.OrdinalIgnoreCase))
                {
                    matchedFilter = FilterCategories[i];
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                _isAllCategorySelected = true;
            }
        }

        if (!string.Equals(_selectedFilterCategory, matchedFilter, StringComparison.Ordinal))
        {
            _selectedFilterCategory = matchedFilter;
            filterChanged = true;
        }

        var nextEditable = new List<string>(storeCategories.Count + 1);
        var seenEditable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < storeCategories.Count; i++)
        {
            var cat = storeCategories[i];
            if (!string.IsNullOrWhiteSpace(cat)
                && !IsAllCategory(cat)
                && seenEditable.Add(cat))
            {
                nextEditable.Add(cat);
            }
        }

        if (seenEditable.Add(SnippetEntry.DefaultCategory))
        {
            nextEditable.Insert(0, SnippetEntry.DefaultCategory);
        }

        var editableChanged = SyncCollectionIfDifferent(EditableCategories, nextEditable);
        return (filterChanged, editableChanged);
    }

    private static bool SyncCollectionIfDifferent(ObservableCollection<string> target, List<string> expected)
    {
        if (target.Count == expected.Count)
        {
            var identical = true;
            for (var i = 0; i < target.Count; i++)
            {
                if (!string.Equals(target[i], expected[i], StringComparison.Ordinal))
                {
                    identical = false;
                    break;
                }
            }

            if (identical)
            {
                return false;
            }
        }

        target.Clear();
        for (var i = 0; i < expected.Count; i++)
        {
            target.Add(expected[i]);
        }

        return true;
    }

    private IReadOnlyList<SnippetEntry> QueryMatchingEntries()
    {
        var isAll = _isAllCategorySelected || IsAllCategory(_selectedFilterCategory);

        if (string.IsNullOrWhiteSpace(_searchQuery))
        {
            return _snippetStore.GetAll(isAll ? null : _selectedFilterCategory, search: null);
        }

        var ranked = _snippetStore.SearchForCommand(_searchQuery, maxResults: int.MaxValue);
        if (isAll)
        {
            return ranked;
        }

        var filtered = new List<SnippetEntry>(ranked.Count);
        for (var i = 0; i < ranked.Count; i++)
        {
            if (string.Equals(ranked[i].Category, _selectedFilterCategory, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(ranked[i]);
            }
        }

        return filtered;
    }

    private void Save()
    {
        var normalizedTrigger = JsonSnippetStore.NormalizeTrigger(EditTrigger);
        if (normalizedTrigger.Length == 0)
        {
            StatusMessage = LocalizationManager.Get("Str_Snippets_ErrInvalidTrigger");
            return;
        }

        if (string.IsNullOrWhiteSpace(EditTitle))
        {
            StatusMessage = LocalizationManager.Get("Str_Snippets_ErrMissingTitle");
            return;
        }

        if (string.IsNullOrWhiteSpace(EditContent))
        {
            StatusMessage = LocalizationManager.Get("Str_Snippets_ErrMissingContent");
            return;
        }

        if (SelectedSnippet is null && _snippetStore.GetByTrigger(normalizedTrigger) is not null)
        {
            StatusMessage = LocalizationManager.Format("Str_Snippets_ErrDuplicateTrigger", normalizedTrigger);
            return;
        }

        var trimmedCategory = EditCategory.Trim();
        var category = IsAllCategory(trimmedCategory)
            ? SnippetEntry.DefaultCategory
            : trimmedCategory;

        try
        {
            var saved = _snippetStore.Upsert(new SnippetEntry(
                Id: SelectedSnippet?.Entry.Id ?? string.Empty,
                Trigger: normalizedTrigger,
                Title: EditTitle.Trim(),
                Content: EditContent,
                Category: category,
                UseCount: SelectedSnippet?.Entry.UseCount ?? 0));

            if (!_isAllCategorySelected
                && !string.Equals(_selectedFilterCategory, saved.Category, StringComparison.OrdinalIgnoreCase))
            {
                _isAllCategorySelected = true;
                _selectedFilterCategory = AllCategoryLabel;
                OnPropertyChanged(nameof(SelectedFilterCategory));
            }

            ReloadSnippetsCore(targetSelectId: saved.Id, preserveFormEdits: false);
            if (_selectedSnippet is null && !string.IsNullOrWhiteSpace(_searchQuery))
            {
                _searchQuery = string.Empty;
                OnPropertyChanged(nameof(SearchQuery));
                ReloadSnippetsCore(targetSelectId: saved.Id, preserveFormEdits: false);
            }

            StatusMessage = LocalizationManager.Format("Str_Snippets_MsgSaved", saved.Trigger);
            SnippetsChanged?.Invoke();
        }
        catch (InvalidOperationException)
        {
            StatusMessage = LocalizationManager.Format("Str_Snippets_ErrTriggerInUse", normalizedTrigger);
        }
        catch (ArgumentException ex)
        {
            StatusMessage = LocalizationManager.Format("Str_Snippets_ErrInvalidData", ex.Message);
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_Snippets_ErrSave", ex.Message);
        }
    }

    private void DeleteSelected()
    {
        if (SelectedSnippet is null)
        {
            return;
        }

        var target = SelectedSnippet;
        try
        {
            var deleted = _snippetStore.Delete(target.Entry.Id);
            ClearFormFields();
            ReloadSnippetsCore(targetSelectId: null, preserveFormEdits: false);
            StatusMessage = deleted
                ? LocalizationManager.Format("Str_Snippets_MsgDeleted", target.Entry.Trigger)
                : LocalizationManager.Format("Str_Snippets_MsgNotFound", target.Entry.Trigger);
            if (deleted)
            {
                SnippetsChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_Snippets_ErrDelete", ex.Message);
        }
    }

    private void NewSnippet()
    {
        ClearFormFields();
        StatusMessage = LocalizationManager.Get("Str_Snippets_MsgComposingNew");
    }

    private void ClearFormFields()
    {
        var selectionChanged = _selectedSnippet is not null;
        _selectedSnippet = null;
        _isTriggerManuallyEdited = false;

        _isAutoUpdatingTrigger = true;
        try
        {
            EditTrigger = string.Empty;
        }
        finally
        {
            _isAutoUpdatingTrigger = false;
        }

        EditTitle = string.Empty;
        EditCategory = SnippetEntry.DefaultCategory;
        EditContent = string.Empty;
        UpdateLivePreview(_getScriptMode());

        if (selectionChanged)
        {
            OnPropertyChanged(nameof(SelectedSnippet));
            OnPropertyChanged(nameof(IsEditingExisting));
            OnPropertyChanged(nameof(SaveButtonText));
            DeleteSelectedCommand.RaiseCanExecuteChanged();
        }
    }

    private void PopulateFormFromEntry(SnippetEntry entry)
    {
        _isTriggerManuallyEdited = true;
        _isAutoUpdatingTrigger = true;
        try
        {
            EditTrigger = entry.Trigger;
        }
        finally
        {
            _isAutoUpdatingTrigger = false;
        }

        EditTitle = entry.Title;
        EditCategory = entry.Category;
        EditContent = entry.Content;
        UpdateLivePreview(_getScriptMode());
    }

    private void TryAutoSuggestTrigger()
    {
        if (_selectedSnippet is not null || _isTriggerManuallyEdited || _isReloading)
        {
            return;
        }

        var suggested = string.IsNullOrWhiteSpace(_editTitle) && string.IsNullOrWhiteSpace(_editContent)
            ? string.Empty
            : SnippetTriggerGenerator.Suggest(
                _editTitle,
                _editContent,
                candidate => _snippetStore.GetByTrigger(candidate) is not null);

        _isAutoUpdatingTrigger = true;
        try
        {
            EditTrigger = suggested;
        }
        finally
        {
            _isAutoUpdatingTrigger = false;
        }
    }

    private void Import()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = LocalizationManager.Get("Str_Snippets_ImportDialogTitle"),
            Filter = LocalizationManager.Get("Str_Snippets_ImportFilter"),
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var content = File.ReadAllText(dialog.FileName, Encoding.UTF8);
            var isCsv = dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            var importedCount = isCsv
                ? _snippetStore.ImportCsv(content)
                : _snippetStore.ImportJson(content);

            if (importedCount > 0)
            {
                ReloadSnippetsCore(targetSelectId: null, preserveFormEdits: false);
                StatusMessage = LocalizationManager.Format("Str_Snippets_MsgImported", importedCount, Path.GetFileName(dialog.FileName));
                SnippetsChanged?.Invoke();
            }
            else
            {
                StatusMessage = LocalizationManager.Format("Str_Snippets_MsgImportEmpty", Path.GetFileName(dialog.FileName));
            }
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_Snippets_ErrImport", ex.Message);
        }
    }

    private void Export()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = LocalizationManager.Get("Str_Snippets_ExportDialogTitle"),
            Filter = LocalizationManager.Get("Str_Snippets_ExportFilter"),
            FileName = "pinyin_vg_snippets.json",
            DefaultExt = ".json"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var totalCount = _snippetStore.GetAll().Count;
            var isCsv = dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                || (dialog.FilterIndex == 2 && !dialog.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

            if (isCsv)
            {
                var csvContent = _snippetStore.ExportCsv();
                File.WriteAllText(dialog.FileName, csvContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            }
            else
            {
                var jsonContent = _snippetStore.ExportJson();
                File.WriteAllText(dialog.FileName, jsonContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            StatusMessage = LocalizationManager.Format("Str_Snippets_MsgExported", totalCount, Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_Snippets_ErrExport", ex.Message);
        }
    }

    private void OpenJsonFile()
    {
        try
        {
            var path = _snippetStore.FilePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                StatusMessage = LocalizationManager.Get("Str_Snippets_ErrNoJsonPath");
                return;
            }

            if (!File.Exists(path))
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(path, _snippetStore.ExportJson(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
            StatusMessage = LocalizationManager.Format("Str_Snippets_MsgOpenedJson", path);
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_Snippets_ErrOpenJson", ex.Message);
        }
    }

    private void UpdateLivePreview(ChineseScriptMode scriptMode)
    {
        if (string.IsNullOrWhiteSpace(EditContent))
        {
            LivePreviewText = LocalizationManager.Get("Str_Snippets_PreviewEmpty");
            return;
        }

        LivePreviewText = SnippetExpander.FormatPreview(
            EditContent,
            DateTimeOffset.Now,
            scriptMode,
            _scriptConverter,
            clipboardProvider: static () => LocalizationManager.Get("Str_Common_ClipboardPlaceholder"));
    }

    private string BuildSingleLinePreview(string content, ChineseScriptMode scriptMode)
    {
        var raw = SnippetExpander.BuildSingleLineSnippetPreview(content, SingleLinePreviewMaxChars);
        return _scriptConverter.Convert(raw, scriptMode);
    }

    public sealed class SnippetListItem : ObservableObject
    {
        private string _singleLinePreview;

        public SnippetListItem(SnippetEntry entry, string singleLinePreview)
        {
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            TriggerDisplay = "/" + entry.Trigger;
            _singleLinePreview = singleLinePreview ?? string.Empty;
        }

        public SnippetEntry Entry { get; }

        public string TriggerDisplay { get; }

        public string Title => Entry.Title;

        public string Category => Entry.Category;

        public int UseCount => Entry.UseCount;

        public string SingleLinePreview
        {
            get => _singleLinePreview;
            internal set => SetProperty(ref _singleLinePreview, value ?? string.Empty);
        }
    }
}

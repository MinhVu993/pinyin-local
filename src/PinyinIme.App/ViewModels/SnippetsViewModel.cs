using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.App.ViewModels;

public sealed class SnippetsViewModel : ObservableObject
{
    public const string AllCategory = "Tất cả";

    private const string EmptyPreviewPlaceholder = "Nhập nội dung bên trên để xem trước kết quả bung biến...";
    private const int SingleLinePreviewMaxChars = 56;

    private static readonly string[] DefaultEditableCategories =
    [
        SnippetEntry.DefaultCategory,
        "Giao tiếp",
        "Công việc",
        "Kinh doanh"
    ];

    private readonly ISnippetStore _snippetStore;
    private readonly IScriptConverter _scriptConverter;
    private readonly Func<ChineseScriptMode> _getScriptMode;

    private SnippetListItem? _selectedSnippet;
    private string _searchQuery = string.Empty;
    private string _selectedFilterCategory = AllCategory;
    private string _editTrigger = string.Empty;
    private string _editTitle = string.Empty;
    private string _editCategory = SnippetEntry.DefaultCategory;
    private string _editContent = string.Empty;
    private string _livePreviewText = EmptyPreviewPlaceholder;
    private string _statusMessage = string.Empty;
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

    public string SaveButtonText => IsEditingExisting ? "Cập nhật mẫu" : "Lưu mẫu mới";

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

            var normalized = string.IsNullOrWhiteSpace(value) ? AllCategory : value.Trim();
            if (SetProperty(ref _selectedFilterCategory, normalized))
            {
                ReloadSnippets(preserveFormEdits: true);
            }
        }
    }

    public string EditTrigger
    {
        get => _editTrigger;
        set => SetProperty(ref _editTrigger, value ?? string.Empty);
    }

    public string EditTitle
    {
        get => _editTitle;
        set => SetProperty(ref _editTitle, value ?? string.Empty);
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

    public string SnippetCountText => $"{Snippets.Count} đoạn mẫu";

    public string JsonFilePath => _snippetStore.FilePath;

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
        var storeCategories = _snippetStore.GetCategories();

        var nextFilter = new List<string>(storeCategories.Count + 1) { AllCategory };
        var seenFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AllCategory };
        for (var i = 0; i < storeCategories.Count; i++)
        {
            var category = storeCategories[i];
            if (!string.IsNullOrWhiteSpace(category) && seenFilter.Add(category))
            {
                nextFilter.Add(category);
            }
        }

        var filterChanged = SyncCollectionIfDifferent(FilterCategories, nextFilter);

        var matchedFilter = AllCategory;
        for (var i = 0; i < FilterCategories.Count; i++)
        {
            if (string.Equals(FilterCategories[i], _selectedFilterCategory, StringComparison.OrdinalIgnoreCase))
            {
                matchedFilter = FilterCategories[i];
                break;
            }
        }

        if (!string.Equals(_selectedFilterCategory, matchedFilter, StringComparison.Ordinal))
        {
            _selectedFilterCategory = matchedFilter;
            filterChanged = true;
        }

        var nextEditable = new List<string>(DefaultEditableCategories.Length + storeCategories.Count);
        var seenEditable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < DefaultEditableCategories.Length; i++)
        {
            var cat = DefaultEditableCategories[i];
            if (seenEditable.Add(cat))
            {
                nextEditable.Add(cat);
            }
        }

        for (var i = 0; i < storeCategories.Count; i++)
        {
            var cat = storeCategories[i];
            if (!string.IsNullOrWhiteSpace(cat)
                && !string.Equals(cat, AllCategory, StringComparison.OrdinalIgnoreCase)
                && seenEditable.Add(cat))
            {
                nextEditable.Add(cat);
            }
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
        var isAll = string.IsNullOrWhiteSpace(_selectedFilterCategory)
            || string.Equals(_selectedFilterCategory, AllCategory, StringComparison.OrdinalIgnoreCase);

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
            StatusMessage = "Mã tắt chỉ gồm chữ cái a–z, số 0–9, '-' hoặc '_' (1–32 ký tự).";
            return;
        }

        if (string.IsNullOrWhiteSpace(EditTitle))
        {
            StatusMessage = "Vui lòng nhập Tiêu đề cho đoạn mẫu.";
            return;
        }

        if (string.IsNullOrWhiteSpace(EditContent))
        {
            StatusMessage = "Vui lòng nhập Nội dung đoạn mẫu.";
            return;
        }

        if (SelectedSnippet is null && _snippetStore.GetByTrigger(normalizedTrigger) is not null)
        {
            StatusMessage = $"Mã tắt /{normalizedTrigger} đã tồn tại. Hãy chọn mã tắt khác hoặc chọn mẫu đó trong danh sách để cập nhật.";
            return;
        }

        var trimmedCategory = EditCategory.Trim();
        var category = string.IsNullOrWhiteSpace(trimmedCategory)
            || string.Equals(trimmedCategory, AllCategory, StringComparison.OrdinalIgnoreCase)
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

            if (!string.Equals(_selectedFilterCategory, AllCategory, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(_selectedFilterCategory, saved.Category, StringComparison.OrdinalIgnoreCase))
            {
                _selectedFilterCategory = AllCategory;
                OnPropertyChanged(nameof(SelectedFilterCategory));
            }

            ReloadSnippetsCore(targetSelectId: saved.Id, preserveFormEdits: false);
            if (_selectedSnippet is null && !string.IsNullOrWhiteSpace(_searchQuery))
            {
                _searchQuery = string.Empty;
                OnPropertyChanged(nameof(SearchQuery));
                ReloadSnippetsCore(targetSelectId: saved.Id, preserveFormEdits: false);
            }

            StatusMessage = $"Đã lưu đoạn mẫu /{saved.Trigger}.";
            SnippetsChanged?.Invoke();
        }
        catch (InvalidOperationException)
        {
            StatusMessage = $"Mã tắt /{normalizedTrigger} đã được dùng bởi đoạn mẫu khác. Vui lòng chọn mã tắt khác.";
        }
        catch (ArgumentException ex)
        {
            StatusMessage = $"Dữ liệu đoạn mẫu chưa hợp lệ: {ex.Message}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Không thể lưu đoạn mẫu: {ex.Message}";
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
                ? $"Đã xóa đoạn mẫu /{target.Entry.Trigger}."
                : $"Đoạn mẫu /{target.Entry.Trigger} không còn tồn tại.";
            if (deleted)
            {
                SnippetsChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Không thể xóa đoạn mẫu: {ex.Message}";
        }
    }

    private void NewSnippet()
    {
        ClearFormFields();
        StatusMessage = "Đang soạn đoạn mẫu mới.";
    }

    private void ClearFormFields()
    {
        var selectionChanged = _selectedSnippet is not null;
        _selectedSnippet = null;

        EditTrigger = string.Empty;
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
        EditTrigger = entry.Trigger;
        EditTitle = entry.Title;
        EditCategory = entry.Category;
        EditContent = entry.Content;
        UpdateLivePreview(_getScriptMode());
    }

    private void Import()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Nhập kho đoạn mẫu (JSON hoặc CSV)",
            Filter = "Kho đoạn mẫu (*.json;*.csv)|*.json;*.csv|Tệp JSON (*.json)|*.json|Tệp CSV (*.csv)|*.csv|Tất cả tệp (*.*)|*.*",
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
                StatusMessage = $"Đã nhập {importedCount} đoạn mẫu từ \"{Path.GetFileName(dialog.FileName)}\".";
                SnippetsChanged?.Invoke();
            }
            else
            {
                StatusMessage = $"Không tìm thấy đoạn mẫu hợp lệ nào trong \"{Path.GetFileName(dialog.FileName)}\".";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi nhập đoạn mẫu: {ex.Message}";
        }
    }

    private void Export()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Xuất kho đoạn mẫu (JSON hoặc CSV)",
            Filter = "Tệp JSON (*.json)|*.json|Tệp CSV (*.csv)|*.csv",
            FileName = "pinyin_viet_snippets.json",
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

            StatusMessage = $"Đã xuất {totalCount} đoạn mẫu ra \"{Path.GetFileName(dialog.FileName)}\".";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Lỗi xuất đoạn mẫu: {ex.Message}";
        }
    }

    private void OpenJsonFile()
    {
        try
        {
            var path = _snippetStore.FilePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                StatusMessage = "Không xác định được đường dẫn tệp snippets.json.";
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
            StatusMessage = $"Đã mở \"{path}\".";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Không thể mở tệp snippets.json: {ex.Message}";
        }
    }

    private void UpdateLivePreview(ChineseScriptMode scriptMode)
    {
        if (string.IsNullOrWhiteSpace(EditContent))
        {
            LivePreviewText = EmptyPreviewPlaceholder;
            return;
        }

        LivePreviewText = SnippetExpander.FormatPreview(
            EditContent,
            DateTimeOffset.Now,
            scriptMode,
            _scriptConverter,
            clipboardProvider: static () => "[Clipboard]");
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

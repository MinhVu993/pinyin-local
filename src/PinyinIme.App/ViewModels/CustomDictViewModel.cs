using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using PinyinIme.App.Localization;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;

namespace PinyinIme.App.ViewModels;

public sealed class CustomDictViewModel : ObservableObject
{
    private readonly IUserLexiconStore _userLexicon;

    private CustomWord? _selectedWord;
    private string _searchQuery = string.Empty;
    private string _editPinyin = string.Empty;
    private string _editPhrase = string.Empty;
    private string _editHanViet = string.Empty;
    private string _editMeaningVi = string.Empty;
    private string _editPriority = "100";
    private string _statusMessage = string.Empty;

    public CustomDictViewModel(IUserLexiconStore userLexicon)
    {
        _userLexicon = userLexicon ?? throw new ArgumentNullException(nameof(userLexicon));

        AddOrUpdateCommand = new RelayCommand(AddOrUpdate);
        DeleteSelectedCommand = new RelayCommand(DeleteSelected, () => SelectedWord is not null);
        ClearFormCommand = new RelayCommand(ClearForm);
        ImportCsvCommand = new RelayCommand(ImportCsv);
        ExportCsvCommand = new RelayCommand(ExportCsv);
        ClearLearningHistoryCommand = new RelayCommand(ClearLearningHistory);

        ReloadWords();
    }

    public event Action? LexiconChanged;

    public ObservableCollection<CustomWord> Words { get; } = new();

    public CustomWord? SelectedWord
    {
        get => _selectedWord;
        set
        {
            if (SetProperty(ref _selectedWord, value))
            {
                if (value is not null)
                {
                    EditPinyin = value.PinyinPlain;
                    EditPhrase = value.Phrase;
                    EditHanViet = value.HanViet;
                    EditMeaningVi = value.MeaningVi;
                    EditPriority = value.Priority.ToString();
                }

                DeleteSelectedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                ReloadWords();
            }
        }
    }

    public string EditPinyin
    {
        get => _editPinyin;
        set => SetProperty(ref _editPinyin, value);
    }

    public string EditPhrase
    {
        get => _editPhrase;
        set => SetProperty(ref _editPhrase, value);
    }

    public string EditHanViet
    {
        get => _editHanViet;
        set => SetProperty(ref _editHanViet, value);
    }

    public string EditMeaningVi
    {
        get => _editMeaningVi;
        set => SetProperty(ref _editMeaningVi, value);
    }

    public string EditPriority
    {
        get => _editPriority;
        set => SetProperty(ref _editPriority, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public RelayCommand AddOrUpdateCommand { get; }
    public RelayCommand DeleteSelectedCommand { get; }
    public RelayCommand ClearFormCommand { get; }
    public RelayCommand ImportCsvCommand { get; }
    public RelayCommand ExportCsvCommand { get; }
    public RelayCommand ClearLearningHistoryCommand { get; }

    public void ReloadWords()
    {
        var selectedId = SelectedWord?.Id;
        var results = _userLexicon.GetAllCustomWords(string.IsNullOrWhiteSpace(SearchQuery) ? null : SearchQuery);

        Words.Clear();
        CustomWord? reselect = null;
        foreach (var word in results)
        {
            Words.Add(word);
            if (selectedId.HasValue && word.Id == selectedId.Value)
            {
                reselect = word;
            }
        }

        if (reselect is not null && !ReferenceEquals(_selectedWord, reselect))
        {
            _selectedWord = reselect;
            OnPropertyChanged(nameof(SelectedWord));
            DeleteSelectedCommand.RaiseCanExecuteChanged();
        }
        else if (reselect is null && _selectedWord is not null)
        {
            _selectedWord = null;
            OnPropertyChanged(nameof(SelectedWord));
            DeleteSelectedCommand.RaiseCanExecuteChanged();
        }
    }

    public void RefreshLocalization()
    {
        StatusMessage = string.Empty;
    }

    private void AddOrUpdate()
    {
        var pinyin = EditPinyin.Trim();
        var phrase = EditPhrase.Trim();

        if (string.IsNullOrWhiteSpace(pinyin) || string.IsNullOrWhiteSpace(phrase))
        {
            StatusMessage = LocalizationManager.Get("Str_CustomDict_ErrMissingFields");
            return;
        }

        if (!int.TryParse(EditPriority.Trim(), out var priority))
        {
            priority = 100;
        }

        priority = Math.Clamp(priority, 1, 10_000);

        try
        {
            if (SelectedWord is not null)
            {
                var updated = new CustomWord(
                    Id: SelectedWord.Id,
                    PinyinPlain: pinyin,
                    Phrase: phrase,
                    HanViet: EditHanViet.Trim(),
                    MeaningVi: EditMeaningVi.Trim(),
                    Priority: priority);

                _userLexicon.UpdateCustomWord(updated);
                StatusMessage = LocalizationManager.Format("Str_CustomDict_MsgUpdated", phrase, pinyin);
            }
            else
            {
                var created = new CustomWord(
                    Id: 0,
                    PinyinPlain: pinyin,
                    Phrase: phrase,
                    HanViet: EditHanViet.Trim(),
                    MeaningVi: EditMeaningVi.Trim(),
                    Priority: priority);

                _userLexicon.AddCustomWord(created);
                StatusMessage = LocalizationManager.Format("Str_CustomDict_MsgAdded", phrase, pinyin);
            }

            ClearFormFields();
            ReloadWords();
            LexiconChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_CustomDict_ErrSave", ex.Message);
        }
    }

    private void DeleteSelected()
    {
        if (SelectedWord is null)
        {
            return;
        }

        var target = SelectedWord;
        try
        {
            _userLexicon.DeleteCustomWord(target.Id);
            ClearFormFields();
            ReloadWords();
            StatusMessage = LocalizationManager.Format("Str_CustomDict_MsgDeleted", target.Phrase);
            LexiconChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_CustomDict_ErrDelete", ex.Message);
        }
    }

    private void ClearForm()
    {
        ClearFormFields();
        StatusMessage = LocalizationManager.Get("Str_CustomDict_MsgFormCleared");
    }

    private void ClearFormFields()
    {
        SelectedWord = null;
        EditPinyin = string.Empty;
        EditPhrase = string.Empty;
        EditHanViet = string.Empty;
        EditMeaningVi = string.Empty;
        EditPriority = "100";
    }

    private void ImportCsv()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = LocalizationManager.Get("Str_CustomDict_ImportDialogTitle"),
            Filter = LocalizationManager.Get("Str_CustomDict_CsvFilter"),
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var csvContent = File.ReadAllText(dialog.FileName, Encoding.UTF8);
            var imported = _userLexicon.ImportCustomWordsCsv(csvContent);
            ReloadWords();
            StatusMessage = LocalizationManager.Format("Str_CustomDict_MsgImported", imported, Path.GetFileName(dialog.FileName));
            LexiconChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_CustomDict_ErrImport", ex.Message);
        }
    }

    private void ExportCsv()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = LocalizationManager.Get("Str_CustomDict_ExportDialogTitle"),
            Filter = LocalizationManager.Get("Str_CustomDict_CsvFilter"),
            FileName = "pinyin_viet_custom_words.csv",
            DefaultExt = ".csv"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var totalCount = _userLexicon.GetAllCustomWords().Count;
            var csvContent = _userLexicon.ExportCustomWordsCsv();
            File.WriteAllText(dialog.FileName, csvContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            StatusMessage = LocalizationManager.Format("Str_CustomDict_MsgExported", totalCount, Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_CustomDict_ErrExport", ex.Message);
        }
    }

    private void ClearLearningHistory()
    {
        var confirm = System.Windows.MessageBox.Show(
            LocalizationManager.Get("Str_CustomDict_ClearHistoryConfirmMsg"),
            LocalizationManager.Get("Str_CustomDict_ClearHistoryConfirmTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _userLexicon.ClearHistory();
            StatusMessage = LocalizationManager.Get("Str_CustomDict_MsgHistoryCleared");
            LexiconChanged?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationManager.Format("Str_CustomDict_ErrClearHistory", ex.Message);
        }
    }
}

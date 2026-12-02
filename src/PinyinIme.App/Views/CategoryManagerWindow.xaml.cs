using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using PinyinIme.App.Localization;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using Key = System.Windows.Input.Key;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace PinyinIme.App.Views;

public partial class CategoryManagerWindow : Window
{
    private static readonly string[] ReservedAllLabels = ["Tất cả", "All", "全部"];

    private readonly ISnippetStore _snippetStore;
    private readonly ObservableCollection<CategoryRowItem> _categories = new();

    public CategoryManagerWindow(ISnippetStore snippetStore)
    {
        InitializeComponent();
        _snippetStore = snippetStore ?? throw new ArgumentNullException(nameof(snippetStore));
        CategoryListBox.ItemsSource = _categories;
        ReloadCategories(selectName: null);
    }

    public bool CategoriesModified { get; private set; }

    public event Action? CategoriesChanged;

    private void ReloadCategories(string? selectName)
    {
        var categories = _snippetStore.GetCategories();
        var allSnippets = _snippetStore.GetAll();

        var countByCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < allSnippets.Count; i++)
        {
            var cat = allSnippets[i].Category;
            countByCategory[cat] = countByCategory.TryGetValue(cat, out var count) ? count + 1 : 1;
        }

        _categories.Clear();
        CategoryRowItem? targetSelection = null;

        for (var i = 0; i < categories.Count; i++)
        {
            var name = categories[i];
            var isDefault = string.Equals(name, SnippetEntry.DefaultCategory, StringComparison.OrdinalIgnoreCase);
            var itemCount = countByCategory.TryGetValue(name, out var count) ? count : 0;
            var countText = LocalizationManager.Format("Str_CatMgr_ItemCountFormat", itemCount);
            var row = new CategoryRowItem(name, isDefault, itemCount, countText);
            _categories.Add(row);

            if (selectName is not null && string.Equals(name, selectName, StringComparison.OrdinalIgnoreCase))
            {
                targetSelection = row;
            }
        }

        if (targetSelection is not null)
        {
            CategoryListBox.SelectedItem = targetSelection;
            CategoryListBox.ScrollIntoView(targetSelection);
        }
        else if (_categories.Count > 0)
        {
            CategoryListBox.SelectedIndex = 0;
        }
        else
        {
            CategoryListBox.SelectedItem = null;
        }

        UpdateActionButtonsState();
    }

    private void UpdateActionButtonsState()
    {
        var selected = CategoryListBox.SelectedItem as CategoryRowItem;
        var canModify = selected is not null && !selected.IsDefault;

        RenameBox.Text = selected?.Name ?? string.Empty;
        RenameBox.IsEnabled = canModify;
        RenameButton.IsEnabled = canModify;
        DeleteButton.IsEnabled = canModify;
    }

    private void OnCategorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtonsState();
    }

    private void OnNewCategoryBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AddCategoryFromInput();
        }
    }

    private void OnAddCategoryClick(object sender, RoutedEventArgs e)
    {
        AddCategoryFromInput();
    }

    private void AddCategoryFromInput()
    {
        var raw = (NewCategoryBox.Text ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            SetStatus(LocalizationManager.Get("Str_CatMgr_ErrEmpty"));
            NewCategoryBox.Focus();
            return;
        }

        if (IsReservedAllName(raw))
        {
            SetStatus(LocalizationManager.Get("Str_CatMgr_ErrReserved"));
            NewCategoryBox.SelectAll();
            NewCategoryBox.Focus();
            return;
        }

        if (CategoryExists(raw))
        {
            SetStatus(LocalizationManager.Format("Str_CatMgr_ErrDuplicate", raw));
            NewCategoryBox.SelectAll();
            NewCategoryBox.Focus();
            return;
        }

        try
        {
            var added = _snippetStore.AddCategory(raw);
            NewCategoryBox.Text = string.Empty;
            CategoriesModified = true;
            ReloadCategories(selectName: added);
            SetStatus(LocalizationManager.Format("Str_CatMgr_AddedFormat", added));
            CategoriesChanged?.Invoke();
        }
        catch (InvalidOperationException)
        {
            SetStatus(LocalizationManager.Format("Str_CatMgr_ErrDuplicate", raw));
        }
        catch (ArgumentException)
        {
            SetStatus(LocalizationManager.Get("Str_CatMgr_ErrReserved"));
        }
        catch (Exception ex)
        {
            SetStatus(LocalizationManager.Format("Str_CatMgr_ErrGenericFormat", ex.Message));
        }
    }

    private void OnRenameBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            RenameSelectedCategory();
        }
    }

    private void OnRenameCategoryClick(object sender, RoutedEventArgs e)
    {
        RenameSelectedCategory();
    }

    private void RenameSelectedCategory()
    {
        if (CategoryListBox.SelectedItem is not CategoryRowItem selected)
        {
            return;
        }

        if (selected.IsDefault)
        {
            SetStatus(LocalizationManager.Get("Str_CatMgr_ErrDefaultProtected"));
            return;
        }

        var newName = (RenameBox.Text ?? string.Empty).Trim();
        if (newName.Length == 0)
        {
            SetStatus(LocalizationManager.Get("Str_CatMgr_ErrEmpty"));
            RenameBox.Focus();
            return;
        }

        if (IsReservedAllName(newName))
        {
            SetStatus(LocalizationManager.Get("Str_CatMgr_ErrReserved"));
            RenameBox.SelectAll();
            RenameBox.Focus();
            return;
        }

        if (string.Equals(selected.Name, newName, StringComparison.Ordinal))
        {
            return;
        }

        if (!string.Equals(selected.Name, newName, StringComparison.OrdinalIgnoreCase) && CategoryExists(newName))
        {
            SetStatus(LocalizationManager.Format("Str_CatMgr_ErrDuplicate", newName));
            RenameBox.SelectAll();
            RenameBox.Focus();
            return;
        }

        try
        {
            var updatedCount = _snippetStore.RenameCategory(selected.Name, newName);
            CategoriesModified = true;
            ReloadCategories(selectName: newName);
            SetStatus(LocalizationManager.Format("Str_CatMgr_RenamedFormat", newName, updatedCount));
            CategoriesChanged?.Invoke();
        }
        catch (InvalidOperationException)
        {
            SetStatus(LocalizationManager.Format("Str_CatMgr_ErrDuplicate", newName));
        }
        catch (ArgumentException)
        {
            SetStatus(LocalizationManager.Get("Str_CatMgr_ErrReserved"));
        }
        catch (Exception ex)
        {
            SetStatus(LocalizationManager.Format("Str_CatMgr_ErrGenericFormat", ex.Message));
        }
    }

    private void OnDeleteCategoryClick(object sender, RoutedEventArgs e)
    {
        if (CategoryListBox.SelectedItem is not CategoryRowItem selected)
        {
            return;
        }

        if (selected.IsDefault)
        {
            SetStatus(LocalizationManager.Get("Str_CatMgr_ErrDefaultProtected"));
            return;
        }

        var title = LocalizationManager.Get("Str_CatMgr_ConfirmDeleteTitle");
        var body = selected.ItemCount > 0
            ? LocalizationManager.Format("Str_CatMgr_ConfirmDeleteWithItems", selected.Name, selected.ItemCount)
            : LocalizationManager.Format("Str_CatMgr_ConfirmDeleteEmpty", selected.Name);

        var confirm = System.Windows.MessageBox.Show(
            this,
            body,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var movedCount = _snippetStore.DeleteCategory(selected.Name);
            CategoriesModified = true;
            ReloadCategories(selectName: SnippetEntry.DefaultCategory);
            SetStatus(LocalizationManager.Format("Str_CatMgr_DeletedFormat", selected.Name, movedCount));
            CategoriesChanged?.Invoke();
        }
        catch (InvalidOperationException)
        {
            SetStatus(LocalizationManager.Get("Str_CatMgr_ErrDefaultProtected"));
        }
        catch (Exception ex)
        {
            SetStatus(LocalizationManager.Format("Str_CatMgr_ErrGenericFormat", ex.Message));
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private bool CategoryExists(string candidate)
    {
        for (var i = 0; i < _categories.Count; i++)
        {
            if (string.Equals(_categories[i].Name, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReservedAllName(string candidate)
    {
        for (var i = 0; i < ReservedAllLabels.Length; i++)
        {
            if (string.Equals(candidate, ReservedAllLabels[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void SetStatus(string message)
    {
        StatusTextBlock.Text = message;
        StatusTextBlock.ToolTip = message;
    }

    private sealed record CategoryRowItem(string Name, bool IsDefault, int ItemCount, string CountText);
}

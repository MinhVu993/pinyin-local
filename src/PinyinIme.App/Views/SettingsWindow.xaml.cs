using System.ComponentModel;
using System.Windows;
using PinyinIme.App.ViewModels;

namespace PinyinIme.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = ViewModel;
    }

    public SettingsViewModel ViewModel { get; }

    public bool AllowClose { get; set; }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void OnInsertVariableChipClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Snippets is null
            || sender is not System.Windows.Controls.Button { Tag: string token }
            || string.IsNullOrEmpty(token))
        {
            return;
        }

        var start = SnippetContentBox.SelectionStart;
        SnippetContentBox.SelectedText = token;
        SnippetContentBox.SelectionLength = 0;
        SnippetContentBox.CaretIndex = start + token.Length;
        SnippetContentBox.Focus();
    }

    private void OnManageCategoriesClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Snippets is null)
        {
            return;
        }

        var dialog = new CategoryManagerWindow(ViewModel.Snippets.SnippetStore)
        {
            Owner = this
        };
        dialog.CategoriesChanged += ViewModel.Snippets.NotifyExternalCategoriesChanged;
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            dialog.CategoriesChanged -= ViewModel.Snippets.NotifyExternalCategoriesChanged;
        }
    }
}

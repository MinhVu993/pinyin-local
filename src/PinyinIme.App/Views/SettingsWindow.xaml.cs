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
        if (sender is not System.Windows.Controls.Button { Tag: string token } || string.IsNullOrEmpty(token))
        {
            return;
        }

        var text = SnippetContentBox.Text ?? string.Empty;
        var start = Math.Clamp(SnippetContentBox.SelectionStart, 0, text.Length);
        var length = Math.Clamp(SnippetContentBox.SelectionLength, 0, text.Length - start);

        var updated = string.Concat(
            text.AsSpan(0, start),
            token,
            text.AsSpan(start + length));

        SnippetContentBox.Text = updated;
        if (ViewModel.Snippets is not null)
        {
            ViewModel.Snippets.EditContent = updated;
        }

        var nextCaret = start + token.Length;
        SnippetContentBox.SelectionLength = 0;
        SnippetContentBox.CaretIndex = nextCaret;
        SnippetContentBox.Focus();
    }
}

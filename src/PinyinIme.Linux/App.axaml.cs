using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PinyinIme.Core.Services;
using PinyinIme.Linux.Services;
using PinyinIme.Linux.Views;

namespace PinyinIme.Linux;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settingsStore = new SettingsStore(SettingsStore.DefaultFilePath);
            var (settings, _, _) = settingsStore.Load();
            LinuxThemeManager.ApplySkin(settings.SkinId);

            var args = desktop.Args ?? Array.Empty<string>();
            if (args.Any(static a => string.Equals(a, "--handwriting", StringComparison.OrdinalIgnoreCase)))
            {
                desktop.MainWindow = new HandwritingWindow();
            }
            else if (args.Any(static a => string.Equals(a, "--voice", StringComparison.OrdinalIgnoreCase)))
            {
                desktop.MainWindow = new VoiceWindow();
            }
            else if (args.Any(static a => string.Equals(a, "--palette", StringComparison.OrdinalIgnoreCase)))
            {
                desktop.MainWindow = new SnippetPaletteWindow();
            }
            else if (args.Any(static a => string.Equals(a, "--translate", StringComparison.OrdinalIgnoreCase)))
            {
                desktop.MainWindow = new TranslatePopupWindow();
            }
            else
            {
                desktop.MainWindow = new SettingsWindow();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}

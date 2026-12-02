using Avalonia;
using PinyinIme.Linux.IBus;

namespace PinyinIme.Linux;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(static a => string.Equals(a, "--ibus", StringComparison.OrdinalIgnoreCase)))
        {
            return IBusEngineHost.RunAsync().GetAwaiter().GetResult();
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}

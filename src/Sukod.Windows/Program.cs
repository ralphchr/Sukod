using Avalonia;
using Sukod.UI;

namespace Sukod.Windows;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        App.Platform = WindowsPlatform.FromArguments(args);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}

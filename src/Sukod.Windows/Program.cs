using Avalonia;
using Sukod.UI;

namespace Sukod.Windows;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Libraries.Load();
        }
        catch (Exception e)
        {
            // nothing else can show a message yet
            _ = Native.MessageBox(0, $"Sukod can't start. {e.Message}", "Sukod", Native.MB_ICONERROR);
            return 1;
        }

        App.Platform = WindowsPlatform.FromArguments(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}

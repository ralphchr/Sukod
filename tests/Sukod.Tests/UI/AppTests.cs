using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Sukod.UI;

[assembly: AvaloniaTestApplication(typeof(Sukod.Tests.TestApp))]

namespace Sukod.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public class AppTests
{
    [AvaloniaFact]
    public void Main_window_opens()
    {
        var window = new MainWindow();
        window.Show();
        Assert.True(window.IsVisible);
        Assert.IsType<MainView>(window.Content);
    }
}

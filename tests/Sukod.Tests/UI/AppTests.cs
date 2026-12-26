using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Sukod.UI;

[assembly: AvaloniaTestApplication(typeof(Sukod.Tests.TestApp))]

namespace Sukod.Tests;

public static class TestApp
{
    // draws with the real renderer, so tests can look at pixels
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseSkia().UseHarfBuzz()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public class AppTests
{
    [AvaloniaFact]
    public void Main_window_opens()
    {
        using var platform = new SamplePlatform();
        App.Platform = platform;
        var window = new MainWindow();
        window.Show();
        Assert.True(window.IsVisible);
        Assert.IsType<MainView>(window.Content);
        Assert.NotNull(window.Icon);
    }

    [AvaloniaTheory]
    [InlineData(FontWeight.Light)]
    [InlineData(FontWeight.Regular)]
    [InlineData(FontWeight.Medium)]
    [InlineData(FontWeight.SemiBold)]
    public void App_font_has_its_own_file_for_every_weight(FontWeight weight)
    {
        Assert.True(Application.Current!.TryGetResource("AppFont", null, out var font));
        var family = Assert.IsType<FontFamily>(font);

        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(family, weight: weight), out var typeface));
        Assert.StartsWith("Outfit", typeface.FamilyName);
        Assert.Equal(weight, typeface.Weight);
        Assert.Equal(FontSimulations.None, typeface.FontSimulations);
    }
}

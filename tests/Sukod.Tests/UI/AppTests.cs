using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Sukod.UI;
using Sukod.UI.Pages;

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
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pages_fade_in_unless_effects_are_reduced(bool reduced)
    {
        using var platform = new SamplePlatform();
        var shell = new Shell(platform);
        shell.Settings.ReduceEffects = reduced;
        using var screen = new Screen(new MainView(shell), 1280, 820);
        screen.Settle();
        shell.OpenSettings();
        screen.Settle();
        var page = screen.Window.GetVisualDescendants().OfType<SettingsView>().Single();
        Assert.Equal(reduced, page.Opacity == 1);
        await Wait.UntilAsync(() =>
        {
            screen.Settle();
            return page.Opacity == 1;
        });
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

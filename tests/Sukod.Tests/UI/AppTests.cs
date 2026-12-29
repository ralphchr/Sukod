using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Sukod.UI;
using Sukod.UI.Controls;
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

    [AvaloniaFact]
    public async Task Pages_run_on_behind_the_gesture_bar_but_not_behind_the_clock()
    {
        using var platform = new SamplePlatform();
        var shell = new Shell(platform);
        using var screen = new Screen(new MainView(shell) { Padding = new Thickness(0, 24) }, 412, 700);
        await shell.Start.RefreshAsync();
        screen.Settle();
        var scroller = screen.Window.GetVisualDescendants().OfType<PageScroller>().Single();
        scroller.Offset = new Vector(0, 100);
        screen.Settle();
        Assert.Equal((true, false), (IsPage(690), IsPage(10)));

        // a question darkens both
        _ = shell.AskAsync(new Dialog("Remove this saved scan?", "", "Remove"));
        // what a click hits is only known once the new picture is drawn, and that can take more than one round
        await Wait.UntilAsync(() =>
        {
            screen.Settle();
            return (At(690)?.Name, At(10)?.Name) == ("Scrim", "Scrim");
        });

        Control? At(double y) => screen.Window.InputHitTest(new Point(100, y)) as Control;

        bool IsPage(double y) => At(y) is { } hit && scroller.IsVisualAncestorOf(hit);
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

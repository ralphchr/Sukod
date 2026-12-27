using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Sukod.UI;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class LicencesTests : IDisposable
{
    private readonly SamplePlatform _platform = new();
    private readonly Shell _shell;

    public LicencesTests() => _shell = new Shell(_platform);

    public void Dispose() => _platform.Dispose();

    [AvaloniaFact]
    public void Whole_file_is_shown_with_a_heading_for_each_part()
    {
        using var file = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.md")!);
        var page = new LicencesPage(_shell);
        Assert.Equal(Words(file.ReadToEnd().Split('\n').Where(line => !line.StartsWith("=====")).Select(line => line.TrimStart('#'))),
            Words(page.Texts.SelectMany(text => text.Text.Split('\n')).Where(line => !line.StartsWith("=====")).Select(line => line.TrimStart('#'))));
        var headings = page.Texts.Where(text => text.IsHeading).Select(text => text.Text).ToList();
        Assert.Equal("Third-party notices", headings[0]);
        Assert.Equal(Enumerable.Range(1, headings.Count - 1), headings.Skip(1).Select(heading => int.Parse(heading.Split('.')[0])));
        Assert.Contains(headings, heading => heading.EndsWith("Avalonia"));
        Assert.Contains(page.Texts, text => text is { IsPart: true, Text: "WPF" });
        // lines that the file only wraps are one line, points of a list are not
        Assert.Contains(page.Texts, text => text.Text.StartsWith("Permission is hereby granted, free of charge") && !text.Text.Contains('\n'));
        Assert.Contains(page.Texts, text => text.Text.Split('\n') is ["Only in the Windows app", ['-', ..], ['-', ..]]);

        static string Words(IEnumerable<string> lines) => string.Join(" ", lines.SelectMany(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }

    [AvaloniaTheory]
    [InlineData(360, 640, false)]
    [InlineData(360, 640, true)]
    [InlineData(640, 360, false)]
    [InlineData(1280, 820, false)]
    public void Licences_open_from_the_settings_on_every_screen(int width, int height, bool dark)
    {
        using var screen = new Screen(new MainView(_shell), width, height, dark);
        _shell.OpenSettings();
        Check("settings");
        var button = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "ShowLicences" });
        button.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.IsType<LicencesPage>(_shell.Page);
        Check("licences");

        // only what is on screen exists, down to the end
        var list = screen.Window.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
        Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 60);
        list.ContainerFromIndex(0)!.Focus();
        screen.Window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
        Check("licences-end");
        Assert.NotNull(list.ContainerFromIndex(list.ItemCount - 1));

        void Check(string place)
        {
            var name = $"{place}-{width}{(dark ? "-dark" : "")}";
            screen.Capture(name);
            screen.CheckFits("bar");
            screen.CheckNames(name);
            screen.CheckText(name);
        }
    }
}

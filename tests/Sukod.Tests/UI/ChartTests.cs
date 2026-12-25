using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI.Controls;

namespace Sukod.Tests;

public class ChartTests
{
    private static async Task<FileTree> SampleDriveTree() =>
        (await Scanner.ScanAsync(
            new ScanRequest(SamplePlatform.Drive, AccessMode.Standard, new SampleDrive()), null, TestContext.Current.CancellationToken)).Tree;

    /// <summary>Two folders, two files, and two entries that are too small to see.</summary>
    private static FileTree SmallTree()
    {
        var tree = new FileTree(@"X:\");
        var first = tree.AddChildren(FileTree.Root,
        [
            new("films", 0, 0, 0, EntryFlags.Folder), new("music", 0, 0, 0, EntryFlags.Folder), new("photo.jpg", 200, 200, 0, 0),
            new("notes.txt", 100, 100, 0, 0), new("tiny", 0, 0, 0, 0), new("nothing", 0, 0, 0, EntryFlags.Folder),
        ]);
        tree.AddChildren(first, [new("a.mp4", 300, 300, 0, 0), new("b.mp4", 100, 100, 0, 0)]);
        tree.AddChildren(first + 1, [new("c.mp3", 300, 300, 0, 0)]);
        tree.Complete();
        return tree;
    }

    private static int Find(FileTree tree, string name) => Enumerable.Range(1, tree.Count - 1).Single(i => tree.Name(i) == name);

    private static ChartItem[] Items(EntryChart chart) => chart.GetVisualDescendants().OfType<ChartItem>().ToArray();

    private static ChartItem Item(EntryChart chart, string label) => Items(chart).Single(item => item.Label == label);

    /// <summary>Waits for the background work and draws the result.</summary>
    private static async Task Show(Screen screen, EntryChart chart)
    {
        screen.Capture();
        await chart.Ready;
        screen.Capture();
        await chart.Ready;
    }

    private static void Click(Screen screen, Visual target, MouseButton button = MouseButton.Left)
    {
        var place = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height - 4), screen.Window)!.Value;
        screen.Window.MouseMove(place);
        screen.Window.MouseDown(place, button);
        screen.Window.MouseUp(place, button);
    }

    [AvaloniaTheory]
    [InlineData(false, 960, 600)]
    [InlineData(true, 960, 600)]
    [InlineData(false, 380, 560)]
    [InlineData(true, 380, 560)]
    public async Task Treemap_of_a_drive_can_be_read(bool dark, int width, int height)
    {
        var tree = await SampleDriveTree();
        var chart = new TreemapView { Tree = tree, Margin = new Thickness(16) };
        using var screen = new Screen(new Border { Classes = { "card" }, Padding = default, Margin = new Thickness(16), Child = chart }, width, height, dark);
        await Show(screen, chart);
        var name = $"treemap-{width}{(dark ? "-dark" : "")}";
        screen.Capture(name);

        Assert.Equal(
            tree.Children(FileTree.Root).Count, Items(chart).Sum(item => item.IsGroup ? int.Parse(item.Label.Split(' ')[0]) : 1));
        screen.CheckText(name);
        Assert.All(chart.GetVisualDescendants().OfType<TextBlock>(), text => Assert.True(text.FontSize >= 13));
        Assert.Contains(chart.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Videos" && text.FindAncestorOfType<ChartItem>() is not null);
    }
}

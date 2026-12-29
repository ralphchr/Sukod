using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Sukod.Core;
using Sukod.UI;
using Sukod.UI.Pages;

namespace Sukod.Tests;

public sealed class WholeFileTests : IDisposable
{
    private readonly SamplePlatform _platform = new();
    private readonly string _path;

    public WholeFileTests()
    {
        _path = Path.Combine(_platform.DataFolder, "export.csv");
        File.WriteAllText(_path, "older export");
    }

    public void Dispose() => _platform.Dispose();

    [AvaloniaFact]
    public async Task Export_replaces_an_older_file_only_when_it_is_complete()
    {
        var shell = new Shell(_platform) { Storage = Picker(PickedFile(_path)) };
        await shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        var overview = (OverviewPage)shell.Page;

        using (File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await overview.ExportCsv();
            Assert.StartsWith("This couldn't be written.", shell.Notice!.Text);
        }

        Assert.Equal("older export", File.ReadAllText(_path));
        Assert.Equal([_path], Directory.GetFiles(_platform.DataFolder));

        await overview.ExportCsv();
        Assert.Equal("Exported to export.csv", shell.Notice!.Text);
        Assert.True(new FileInfo(_path).Length > 100_000);
        Assert.Equal([_path], Directory.GetFiles(_platform.DataFolder));
    }

    [AvaloniaFact]
    public async Task Export_menu_opens_with_a_click_and_writes_a_table()
    {
        var shell = new Shell(_platform);
        using var screen = new Screen(new MainView(shell), 1280, 820);
        shell.Storage = Picker(PickedFile(_path));
        await shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        screen.Capture();
        var export = screen.Window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Export");

        Click(screen.Window, screen.PointIn(export));
        screen.Settle();
        var table = Assert.IsType<MenuItem>(Assert.IsType<MenuFlyout>(export.Flyout).Items[0]);
        Assert.Equal("Table as CSV", table.Header);
        var menu = TopLevel.GetTopLevel(table)!;
        Click(menu, table.TranslatePoint(new Point(table.Bounds.Width / 2, table.Bounds.Height / 2), menu)!.Value);

        await Wait.UntilAsync(() => shell.Notice is not null);
        Assert.Equal("Exported to export.csv", shell.Notice!.Text);
        Assert.StartsWith("Path,", File.ReadLines(_path).First());
        Assert.False(export.Flyout!.IsOpen);

        static void Click(TopLevel window, Point place)
        {
            window.MouseDown(place, MouseButton.Left);
            window.MouseUp(place, MouseButton.Left);
        }
    }

    [AvaloniaFact]
    public async Task Missing_window_for_choosing_files_is_told()
    {
        var shell = new Shell(_platform)
        {
            Storage = Fake.Of<IStorageProvider>((member, _) => member.StartsWith("get_Can") ? true : throw new InvalidOperationException("No Activity found")),
        };
        await shell.ScanAsync(SamplePlatform.Drive, "System drive", AccessMode.Standard);
        var overview = (OverviewPage)shell.Page;

        foreach (var pick in new[] { shell.Start.PickFolder, shell.Start.PickSavedScan, overview.ExportCsv, overview.ExportJson, overview.ExportScan })
        {
            shell.DismissNotice();
            await pick();
            Assert.Equal("The system's window for choosing files didn't open. This device may have no app for it.", shell.Notice!.Text);
            Assert.True(shell.IsFree);
        }
    }

    [Fact]
    public async Task Cancelled_write_leaves_the_older_file_alone()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() => WholeFile.WriteAsync(_path, output =>
        {
            output.WriteByte(1);
            throw new OperationCanceledException();
        }));

        Assert.Equal("older export", File.ReadAllText(_path));
        Assert.Equal([_path], Directory.GetFiles(_platform.DataFolder));
    }

    [Fact]
    public async Task Only_old_leftovers_of_saved_scans_are_removed()
    {
        var folder = Path.Combine(_platform.DataFolder, "scans");
        Directory.CreateDirectory(folder);
        var partial = "";
        await Assert.ThrowsAsync<IOException>(() => WholeFile.WriteAsync(Path.Combine(folder, "Drive" + SavedScans.Extension), _ =>
        {
            partial = Path.GetFileName(Directory.GetFiles(folder).Single());
            throw new IOException();
        }));
        var kept = new[]
        {
            "Drive" + SavedScans.Extension, "notes.part", "Drive.csv.abcdefgh.ijk.part", $"Drive{SavedScans.Extension}.abcdefgh.ijk.part.txt",
            $"New{SavedScans.Extension}.abcdefgh.ijk.part",
        };
        foreach (var name in kept.Append(partial))
        {
            File.WriteAllText(Path.Combine(folder, name), "");
            if (!name.StartsWith("New"))
                File.SetLastWriteTimeUtc(Path.Combine(folder, name), DateTime.UtcNow.AddDays(-2));
        }

        new SavedScanFolder(folder).RemoveLeftovers();
        new SavedScanFolder(Path.Combine(folder, "missing")).RemoveLeftovers();

        Assert.Equal(kept.Order(), Directory.GetFiles(folder).Select(Path.GetFileName).Order());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task File_without_a_path_is_deleted_only_after_it_was_opened(bool failsToOpen, bool deleted)
    {
        var wasDeleted = false;
        var file = Fake.Of<IStorageFile>((member, _) => member switch
        {
            "get_Path" => new Uri("content://documents/document/7"),
            "OpenWriteAsync" => failsToOpen ? throw new IOException("In use.") : Task.FromResult<Stream>(new MemoryStream()),
            "DeleteAsync" => Task.FromResult(wasDeleted = true),
            _ => throw new NotSupportedException(member),
        });

        await Assert.ThrowsAsync<IOException>(() => WholeFile.WriteAsync(file, _ => throw new IOException("The disk is full.")));

        Assert.Equal(deleted, wasDeleted);
    }

    private static IStorageFile PickedFile(string path) => Fake.Of<IStorageFile>((member, _) => member switch
    {
        "get_Path" => new Uri(path),
        "get_Name" => Path.GetFileName(path),
        _ => throw new NotSupportedException(member),
    });

    private static IStorageProvider Picker(IStorageFile file) => Fake.Of<IStorageProvider>((member, _) => member switch
    {
        "get_CanSave" => true,
        "SaveFilePickerAsync" => Task.FromResult<IStorageFile?>(file),
        _ => throw new NotSupportedException(member),
    });
}

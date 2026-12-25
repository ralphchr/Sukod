using Avalonia.Headless.XUnit;
using Avalonia.Platform.Storage;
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

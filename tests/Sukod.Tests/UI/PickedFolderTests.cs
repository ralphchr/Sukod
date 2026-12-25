using Avalonia.Headless.XUnit;
using Avalonia.Platform.Storage;
using Sukod.Core;
using Sukod.UI;

namespace Sukod.Tests;

public sealed class PickedFolderTests
{
    private static readonly ScanLocation[] Phone =
    [
        new("/storage/emulated/0", "Internal storage", LocationKind.InternalStorage, null),
        new("/storage/1A2B-3C4D", "SD card", LocationKind.SdCard, null),
    ];

    [Theory]
    [InlineData("content://com.android.externalstorage.documents/tree/primary%3AMusic", "/storage/emulated/0/Music")]
    [InlineData("content://com.android.externalstorage.documents/tree/primary%3AMy%20files%2F100%25%20%23%C3%A9%3A1", "/storage/emulated/0/My files/100% #é:1")]
    [InlineData("content://com.android.externalstorage.documents/tree/1A2B-3C4D%3A", "/storage/1A2B-3C4D")]
    [InlineData("content://com.android.externalstorage.documents/tree/1A2B-3C4D%3A/document/1A2B-3C4D%3APhotos%2FTrip", "/storage/1A2B-3C4D/Photos/Trip")]
    [InlineData("content://com.android.externalstorage.documents/tree/FFFF-0000%3APhotos", null)]
    [InlineData("content://com.example.online.documents/tree/primary%3AMusic", null)]
    [InlineData("content://com.android.externalstorage.documents/tree/downloads", null)]
    public void Folder_chosen_on_a_phone_leads_to_its_real_path(string picked, string? path) =>
        Assert.Equal(path, PickedFolder.PathOf(Folder(new Uri(picked), ""), Phone));

    [AvaloniaFact]
    public async Task Chosen_folder_is_scanned_and_an_online_one_is_refused()
    {
        using var platform = new SamplePlatform();
        var picked = new Uri(@"S:\Photos");
        var shell = new Shell(platform)
        {
            Storage = Fake.Of<IStorageProvider>((member, _) => member switch
            {
                "get_CanPickFolder" => true,
                "OpenFolderPickerAsync" => Task.FromResult<IReadOnlyList<IStorageFolder>>([Folder(picked, "Photos")]),
                _ => throw new NotSupportedException(member),
            }),
        };
        await shell.Start.RefreshAsync();

        await shell.Start.PickFolder();
        Assert.Equal(@"S:\Photos", shell.Scan!.Tree.RootPath);
        Assert.Equal("Photos", shell.Scan.Name);

        picked = new Uri("content://com.example.online.documents/tree/7");
        await shell.Start.PickFolder();
        Assert.Equal("This folder can't be scanned from here. Choose it under the device's own storage.", shell.Notice!.Text);
    }

    private static IStorageFolder Folder(Uri path, string name) => Fake.Of<IStorageFolder>((member, _) => member switch
    {
        "get_Path" => path,
        "get_Name" => name,
        _ => throw new NotSupportedException(member),
    });
}

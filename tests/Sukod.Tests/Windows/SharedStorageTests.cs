using Sukod.Droid.Shell;

namespace Sukod.Tests.Windows;

public class SharedStorageTests
{
    [Theory]
    [InlineData("/storage/emulated/0/Android/data", true)]
    [InlineData("/storage/emulated/10/android/OBB/", true)]
    [InlineData("/storage/1234-ABCD/Android/obb", true)]
    [InlineData("/sdcard/Android/data", true)]
    [InlineData("/storage/self/primary/Android/data", true)]
    [InlineData("/storage/emulated/0/Android", false)]
    [InlineData("/storage/emulated/0/Android/media", false)]
    [InlineData("/storage/emulated/0/Android/data\n", false)]
    [InlineData("/storage/emulated/0/Backup/Android/data", false)]
    [InlineData("/data/data", false)]
    public void Only_the_real_private_folders_count_as_private(string folder, bool isPrivate) =>
        Assert.Equal(isPrivate, SharedStorage.IsPrivate(folder));

    [Theory]
    [InlineData("/storage/emulated/0", true)]
    [InlineData("/sdcard", true)]
    [InlineData("/storage/1234-ABCD/x", true)]
    [InlineData("/storages", false)]
    [InlineData("/data/user/0", false)]
    public void Shared_storage_is_recognized(string path, bool isShared) =>
        Assert.Equal(isShared, SharedStorage.Contains(path));

    [Theory]
    [InlineData("/storage/1234-ABCD/x", true)]
    [InlineData("/storage/emulated/0/x", false)]
    [InlineData("/storage/self/primary/x", false)]
    [InlineData("/sdcard/x", false)]
    [InlineData("/data/storage/1234-ABCD/x", false)]
    public void Memory_cards_are_told_apart_from_internal_storage(string path, bool isOnCard) =>
        Assert.Equal(isOnCard, SharedStorage.IsOnCard(path));
}

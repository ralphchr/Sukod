using Sukod.Core;
using Sukod.Windows;

namespace Sukod.Tests.Windows;

/// <summary>
/// NTFS keeps a copy of size and date with every name of a file, and corrects only the one that a change went through.
/// </summary>
public sealed class OldListingTests : IDisposable
{
    private static readonly DateTime OldDate = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    /// <summary>Deletes for good what the app would, with the real check right before it.</summary>
    private sealed class ForGood(string folder) : FakePlatform, IFileRemover
    {
        private readonly WindowsRemover _remover = new();

        public override IFileRemover Remover => this;

        public bool CanRecycle(string path) => false;

        public void Recycle(string path) => throw new NotSupportedException();

        public void DeletePermanently(string path, in NewEntry expected)
        {
            Assert.StartsWith(folder + @"\", path);
            _remover.DeletePermanently(path, expected);
        }
    }

    /// <summary>Names of one file. All but the one it changed through are listed as they were before.</summary>
    private void Names(string old, string changed, int before, int after, string? alsoOld = null)
    {
        string[] olds = alsoOld is null ? [old] : [old, alsoOld];
        // a virus scanner that opens an old name in between corrects its listing
        for (var tries = 1; !TryNames(olds, changed, before, after); tries++)
        {
            Assert.True(tries < 5, "Something always corrects the listing at once.");
            foreach (var name in olds.Append(changed))
                File.Delete(_folder[name]);
        }
    }

    private bool TryNames(string[] olds, string changed, int before, int after)
    {
        var old = olds[0];
        _folder.File(old, before);
        File.SetLastWriteTimeUtc(_folder[old], OldDate);
        _folder.Folder(changed[..changed.LastIndexOf('\\')]);
        _folder.HardLink(changed, _folder[old]);
        foreach (var name in olds.Skip(1))
            _folder.HardLink(name, _folder[old]);
        using (var file = File.Open(_folder[changed], FileMode.Open, FileAccess.ReadWrite))
        {
            file.SetLength(after);
            file.Position = 0;
            file.WriteByte(1);
        }

        Assert.Equal(after, Listed(changed).Size);
        return olds.All(name => Listed(name).Size == before);
    }

    private NewEntry Listed(string name)
    {
        var entries = new List<NewEntry>();
        var path = _folder[name];
        new WindowsLister().List(Path.GetDirectoryName(path)!, entries, [], TestContext.Current.CancellationToken);
        return entries.Single(entry => entry.Name == Path.GetFileName(path));
    }

    private NewEntry Read(string name) =>
        new WindowsLister().Read(Path.GetDirectoryName(_folder[name])!, Path.GetFileName(name), TestContext.Current.CancellationToken)!.Value;

    private static async Task<ScanResult> Scan(string folder) => await Scanner.ScanAsync(
        new ScanRequest(folder, AccessMode.Standard, new WindowsLister()), null, TestContext.Current.CancellationToken);

    private Task<DeletionReport> Delete(FileTree tree, params string[] names)
    {
        var platform = new ForGood(_folder.Path);
        return Deletion.ExecuteAsync(
            tree, Plan(tree, names), platform, new WindowsLister(), allowPermanent: true, null, TestContext.Current.CancellationToken);
    }

    private DeletionPlan Plan(FileTree tree, params string[] names) => Deletion.Plan(
        tree, names.Select(name => tree.Descendants(FileTree.Root).Single(i => tree.FullPath(i) == _folder[name])), new ForGood(_folder.Path));

    [Theory]
    [InlineData(0, 500_000)]
    [InlineData(500_000, 10)]
    public async Task The_scan_has_the_real_size_and_the_file_can_be_deleted(int before, int after)
    {
        Names(@"a\first", @"b\second", before, after);
        _folder.File(@"a\plain", 7);

        var scan = await Scan(_folder.Path);

        Assert.True(scan.IsComplete);
        Assert.Equal(after + 7, scan.Tree.Size(FileTree.Root));
        Assert.Equal(Listed(@"b\second").Allocated + Listed(@"a\plain").Allocated, scan.Tree.Allocated(FileTree.Root));

        using var saved = new MemoryStream();
        await SavedScans.SaveAsync(scan, saved, TestContext.Current.CancellationToken);
        saved.Position = 0;
        var loaded = (await SavedScans.LoadAsync(saved, TestContext.Current.CancellationToken)).Tree;
        var changes = ScanComparison.Compare(loaded, (await Scan(_folder.Path)).Tree, TestContext.Current.CancellationToken);
        Assert.Empty(changes.Changes);
        Assert.Empty(changes.NotCompared);

        // the content of a folder is listed again before it goes, and a single file is read again
        Assert.Empty((await Delete(loaded, "a")).Failed);
        Assert.Empty((await Delete(loaded, @"b\second")).Failed);
        Assert.Equal([_folder["b"]], Directory.GetFileSystemEntries(_folder.Path));
        Assert.Empty(Directory.GetFileSystemEntries(_folder["b"]));
    }

    /// <summary>Not every drive has to correct a listing when a file is opened, so the scan and the listing can differ.</summary>
    [Theory]
    [InlineData(5000, true)]
    [InlineData(4999, false)]
    public async Task A_folder_with_an_old_listing_goes_only_when_its_file_is_as_scanned(int scanned, bool goes)
    {
        Names(@"a\first", @"b\second", 10, 5000);
        var tree = new FileTree(_folder.Path);
        var folder = tree.AddChildren(FileTree.Root, [new NewEntry("a", 0, 0, 0, EntryFlags.Folder)]);
        tree.AddChildren(folder, [Listed(@"b\second") with { Name = "first", Size = scanned }]);
        tree.Complete();

        var failed = (await Delete(tree, "a")).Failed;

        Assert.Equal(goes ? [] : [$@"{_folder[@"a\first"]} changed since the scan. Scan again first."], failed.Select(issue => issue.Detail));
        Assert.Equal(!goes, File.Exists(_folder[@"a\first"]));
        Assert.True(File.Exists(_folder[@"b\second"]));
    }

    [Fact]
    public async Task Two_of_three_names_free_nothing_when_the_file_changed_through_the_third()
    {
        Names("first", @"folder\third", 5000, 90_000, alsoOld: "second");
        var tree = (await Scan(_folder.Path)).Tree;

        var two = Plan(tree, "first", "second");
        Assert.Equal((0, 1, 90_000), (two.TotalSize, two.FilesWithOtherNames, two.SizeWithOtherNames));
        var report = await Delete(tree, "first", "second");
        Assert.Empty(report.Failed);
        Assert.Equal(0, report.FreedSize);
        Assert.Equal(90_000, new FileInfo(_folder[@"folder\third"]).Length);

        var last = Plan(tree, @"folder\third");
        Assert.Equal((90_000, 0), (last.TotalSize, last.FilesWithOtherNames));
    }

    [Fact]
    public async Task Two_names_of_one_file_are_never_duplicates_of_each_other()
    {
        Names("first", @"folder\third", 10, 90_000, alsoOld: "second");
        File.Copy(_folder[@"folder\third"], _folder["copy"]);
        var tree = (await Scan(_folder.Path)).Tree;

        var result = await DuplicateFinder.FindAsync(tree, new WindowsLister(), null, TestContext.Current.CancellationToken);

        Assert.Empty(result.Issues);
        // one name stands for the file, and only with the real size it is found next to its copy
        Assert.Equal(["copy", "first"], Assert.Single(result.Groups).Files.Select(tree.Name).Order());
    }

    [Fact]
    public async Task A_file_changed_through_a_name_outside_is_kept_until_the_next_scan()
    {
        Names(@"scanned\file", @"outside\other", 100, 5000);
        var scan = await Scan(_folder["scanned"]);
        // known limit: nothing in the listing tells that this is old
        Assert.Equal(100, scan.Tree.Size(FileTree.Root));

        var failed = Assert.Single((await Delete(scan.Tree, @"scanned\file")).Failed);

        Assert.EndsWith("changed since the scan. Scan again first.", failed.Detail);
        Assert.True(File.Exists(_folder[@"scanned\file"]));
        var next = await Scan(_folder["scanned"]);
        Assert.Equal(5000, next.Tree.Size(FileTree.Root));
        Assert.Empty((await Delete(next.Tree, @"scanned\file")).Failed);
        Assert.False(File.Exists(_folder[@"scanned\file"]));
        Assert.True(File.Exists(_folder[@"outside\other"]));
    }

    [Fact]
    public void Reading_a_name_gives_the_real_details_and_changes_nothing_in_the_file()
    {
        Names(@"a\first", @"b\second", 10, 5000);
        // Windows skips new access dates when the last one is recent
        File.SetLastAccessTimeUtc(_folder[@"b\second"], OldDate);
        var before = Dates(@"b\second");

        var first = Read(@"a\first");

        Assert.Equal(Listed(@"b\second") with { Name = "first" }, first);
        Assert.Equal(first, Listed(@"a\first"));
        Assert.Equal(before, Dates(@"b\second"));
    }

    private unsafe (long, long, long, long) Dates(string name)
    {
        using var file = Native.CreateFile(
            _folder[name], Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, 0, Native.OPEN_EXISTING, 0, 0);
        var basic = stackalloc long[5];
        Assert.True(Native.GetFileInformationByHandleEx(file, Native.FileBasicInfo, basic, 5 * sizeof(long)));
        return (basic[0], basic[1], basic[2], basic[3]);
    }

    [Fact]
    public async Task A_file_that_another_program_keeps_for_itself_is_still_measured()
    {
        Names(@"a\first", @"b\second", 10, 5000);
        using var alone = File.OpenHandle(_folder[@"b\second"], FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<IOException>(() => File.OpenHandle(_folder[@"a\first"]));

        var scan = await Scan(_folder.Path);

        Assert.True(scan.IsComplete);
        Assert.Equal(5000, scan.Tree.Size(FileTree.Root));
        Assert.Equal(5000, Read(@"a\first").Size);
    }

    [Fact]
    public async Task A_file_that_cannot_be_opened_is_unknown_and_not_taken_as_listed()
    {
        Names(@"a\first", @"b\second", 10, 5000);
        // without the right to synchronize, the file is visible but can't be opened
        TestFolder.Run("icacls", _folder[@"b\second"], "/deny", "*S-1-1-0:(S)", "/Q");
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => Read(@"a\first"));

            var scan = await Scan(_folder.Path);

            Assert.Equal(0, scan.Tree.Size(FileTree.Root));
            Assert.True(scan.Tree.FindIncomplete()[FileTree.Root]);
            Assert.Equal([IssueReason.AccessDenied, IssueReason.AccessDenied], scan.Issues.Select(issue => issue.Reason));
        }
        finally
        {
            TestFolder.Run("icacls", _folder[@"b\second"], "/remove:d", "*S-1-1-0", "/Q");
        }
    }
}

using Sukod.Core;

namespace Sukod.Tests.Windows;

/// <summary>FAT and exFAT number files and folders only while they are in memory, so a number can change at any time.</summary>
public class MemoryCardDeletionTests
{
    [Fact]
    public async Task A_folder_that_gets_a_new_number_is_still_deleted()
    {
        var card = new Card();
        card.Disk.File(@"a\b\file");
        var cancel = TestContext.Current.CancellationToken;
        var tree = await card.Disk.Scan();
        var plan = Deletion.Plan(tree, [FakeDisk.Find(tree, "a")], card);

        var report = await Deletion.ExecuteAsync(tree, plan, card, card, allowPermanent: true, null, cancel);

        Assert.Empty(report.Failed);
        Assert.Empty(card.Disk.Names);
    }

    private sealed class Card : FakePlatform, IFileLister, IFileRemover
    {
        private uint _number;

        public FakeDisk Disk { get; } = new();

        private IFileLister Lister => Disk;

        public override IFileRemover Remover => this;

        public bool ReportsSizeOnDisk => true;

        public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
        {
            Lister.List(folder, entries, issues, cancel);
            for (var i = 0; i < entries.Count; i++)
                entries[i] = Renumber(entries[i]);
        }

        public NewEntry? Read(string folder, string name, CancellationToken cancel) =>
            Lister.Read(folder, name, cancel) is { } entry ? Renumber(entry) : null;

        private NewEntry Renumber(NewEntry entry) =>
            (entry.Flags & EntryFlags.Folder) != 0 ? entry with { FileId = ++_number } : entry;

        public Stream OpenRead(string path) => throw new NotSupportedException();

        public bool CanRecycle(string path) => false;

        public void Recycle(string path) => throw new NotSupportedException();

        public void DeletePermanently(string path, in NewEntry expected)
        {
            if (expected.FileId != 0 && expected.FileId != ++_number)
                throw new IOException("It changed after it was checked, so it was not deleted.");
            ((IFileRemover)Disk).DeletePermanently(path, expected);
        }
    }
}

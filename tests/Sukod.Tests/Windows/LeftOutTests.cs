using System.Text;
using Sukod.Core;
using Sukod.Droid.Shell;
using Sukod.UI;

namespace Sukod.Tests.Windows;

public class LeftOutTests
{
    private const string Closed = "1 find: .: Permission denied\n";

    /// <summary>Scans a small device with /proc and one folder through the lister for Shizuku and root.</summary>
    private static async Task<ScanResult> Scan(string folder)
    {
        const string mounts = "1 0 8:1 / / rw - ext4 a rw\n2 1 0:2 / /proc rw - proc proc rw\n\0";
        var answers = new Dictionary<string, string>
        {
            ["/"] = "./proc/41ed 0 0 1 2 1\n./data/41ed 4096 8 1 1 2\n/0 ",
            ["/data"] = folder,
        };
        var lister = new ShellLister(
            () =>
            {
                var requests = new MemoryStream();
                return new ShellSession(requests, new Answers(mounts, requests, answers));
            }, null);
        return await Scanner.ScanAsync(
            new ScanRequest(@"X:\", AccessMode.Root, new OnWindows(lister)), null, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task What_is_left_out_is_listed_but_nothing_is_missing()
    {
        var scan = await Scan("./file/81a4 5 8 1 1 3\n/0 ");

        var issue = Assert.Single(scan.Issues);
        Assert.Equal(("/proc", IssueReason.LeftOut), (issue.Path, issue.Reason));
        Assert.Equal("Left out on purpose. This is made up by the system (proc) and takes no storage.", Texts.Reason(issue));
        Assert.True(scan.IsComplete);
        Assert.All(Enumerable.Range(0, scan.Tree.Count), index => Assert.False(scan.Tree.Has(index, EntryFlags.Unreadable)));
        Assert.Equal(4096, scan.Tree.Allocated(FileTree.Root));
    }

    [Fact]
    public async Task An_unreadable_folder_next_to_it_still_makes_the_scan_incomplete()
    {
        var scan = await Scan("/" + Closed);

        Assert.Equal([IssueReason.AccessDenied, IssueReason.LeftOut], scan.Issues.Select(issue => issue.Reason).Order());
        Assert.False(scan.IsComplete);
        Assert.Contains(Enumerable.Range(0, scan.Tree.Count), index => scan.Tree.Has(index, EntryFlags.Unreadable));
    }

    /// <summary>Saved before LeftOut existed, with one issue for each of the other reasons.</summary>
    [Fact]
    public async Task An_older_saved_scan_keeps_its_meaning()
    {
        var file = Convert.FromBase64String(
            "U1VLT0RTQ04BeAHi0k9JLElkZGBuYNg+bbXnPQ4GBgZdQ0YGCBCAUAysDAwMEmCV+sk5+cWpKQwSjsnJqcXFLql5makpKFKMXJ55ocWpKGJMAmGJ"
            + "eZnFGWhKmeWccvKTs1NTnCqDK4tLUnNRNLEIBaUmprgWFeUXMYPcwdTIwAO1/WNwKgMDR1pmTirDx+BU1gYFAAAAAP//AwB2xjjn");
        var scan = await SavedScans.LoadAsync(new MemoryStream(file), TestContext.Current.CancellationToken);

        IssueReason[] before = [IssueReason.AccessDenied, IssueReason.InUse, IssueReason.Vanished, IssueReason.BlockedBySystem, IssueReason.ReadError];
        Assert.Equal(before.Select(reason => new ScanIssue("/data/closed", reason, reason.ToString())), scan.Issues);
        Assert.False(scan.IsComplete);
    }

    /// <summary>The scanner only accepts full paths of the system it runs on.</summary>
    private sealed class OnWindows(IFileLister inner) : IFileLister
    {
        public bool ReportsSizeOnDisk => true;

        public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel) =>
            inner.List(folder[2..].Replace('\\', '/'), entries, issues, cancel);

        public Stream OpenRead(string path) => throw new NotSupportedException();
    }

    /// <summary>Answers each folder that was asked for, as the listing program does.</summary>
    private sealed class Answers(string mounts, MemoryStream requests, Dictionary<string, string> answers) : Stream
    {
        private MemoryStream _current = new(Encoding.Latin1.GetBytes(mounts));
        private int _asked;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_current.Position == _current.Length)
            {
                var path = Encoding.UTF8.GetString(requests.ToArray().AsSpan(_asked..^1));
                _asked = (int)requests.Length;
                _current = new MemoryStream(Encoding.Latin1.GetBytes(answers[path] + "\0"));
            }

            return _current.Read(buffer, offset, count);
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

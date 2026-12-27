using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text;
using Sukod.Core;
using Sukod.Droid.Shell;

namespace Sukod.Tests.Windows;

public class ShellListerTests
{
    private const string Mounts = "1 0 8:1 / / rw - ext4 a rw\n2 1 0:2 / /proc rw - proc proc rw\n\0";
    private MemoryStream _requests = new();
    private readonly List<NewEntry> _entries = [];
    private readonly List<ScanIssue> _issues = [];
    private int _started;

    private ShellLister Lister(string answers, IFileLister? own = null, int perRead = int.MaxValue, TimeSpan? keep = null) => new(
        () =>
        {
            _started++;
            _requests = new MemoryStream();
            return new ShellSession(_requests, new Pieces(Encoding.Latin1.GetBytes(Mounts + answers), perRead));
        }, own, keep);

    private void List(ShellLister lister, string folder = "/data/x") =>
        lister.List(folder, _entries, _issues, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(1)]
    public void Odd_names_come_through_unchanged(int perRead)
    {
        string[] names =
        [
            "plain", "line\nbreak", "ends with a break\n", "-rf", "'single' \"double\"", "$(reboot) `reboot`", " spaces ",
            @"back\slash \0", ".hidden", "*", "{}", "0 1 2",
        ];
        var records = string.Concat(names.Select((name, i) => $"./{name}/81a4 {i} 8 1700000000 65079 {i + 100}\n"));

        List(Lister(records + "./invalid \xFF/81a4 1 8 1700000000 65079 99\n/0 \0", perRead: perRead));

        Assert.Equal([.. names, "invalid \uDCFF"], _entries.Select(entry => entry.Name));
        Assert.Equal(
            new NewEntry("line\nbreak", 1, 4096, 1700000000, EntryFlags.ViewOnly, new UInt128(254UL << 32 | 55, 101)), _entries[1]);
        Assert.All(_entries, entry => Assert.True(entry.Flags.HasFlag(EntryFlags.ViewOnly)));
        Assert.Empty(_issues);
        Assert.Equal("/data/x\0", Encoding.UTF8.GetString(_requests.ToArray()));
    }

    [Fact]
    public void Folders_links_and_dates_are_recognized()
    {
        List(Lister("./f/41ed 4096 8 -5 1 2\n./l/a1ff 11 0 99999999999 1 3\n/0 \0"));

        Assert.Equal(
            [
                new("f", 0, 0, 1, EntryFlags.Folder | EntryFlags.ViewOnly, new UInt128(1, 2)),
                new("l", 11, 0, uint.MaxValue, EntryFlags.Link | EntryFlags.ViewOnly, new UInt128(1, 3)),
            ], _entries);
    }

    [Fact]
    public void One_process_answers_many_folders()
    {
        var lister = Lister("./a/81a4 1 8 1 1 1\n/0 \0/0 \0./b/81a4 1 8 1 1 1\n/0 \0");
        List(lister);
        List(lister);
        List(lister, "/data/line\nbreak");

        Assert.Equal(["a", "b"], _entries.Select(entry => entry.Name));
        Assert.Equal(1, _started);
        Assert.Equal("/data/x\0/data/x\0/data/line\nbreak\0", Encoding.UTF8.GetString(_requests.ToArray()));
    }

    [Theory]
    [InlineData("1 find: .: Permission denied\n", typeof(UnauthorizedAccessException))]
    [InlineData("2 /system/bin/sh[4]: cd: /data/x: No such file or directory", typeof(DirectoryNotFoundException))]
    [InlineData("2 /system/bin/sh[4]: cd: /data/x: Not a directory", typeof(IOException))]
    [InlineData("127 ", typeof(IOException))]
    public void A_folder_that_cannot_be_read_throws(string answer, Type expected)
    {
        var lister = Lister($"/{answer}\0/0 \0");

        Assert.Throws(expected, () => List(lister));
        // the answer was complete, so the process can go on
        List(lister);
        Assert.Equal(1, _started);
    }

    [Theory]
    [InlineData("find: './init': Permission denied\n", IssueReason.AccessDenied)]
    [InlineData("stat: './gone': No such file or directory\n", IssueReason.Vanished)]
    [InlineData("find: ./init: I/O error\n", IssueReason.ReadError)]
    public void A_missing_entry_makes_the_folder_incomplete(string error, IssueReason reason)
    {
        List(Lister($"./a/81a4 1 8 1 1 1\n/1 {error}\0"));

        Assert.Single(_entries);
        Assert.Equal(new ScanIssue("/data/x", reason, error), Assert.Single(_issues));
    }

    [Theory]
    [InlineData("./a/81a4 1 8 1 1 1\n./b/81a4 1")]
    [InlineData("./a/81a4 1 8 1 1 1\n./b/81a4 1/137 \0")]
    [InlineData("./a/81a4 1 8 1 1 1\n")]
    public void A_process_that_stops_halfway_is_an_error_and_not_used_again(string cut)
    {
        var lister = Lister(cut);

        Assert.Throws<IOException>(() => List(lister));
        Assert.Equal(("a", EntryFlags.ViewOnly), (_entries[0].Name, _entries[0].Flags));
        Assert.Throws<IOException>(() => List(lister));
        Assert.Equal(2, _started);
    }

    [Fact]
    public void A_cancelled_listing_does_not_answer_the_next_question()
    {
        using var cancel = new CancellationTokenSource();
        var lister = Lister("./a/81a4 1 8 1 1 1\n/0 \0");
        cancel.Cancel();

        Assert.Throws<OperationCanceledException>(() => lister.List("/data/x", _entries, _issues, cancel.Token));
        List(lister);

        Assert.Single(_entries);
    }

    /// <summary>As a session waits for the next piece, but not a whole second.</summary>
    internal static byte[]? Next(BlockingCollection<byte[]> answers, CancellationToken cancel) =>
        answers.TryTake(out var piece, 10, cancel) ? piece : null;

    /// <summary>A su that starts but never says anything.</summary>
    private ShellLister Silent(Func<BlockingCollection<byte[]>, CancellationToken, byte[]?>? next) => new(
        () =>
        {
            _started++;
            _requests = new MemoryStream();
            return new ShellSession(_requests, new Pipe().Reader.AsStream(), null, next);
        }, null);

    [Fact]
    public void Only_the_first_folder_waits_for_a_process_that_never_answers()
    {
        var lister = Silent(Next);

        Assert.Contains("no answer for 60 seconds", Assert.Throws<TimeoutException>(() => List(lister)).Message);
        Assert.False(_requests.CanWrite);
        Assert.Contains("no answer", Assert.Throws<TimeoutException>(() => List(lister)).Message);
        Assert.Equal(1, _started);
    }

    [Fact]
    public void A_process_that_never_answers_can_be_cancelled()
    {
        using var cancel = new CancellationTokenSource(100);

        Assert.Throws<OperationCanceledException>(
            () => Silent(null).List("/data/x", _entries, _issues, cancel.Token));
    }

    /// <summary>
    /// The answer comes after so many waits without one. While Android keeps an app frozen, one wait runs out, and the
    /// answer needs a moment after that. A large folder is silent for minutes on a slow card, because find looks at some
    /// ten thousand files before it prints the first.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(59, 299)]
    public void Waits_without_an_answer_are_not_the_end(int start, int folder)
    {
        var pipe = new Pipe();
        var results = pipe.Writer.AsStream();
        var waits = 0;
        var lister = new ShellLister(
            () => new ShellSession(new MemoryStream(), pipe.Reader.AsStream(), null, (answers, _) =>
            {
                waits++;
                if (waits == start + 1)
                    results.Write(Encoding.Latin1.GetBytes(Mounts));
                else if (waits == start + 1 + folder + 1)
                    results.Write(Encoding.Latin1.GetBytes("./a/81a4 1 8 1 1 1\n/0 \0"));
                else
                    return null;
                return answers.Take();
            }), null);

        List(lister);

        Assert.Equal("a", Assert.Single(_entries).Name);
    }

    [Fact]
    public void Processes_end_when_the_scan_is_over()
    {
        const string answer = "./a/81a4 1 8 1 1 1\n/0 \0";
        var lister = Lister(answer + answer, keep: TimeSpan.FromMilliseconds(50));
        List(lister);

        Assert.True(SpinWait.SpinUntil(() => !_requests.CanWrite, TimeSpan.FromSeconds(10)));
        List(lister);
        Assert.Equal((2, 2), (_started, _entries.Count));
    }

    [Fact]
    public void A_view_without_the_folders_of_other_apps_is_refused()
    {
        var lister = new ShellLister(
            () => new ShellSession(new MemoryStream(), new MemoryStream(Encoding.Latin1.GetBytes(RootCommand.Hidden + "\0"))), null);

        Assert.Contains("hides the folders", Assert.Throws<InvalidOperationException>(() => List(lister, "/")).Message);
        Assert.Empty(_entries);
    }

    [Fact]
    public void Other_file_systems_are_shown_as_links_with_a_reason()
    {
        List(Lister("./proc/416d 0 0 1 20 1\n./data/41ed 0 0 1 1 2\n/0 \0"), "/");

        Assert.Equal(EntryFlags.Folder | EntryFlags.Link | EntryFlags.ViewOnly, _entries[0].Flags);
        Assert.Equal(EntryFlags.Folder | EntryFlags.ViewOnly, _entries[1].Flags);
        Assert.Equal("/proc", Assert.Single(_issues).Path);
    }

    [Theory]
    [InlineData("data/x")]
    [InlineData("/data/x\0/data/y")]
    [InlineData("")]
    public void Only_one_full_path_can_be_asked_for(string path)
    {
        Assert.Throws<ArgumentException>(() => List(Lister("/0 \0/0 \0"), path));
        Assert.Equal(0, _requests.Length);
    }

    [Fact]
    public void What_the_app_can_reach_itself_stays_deletable()
    {
        var cancel = TestContext.Current.CancellationToken;
        var lister = Lister("./a/81a4 1 8 1 1 1\n/0 \0", new Own());

        List(lister, "/storage/emulated/0/DCIM");
        Assert.Equal((0, EntryFlags.None), (_started, _entries.Single().Flags));
        Assert.Equal("own", lister.Read("/storage/emulated/0", "own", cancel)!.Value.Name);

        List(lister, "/storage/emulated/0/Android/data/app");
        Assert.Equal((1, EntryFlags.ViewOnly), (_started, _entries[1].Flags));
        Assert.Contains("never into files", Assert.Throws<IOException>(() => lister.OpenRead("/data/x/a")).Message);
    }

    /// <summary>The scan does this when the names of one file were listed with different sizes.</summary>
    [Fact]
    public void One_entry_can_be_read_again()
    {
        var cancel = TestContext.Current.CancellationToken;
        const string now = "./a/81a4 7 8 1 1 1\n/0 \0";
        IFileLister lister = Lister(now + now + "/1 find: .: Permission denied\n\0");

        Assert.Equal(new NewEntry("a", 7, 4096, 1, EntryFlags.ViewOnly, new UInt128(1, 1)), lister.Read("/data/x", "a", cancel));
        Assert.Null(lister.Read("/data/x", "A", cancel));
        Assert.Throws<UnauthorizedAccessException>(() => lister.Read("/data/x", "a", cancel));
    }

    private sealed class Own : IFileLister
    {
        public bool ReportsSizeOnDisk => true;

        public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel) =>
            entries.Add(new NewEntry("own", 1, 1, 1, EntryFlags.None));

        public Stream OpenRead(string path) => throw new NotSupportedException();
    }

    /// <summary>A pipe that hands out its content in pieces, as real ones do.</summary>
    private sealed class Pieces(byte[] content, int size) : MemoryStream(content)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, size));
    }
}

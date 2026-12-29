using System.Globalization;
using System.Text;
using System.Text.Json;
using Sukod.Core;

namespace Sukod.Tests;

public class ScanExporterTests
{
    private static ScanResult Sample()
    {
        var tree = new FileTree(@"C:\");
        var first = tree.AddChildren(FileTree.Root,
        [
            new("Folder", 0, 0, 0, EntryFlags.Folder | EntryFlags.Hidden),
            new("a, \"b\"", 1000, 4096, 1_700_000_000, EntryFlags.Hidden | EntryFlags.System),
            new("gone", 5, 5, 0, EntryFlags.None),
        ]);
        tree.AddChildren(first, [new("half \uD800", 5, 8, 0, EntryFlags.None), new("link", 0, 0, 0, EntryFlags.Folder | EntryFlags.Link),
            new("x;=HYPERLINK(1)", 0, 0, 1_700_000_000, 0), new("tab\t=1", 0, 0, 0, 0)]);
        tree.Complete();
        tree.Remove(first + 2);
        return SavedScansTests.Result(
            tree, new(@"C:\secret", IssueReason.AccessDenied, "=1+1"), new("@odd", IssueReason.ReadError, "line 1\r\nline 2"));
    }

    private static async Task<byte[]> Export(Func<ScanResult, Stream, CancellationToken, Task> export, ScanResult scan)
    {
        using var stream = new MemoryStream();
        await export(scan, stream, TestContext.Current.CancellationToken);
        return stream.ToArray();
    }

    [Fact]
    public async Task Csv_is_safe_for_spreadsheets()
    {
        // a culture with other digits and separators must not change the file
        CultureInfo.CurrentCulture = new CultureInfo("ar-SA");

        var bytes = await Export(ScanExporter.WriteCsvAsync, Sample());

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal(
            string.Join("\r\n",
                "Path,Type,Size,Size on disk,Modified,Flags,Details",
                "C:\\,Scan,1005,4104,2026-06-15T04:30:00Z,,\"Access: Full. Limited: no. Stopped early: yes. Unreadable items: 2. "
                    + "At least, not everything inside could be read.\"",
                // because of the last file in it
                "C:\\Folder,Folder,5,8,,Hidden,\"At least, not everything inside could be read\"",
                "\"C:\\a, \"\"b\"\"\",File,1000,4096,2023-11-14T22:13:20Z,\"Hidden, System\",",
                "C:\\Folder\\half \uFFFD,File,5,8,,,",
                @"C:\Folder\link,Link,0,0,,Link,",
                // where the comma is the decimal sign, spreadsheets split at semicolons
                "\"C:\\Folder\\x;=HYPERLINK(1)\",File,0,0,2023-11-14T22:13:20Z,,",
                // no size and no date: its details couldn't be read, so 0 would be wrong
                "\"C:\\Folder\\tab\t=1\",File,,,,,",
                @"C:\secret,Unreadable,,,,AccessDenied,'=1+1",
                "'@odd,Unreadable,,,,ReadError,\"line 1\r\nline 2\"",
                ""),
            Encoding.UTF8.GetString(bytes[3..]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task What_was_left_out_on_purpose_is_never_counted_as_unreadable(int unread)
    {
        ScanIssue[] issues =
        [
            new("X:\\proc", IssueReason.LeftOut, "It takes no storage."), new("X:\\sys", IssueReason.LeftOut, "It takes no storage."),
            .. Enumerable.Repeat(new ScanIssue("X:\\data", IssueReason.ReadError, "No."), unread),
        ];
        var lister = new FakeLister((_, entries, found, _) =>
        {
            entries.AddRange([new("a", 5, 5, 1, 0), new("proc", 0, 0, 1, EntryFlags.Folder | EntryFlags.Link)]);
            found.AddRange(issues);
        });
        var last = new LastProgress();
        var cancel = TestContext.Current.CancellationToken;

        var scan = await Scanner.ScanAsync(new ScanRequest("X:\\", AccessMode.Root, lister), last, cancel);
        using var saved = new MemoryStream();
        await SavedScans.SaveAsync(scan, saved, cancel);
        saved.Position = 0;
        var opened = await SavedScans.LoadAsync(saved, cancel);

        Assert.Equal(unread, last.Issues);
        foreach (var result in new[] { scan, opened })
        {
            Assert.Equal((unread, unread == 0), (result.UnreadableCount, result.IsComplete));
            Assert.Equal(issues, result.Issues);

            var lines = Encoding.UTF8.GetString(await Export(ScanExporter.WriteCsvAsync, result)).Split("\r\n");
            Assert.Contains($"Unreadable items: {unread}. Left out on purpose: 2.", lines[1]);
            Assert.Equal((2, unread), (lines.Count(line => line.Contains(",Left out,,,,LeftOut,")), lines.Count(line => line.Contains(",Unreadable,,,,ReadError,"))));

            using var json = JsonDocument.Parse(await Export(ScanExporter.WriteJsonAsync, result));
            Assert.Equal(unread == 0, json.RootElement.GetProperty("complete").GetBoolean());
            Assert.Equal(2, json.RootElement.GetProperty("issues").EnumerateArray().Count(issue => issue.GetProperty("reason").GetString() == "LeftOut"));
        }
    }

    private sealed class LastProgress : IProgress<ScanProgress>
    {
        public int? Issues { get; private set; }

        public void Report(ScanProgress value) => Issues = value.Issues;
    }

    [Fact]
    public async Task Json_contains_the_scan_its_issues_and_all_entries()
    {
        using var json = JsonDocument.Parse(await Export(ScanExporter.WriteJsonAsync, Sample()));
        var root = json.RootElement;

        Assert.Equal(@"C:\", root.GetProperty("root").GetString());
        Assert.Equal("Full", root.GetProperty("mode").GetString());
        Assert.False(root.GetProperty("limited").GetBoolean());
        Assert.True(root.GetProperty("cancelled").GetBoolean());
        Assert.False(root.GetProperty("complete").GetBoolean());
        Assert.EndsWith("Z", root.GetProperty("startedAt").GetString());
        Assert.Equal((1005, 4), (root.GetProperty("size").GetInt64(), root.GetProperty("files").GetInt32()));
        Assert.Equal(["C:\\secret|AccessDenied|=1+1", "@odd|ReadError|line 1\r\nline 2"], root.GetProperty("issues").EnumerateArray()
            .Select(i => $"{i.GetProperty("path")}|{i.GetProperty("reason")}|{i.GetProperty("detail")}"));
        var entries = root.GetProperty("entries").EnumerateArray().ToDictionary(e => e.GetProperty("path").GetString()!);
        Assert.Equal([@"C:\Folder", "C:\\Folder\\half \uFFFD", @"C:\Folder\link", "C:\\Folder\\tab\t=1", @"C:\Folder\x;=HYPERLINK(1)", "C:\\a, \"b\""], entries.Keys.Order(StringComparer.Ordinal));
        var file = entries["C:\\a, \"b\""];
        Assert.Equal(
            ("file", 1000, 4096, "2023-11-14T22:13:20Z", "Hidden, System"),
            (file.GetProperty("type").GetString(), file.GetProperty("size").GetInt64(), file.GetProperty("sizeOnDisk").GetInt64(),
                file.GetProperty("modified").GetString(), file.GetProperty("flags").GetString()));
        Assert.False(entries["C:\\Folder\\half \uFFFD"].TryGetProperty("modified", out _));
        Assert.Equal((0, 0), (entries[@"C:\Folder\x;=HYPERLINK(1)"].GetProperty("size").GetInt64(), entries[@"C:\Folder\x;=HYPERLINK(1)"].GetProperty("sizeOnDisk").GetInt64()));
        Assert.Equal(["path", "type"], entries["C:\\Folder\\tab\t=1"].EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public async Task Folders_with_something_unreadable_deep_inside_say_so()
    {
        var tree = new FileTree("/r");
        var first = tree.AddChildren(FileTree.Root, [new("outer", 0, 0, 0, EntryFlags.Folder), new("fine", 0, 0, 0, EntryFlags.Folder)]);
        var inner = tree.AddChildren(first, [new("inner", 0, 0, 0, EntryFlags.Folder), new("a", 7, 7, 1, 0)]);
        tree.AddChildren(first + 1, [new("b", 7, 7, 1, 0)]);
        tree.AddChildren(inner, [new("closed", 0, 0, 0, EntryFlags.Folder | EntryFlags.Unreadable)]);
        tree.Complete();
        var scan = SavedScansTests.Result(tree, new ScanIssue("/r/outer/inner/closed", IssueReason.AccessDenied, "no"));

        var rows = Encoding.UTF8.GetString(await Export(ScanExporter.WriteCsvAsync, scan)).Split("\r\n");
        Assert.Equal(
            ["/r/outer", "/r/outer/inner", "/r/outer/inner/closed"],
            rows.Where(row => row.EndsWith(",\"At least, not everything inside could be read\"")).Select(row => row[..row.IndexOf(',')]).Order());
        Assert.Contains(rows, row => row.StartsWith("/r/fine,Folder,7,") && row.EndsWith(','));
        Assert.EndsWith("Unreadable items: 1. At least, not everything inside could be read.", rows[1].TrimEnd('"'));

        using var json = JsonDocument.Parse(await Export(ScanExporter.WriteJsonAsync, scan));
        Assert.Equal(
            ["/r/outer", "/r/outer/inner", "/r/outer/inner/closed"],
            json.RootElement.GetProperty("entries").EnumerateArray()
                .Where(entry => entry.TryGetProperty("incomplete", out var incomplete) && incomplete.GetBoolean())
                .Select(entry => entry.GetProperty("path").GetString()).Order());
        Assert.True(json.RootElement.GetProperty("incomplete").GetBoolean());
    }

    [Fact]
    public async Task A_total_that_is_exact_is_not_called_incomplete_because_of_a_date()
    {
        var tree = new FileTree("/r");
        tree.AddChildren(FileTree.Root, [new("a", 7, 7, 0, 0)]);
        tree.Complete();
        var scan = SavedScansTests.Result(tree, new ScanIssue("/r/a", IssueReason.ReadError, "The file has an invalid date."));

        Assert.EndsWith("Unreadable items: 1.", Encoding.UTF8.GetString(await Export(ScanExporter.WriteCsvAsync, scan)).Split("\r\n")[1]);
        using var json = JsonDocument.Parse(await Export(ScanExporter.WriteJsonAsync, scan));
        Assert.Equal(
            (false, false),
            (json.RootElement.GetProperty("complete").GetBoolean(), json.RootElement.GetProperty("incomplete").GetBoolean()));
    }

    [Fact]
    public async Task Size_on_disk_is_left_out_when_unknown()
    {
        var tree = new FileTree("/r");
        tree.AddChildren(FileTree.Root, [new("a", 1, 1, 0, 0)]);
        tree.Complete();
        var scan = new ScanResult
        {
            Tree = tree, Issues = [], Mode = AccessMode.Standard, StartedAt = default, Duration = default, FoundOnDisk = 1,
        };

        Assert.Contains("\r\n/r/a,File,1,,,,\r\n", Encoding.UTF8.GetString(await Export(ScanExporter.WriteCsvAsync, scan)));
        Assert.DoesNotContain("sizeOnDisk", Encoding.UTF8.GetString(await Export(ScanExporter.WriteJsonAsync, scan)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ScanExporter.WriteJsonAsync(scan, new MemoryStream(), new CancellationToken(true)));
    }

    [Fact]
    public async Task Large_scans_are_streamed()
    {
        var tree = new FileTree("/r");
        tree.AddChildren(FileTree.Root, [.. Enumerable.Range(0, 20_000).Select(i => new NewEntry($"file {i}", 1, 1, 0, 0))]);
        tree.Complete();
        var output = new BiggestWrite();

        await ScanExporter.WriteJsonAsync(SavedScansTests.Result(tree), output, TestContext.Current.CancellationToken);

        Assert.InRange(output.Biggest, 1, 200_000);
        using var json = JsonDocument.Parse(output.ToArray());
        Assert.Equal(20_000, json.RootElement.GetProperty("entries").GetArrayLength());
    }

    private sealed class BiggestWrite : MemoryStream
    {
        public int Biggest { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Biggest = Math.Max(Biggest, count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Biggest = Math.Max(Biggest, buffer.Length);
            base.Write(buffer);
        }
    }
}

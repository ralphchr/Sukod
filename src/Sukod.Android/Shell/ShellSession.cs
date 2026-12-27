using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Sukod.Core;

namespace Sukod.Droid.Shell;

/// <summary>
/// One running copy of the listing program in ListerService.java, which has more rights than the app. The app sends it
/// folder paths and nothing else, so no name can ever turn into a command.
/// </summary>
/// <remarks>
/// It first sends its mount table and a zero. After that, each path ending in a zero is answered with
/// "./name/mode size blocks date device number" and a line break per entry, and then "/status errors" and a zero.
/// No name can contain a slash or a zero, so nothing in a name can be mistaken for the next field.
/// </remarks>
internal sealed class ShellSession : IDisposable
{
    private readonly Stream _requests, _results;
    private readonly IDisposable? _process;
    private readonly Func<BlockingCollection<byte[]>, CancellationToken, byte[]?> _next;
    private readonly BlockingCollection<byte[]> _answers = [];
    private byte[] _buffer = [];
    private int _start;

    /// <param name="next">Takes the next piece of an answer, or null after a second without one. Tests don't wait that long.</param>
    public ShellSession(
        Stream requests, Stream results, IDisposable? process = null,
        Func<BlockingCollection<byte[]>, CancellationToken, byte[]?>? next = null)
    {
        (_requests, _results, _process) = (requests, results, process);
        _next = next ?? ((answers, cancel) => answers.TryTake(out var piece, 1000, cancel) ? piece : null);
        new Thread(Receive) { IsBackground = true }.Start();
    }

    public string ReadMounts(CancellationToken cancel)
    {
        var mounts = UnixName.Decode(ReadTo(0, 60, cancel));
        return !mounts.EndsWith(RootCommand.Hidden, StringComparison.Ordinal) ? mounts
            : throw new InvalidOperationException(
                "Your root app starts Sukod's commands in a place where Android hides the folders of other apps, so a scan would "
                + "miss them. If your root app has a setting for the mount namespace, set it to global.");
    }

    /// <summary>Returns what went wrong, or an empty text.</summary>
    /// <param name="folder">A full path without a zero, which would count as the end of one question.</param>
    public string List(string folder, List<NewEntry> entries, CancellationToken cancel)
    {
        // find looks at some ten thousand files before it prints the first, which takes minutes on a very slow card
        const int seconds = 300;
        _requests.Write([.. UnixName.Encode(folder), 0]);
        _requests.Flush();

        while (ReadTo((byte)'/', seconds, cancel).Length > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var name = UnixName.Decode(ReadTo((byte)'/', seconds, cancel));
            entries.Add(Parse(name, Encoding.ASCII.GetString(ReadTo((byte)'\n', seconds, cancel)).Split(' ')));
        }

        var end = UnixName.Decode(ReadTo(0, seconds, cancel));
        var split = end.IndexOf(' ');
        return end[(split + 1)..] is { Length: > 0 } errors ? errors
            : end[..split] == "0" ? "" : $"The listing failed with status {end[..split]}.";
    }

    private static NewEntry Parse(string name, string[] fields)
    {
        var numbers = CultureInfo.InvariantCulture;
        var entry = UnixEntry.Create(
            name,
            uint.Parse(fields[0], NumberStyles.AllowHexSpecifier, numbers),
            long.Parse(fields[1], numbers),
            long.Parse(fields[2], numbers),
            long.Parse(fields[3], numbers),
            UnixEntry.Id(ulong.Parse(fields[4], numbers), ulong.Parse(fields[5], numbers)));
        return entry with { Flags = entry.Flags | EntryFlags.ViewOnly };
    }

    /// <summary>
    /// Nothing can interrupt a read from a program that is stuck, and closing the pipe would wait for that read too. So
    /// only this thread reads and closes it.
    /// </summary>
    private void Receive()
    {
        var piece = new byte[1 << 16];
        try
        {
            while (_results.Read(piece) is > 0 and var count)
                _answers.Add(piece[..count]);
        }
        catch (IOException)
        {
            // the same as an end
        }

        _answers.CompleteAdding();
        _results.Dispose();
        _process?.Dispose();
    }

    /// <summary>The bytes before the next separator.</summary>
    /// <param name="seconds">How long the program may say nothing before it counts as stuck.</param>
    private ReadOnlySpan<byte> ReadTo(byte separator, int seconds, CancellationToken cancel)
    {
        var searched = 0;
        while (true)
        {
            var at = _buffer.AsSpan(_start + searched).IndexOfAny(separator, (byte)0);
            if (at >= 0)
            {
                var found = _buffer.AsSpan(_start, searched + at);
                if (_buffer[_start + searched + at] != separator)
                    throw new IOException("The listing was cut off.");
                _start += searched + at + 1;
                return found;
            }

            searched = _buffer.Length - _start;
            byte[]? piece;
            // one long wait would also end while Android keeps the app frozen, with the answer about to come
            for (var waits = 1; (piece = _next(_answers, cancel)) is null; waits++)
            {
                if (_answers.IsCompleted)
                    throw new IOException("The process with extra access has stopped.");
                if (waits == seconds)
                    throw new TimeoutException($"The process with extra access gave no answer for {seconds} seconds.");
            }

            _buffer = [.. _buffer.AsSpan(_start), .. piece];
            _start = 0;
        }
    }

    /// <summary>The program ends when no more questions can come.</summary>
    public void Dispose()
    {
        try
        {
            _requests.Dispose();
        }
        catch (IOException)
        {
            // the other side is gone already
        }
    }
}

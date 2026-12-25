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
internal sealed class ShellSession(Stream requests, Stream results, IDisposable? process = null) : IDisposable
{
    private byte[] _buffer = new byte[1 << 16];
    private int _start, _end;

    public string ReadMounts() => UnixName.Decode(ReadTo(0));

    /// <summary>Returns what went wrong, or an empty text.</summary>
    public string List(string folder, List<NewEntry> entries, CancellationToken cancel)
    {
        if (!folder.StartsWith('/') || folder.Contains('\0'))
            throw new ArgumentException("This is not a full path.", nameof(folder));
        requests.Write([.. UnixName.Encode(folder), 0]);
        requests.Flush();

        while (ReadTo((byte)'/').Length > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var name = UnixName.Decode(ReadTo((byte)'/'));
            entries.Add(Parse(name, Encoding.ASCII.GetString(ReadTo((byte)'\n')).Split(' ')));
        }

        var end = UnixName.Decode(ReadTo(0));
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

    /// <summary>The bytes before the next separator, valid until the next call.</summary>
    private ReadOnlySpan<byte> ReadTo(byte separator)
    {
        var searched = 0;
        while (true)
        {
            var at = _buffer.AsSpan(_start + searched, _end - _start - searched).IndexOfAny(separator, (byte)0);
            if (at >= 0)
            {
                var found = _buffer.AsSpan(_start, searched + at);
                if (_buffer[_start + searched + at] != separator)
                    throw new IOException("The listing was cut off.");
                _start += searched + at + 1;
                return found;
            }

            searched = _end - _start;
            if (_start > 0)
            {
                _buffer.AsSpan(_start, searched).CopyTo(_buffer);
                (_start, _end) = (0, searched);
            }
            else if (_end == _buffer.Length)
            {
                Array.Resize(ref _buffer, _buffer.Length * 2);
            }

            var read = results.Read(_buffer, _end, _buffer.Length - _end);
            if (read == 0)
                throw new IOException("The process with extra access has stopped.");
            _end += read;
        }
    }

    public void Dispose()
    {
        try
        {
            requests.Dispose();
        }
        catch (IOException)
        {
            // the other side is gone already
        }

        results.Dispose();
        process?.Dispose();
    }
}

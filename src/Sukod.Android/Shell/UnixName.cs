using System.Buffers;
using System.Text;

namespace Sukod.Droid.Shell;

/// <summary>
/// File names on Linux are bytes, usually but not always UTF-8. Invalid bytes become the characters U+DC80 to U+DCFF,
/// which valid text never contains, so every name can be turned back into exactly the same bytes.
/// </summary>
internal static class UnixName
{
    public static string Decode(ReadOnlySpan<byte> name)
    {
        var text = new StringBuilder(name.Length);
        Span<char> pair = stackalloc char[2];
        while (!name.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(name, out var rune, out var read) == OperationStatus.Done)
            {
                text.Append(pair[..rune.EncodeToUtf16(pair)]);
            }
            else
            {
                read = 1;
                text.Append((char)(0xDC00 + name[0]));
            }

            name = name[read..];
        }

        return text.ToString();
    }

    public static byte[] Encode(string name)
    {
        var bytes = new List<byte>(name.Length);
        Span<byte> buffer = stackalloc byte[4];
        for (var i = 0; i < name.Length;)
        {
            if (Rune.TryGetRuneAt(name, i, out var rune))
            {
                bytes.AddRange(buffer[..rune.EncodeToUtf8(buffer)]);
                i += rune.Utf16SequenceLength;
            }
            else
            {
                if (name[i] is < '\uDC80' or > '\uDCFF')
                    throw new ArgumentException("This text can't be a file name.", nameof(name));
                bytes.Add((byte)(name[i++] - 0xDC00));
            }
        }

        return [.. bytes];
    }
}

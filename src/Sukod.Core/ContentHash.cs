using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Sukod.Core;

/// <summary>SHA-256 of a file's content, or of its first and last block only.</summary>
internal readonly record struct ContentHash(UInt128 First, UInt128 Second)
{
    private const int Block = 1 << 16;

    /// <summary>Up to this size the ends are the whole file, so one read is enough.</summary>
    public const int SmallFile = 2 * Block;

    /// <param name="size">Size at the time of the scan. Throws when the file is shorter or longer now.</param>
    public static ContentHash Of(
        IFileLister reader, string path, long size, bool endsOnly, byte[] buffer, Action<int>? onRead, CancellationToken cancel)
    {
        using var stream = reader.OpenRead(path);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (endsOnly && size > SmallFile)
        {
            Read(Block, true);
            // content that comes through a root shell can only be read in order
            if (stream.CanSeek)
                stream.Seek(size - Block, SeekOrigin.Begin);
            else
                Read(size - SmallFile, false);
            Read(Block, true);
        }
        else
        {
            Read(size, true);
        }

        if (stream.Read(buffer, 0, 1) != 0)
            throw Changed();

        Span<ContentHash> hash = stackalloc ContentHash[1];
        sha.GetHashAndReset(MemoryMarshal.AsBytes(hash));
        return hash[0];

        void Read(long count, bool use)
        {
            while (count > 0)
            {
                cancel.ThrowIfCancellationRequested();
                var got = stream.Read(buffer, 0, (int)Math.Min(count, buffer.Length));
                if (got == 0)
                    throw Changed();
                if (use)
                    sha.AppendData(buffer, 0, got);
                onRead?.Invoke(got);
                count -= got;
            }
        }
    }

    private static IOException Changed() => new("The file changed since the scan.");
}

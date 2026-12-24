using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NovelEpub.Library;

// v5 stored only a whole-file hash. For a classic ZIP with an appended Calibre
// entry we can prove the prior bytes, without editing or unpacking the book.
// All other layouts fail closed until a verified original is available.
internal static class LegacyCalibreZip
{
    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    private static int I32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    internal static bool Matches(FileStream input, string original, CancellationToken token)
    {
        Span<byte> end = stackalloc byte[22];
        if (input.Length < end.Length) return false;
        input.Position = input.Length - end.Length;
        input.ReadExactly(end);
        int count = U16(end, 10), size = I32(end, 12), offset = I32(end, 16);
        if (I32(end, 0) != 0x06054b50 || I32(end, 4) != 0 || U16(end, 8) != count ||
            U16(end, 20) != 0 || count < 2 || size is < 46 or > 16 * 1024 * 1024 ||
            offset < 0 || (long)offset + size != input.Length - end.Length) return false;

        var directory = new byte[size];
        input.Position = offset;
        input.ReadExactly(directory);
        int cursor = 0;
        var flags = new List<int>();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (cursor > size - 46 || I32(directory, cursor) != 0x02014b50) return false;
            int names = U16(directory, cursor + 28);
            int next = cursor + 46 + names + U16(directory, cursor + 30) + U16(directory, cursor + 32);
            int local = I32(directory, cursor + 42);
            if (next > size || local < 0 || local > offset - 30) return false;
            if (i == count - 1)
            {
                if (next != size || !directory.AsSpan(cursor + 46, names).SequenceEqual("META-INF/calibre_bookmarks.txt"u8))
                    return false;
                offset = local;
                break;
            }
            // Calibre rewrites the general-purpose flags in both ZIP headers.
            if (U16(directory, cursor + 8) == 0x0816)
            {
                flags.Add(local + 6);
                directory[cursor + 8] = directory[cursor + 9] = 0;
            }
            cursor = next;
        }

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        input.Position = 0;
        flags.Sort();
        foreach (int flag in flags)
        {
            if (flag < input.Position || flag > offset - 2) return false;
            AppendUntil(flag);
            if (input.ReadByte() != 0x16 || input.ReadByte() != 0x08) return false;
            digest.AppendData([0, 0]);
        }
        AppendUntil(offset);
        digest.AppendData(directory, 0, cursor);
        BinaryPrimitives.WriteUInt16LittleEndian(end[8..], (ushort)(count - 1));
        BinaryPrimitives.WriteUInt16LittleEndian(end[10..], (ushort)(count - 1));
        BinaryPrimitives.WriteInt32LittleEndian(end[12..], cursor);
        BinaryPrimitives.WriteInt32LittleEndian(end[16..], offset);
        digest.AppendData(end);
        return Convert.ToHexStringLower(digest.GetHashAndReset()) == original;

        void AppendUntil(long stop)
        {
            while (input.Position < stop)
            {
                token.ThrowIfCancellationRequested();
                int n = (int)Math.Min(buffer.Length, stop - input.Position);
                input.ReadExactly(buffer.AsSpan(0, n));
                digest.AppendData(buffer, 0, n);
            }
        }
    }
}

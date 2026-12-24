using System.Security.Cryptography;
using System.Text;

namespace NovelEpub.Core.Reading;

public sealed partial class ReadingDocument
{
    // Retain only the last complete main-text layout. A new document generation
    // cannot reuse positions from a prior encoding, chapter edit or file revision.
    private byte[] PageKey(string layout) => SHA256.HashData(Encoding.UTF8.GetBytes($"{generation:N}:{layout}"));

    public List<TextPoint>? LoadPages(string layout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (storage == null || !File.Exists(storage + ".pages")) return null;
        try
        {
            using var file = OpenCache(storage + ".pages");
            long length = file.Length;
            if (length is < 72 or > MaxDirectoryBytes || length % 8 != 0) return null;
            Span<byte> key = stackalloc byte[32];
            ReadExactly(file, key, 0);
            if (!key.SequenceEqual(PageKey(layout))) return null;
            var data = new byte[(int)length - 32];
            ReadExactly(file, data, 32);
            token.ThrowIfCancellationRequested();
            var body = data.AsSpan(0, data.Length - 32);
            if (!SHA256.HashData(body).AsSpan().SequenceEqual(data.AsSpan(body.Length))) return null;
            var pages = new List<TextPoint>(body.Length / 8);
            for (int i = 0; i < body.Length; i += 8)
            {
                token.ThrowIfCancellationRequested();
                var point = new TextPoint(BitConverter.ToInt32(body[i..]), BitConverter.ToInt32(body[(i + 4)..]));
                if ((uint)point.Block >= MainCount || point.Offset is < 0 or > MaxChunkBytes ||
                    pages.Count > 0 && pages[^1].CompareTo(point) >= 0) return null;
                pages.Add(point);
            }
            return pages;
        }
        catch (Exception ex) when (CacheError(ex)) { return null; }
    }

    public void SavePages(string layout, IReadOnlyList<TextPoint> pages, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (storage == null || pages.Count == 0 || pages.Count > (MaxDirectoryBytes - 64) / 8) return;
        try
        {
            WriteAtomic(storage + ".pages", file =>
            {
                var data = new byte[pages.Count * 8];
                for (int i = 0; i < pages.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    BitConverter.TryWriteBytes(data.AsSpan(i * 8), pages[i].Block);
                    BitConverter.TryWriteBytes(data.AsSpan(i * 8 + 4), pages[i].Offset);
                }
                file.Write(PageKey(layout));
                file.Write(data);
                file.Write(SHA256.HashData(data));
            }, token);
        }
        catch (Exception ex) when (CacheError(ex)) { /* Pagination still works in memory. */ }
    }
}

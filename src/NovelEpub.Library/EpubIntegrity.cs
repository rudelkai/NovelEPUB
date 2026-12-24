using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.Data.Sqlite;
using NovelEpub.Core.Epub;

namespace NovelEpub.Library;

// The edition's original SHA-256 remains its identity. FileHash is the most recent
// verified copy, including any Calibre reading position, used for exact byte copies.
internal sealed record EpubIntegrity(string FileHash, string ContentHash, string? BookmarkHash)
{
    internal const string BookmarkPath = "META-INF/calibre_bookmarks.txt";
    private const int BookmarkLimit = 8 * 1024 * 1024;
    private bool HasOtherAnnotations { get; init; }
    private const string Magic = "encoding=json+base64:";

    internal void Store(SqliteConnection db, SqliteTransaction tx, string id) =>
        db.Execute(tx, """
            INSERT INTO epub_integrity(edition_id,file_sha256,content_sha256,bookmark_sha256)
            VALUES($id,$file,$content,$marks)
            ON CONFLICT(edition_id) DO UPDATE SET file_sha256=excluded.file_sha256,bookmark_sha256=excluded.bookmark_sha256
            WHERE epub_integrity.content_sha256=excluded.content_sha256
            """, ("id", id), ("file", FileHash), ("content", ContentHash), ("marks", BookmarkHash));

    internal static EpubIntegrity? Load(SqliteConnection db, string id) =>
        db.Read(null, "SELECT file_sha256,content_sha256,bookmark_sha256 FROM epub_integrity WHERE edition_id=$id",
            r => FromRow(r, 0), ("id", id)).SingleOrDefault();

    internal static EpubIntegrity? FromRow(SqliteDataReader r, int column) => r.IsDBNull(column) ? null :
        new(r.GetString(column), r.GetString(column + 1), r.Text(column + 2));

    // No entry is trusted by name or CRC alone. Hash every decompressed byte with
    // length-delimited, ordinal paths. The Calibre payload has its own narrow parser.
    internal static EpubIntegrity? Inspect(Stream input, string fileHash, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            PackageValidator.CheckMimetypeHeader(input);
            input.Position = 0;
            using var zip = new ZipArchive(input, ZipArchiveMode.Read, true);
            var package = new EpubArchive(zip, token, inspectText: false);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            string? marks = null;
            bool hasOther = false;
            foreach (var (name, entry) in package.Entries.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                using var stream = entry.Open();
                if (name == BookmarkPath)
                {
                    marks = ReadBookmarks(entry, stream, digest, token, out hasOther);
                    continue;
                }
                var path = Encoding.UTF8.GetBytes(name);
                digest.AppendData(BitConverter.GetBytes(path.Length));
                digest.AppendData(path);
                digest.AppendData(BitConverter.GetBytes(entry.Length));
                digest.AppendData(BitConverter.GetBytes(entry.Crc32));
                long left = entry.Length;
                while (left > 0)
                {
                    token.ThrowIfCancellationRequested();
                    int n = stream.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                    if (n == 0) throw new InvalidDataException();
                    digest.AppendData(buffer, 0, n);
                    left -= n;
                }
                if (stream.ReadByte() != -1) throw new InvalidDataException();
            }
            return new(fileHash, Convert.ToHexStringLower(digest.GetHashAndReset()), marks) { HasOtherAnnotations = hasOther };
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or XmlException
            or JsonException or FormatException or ArgumentException or NotSupportedException or OverflowException)
        {
            // An unknown format still supports exact SHA-256 verification.
            return null;
        }
    }

    private static string ReadBookmarks(ZipArchiveEntry entry, Stream input, IncrementalHash content, CancellationToken token,
        out bool hasOther)
    {
        hasOther = false;
        if (entry.Length is <= 0 or > BookmarkLimit) throw new InvalidDataException();
        var bytes = new byte[(int)entry.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException();
        string encoded = Encoding.ASCII.GetString(bytes);
        if (!encoded.StartsWith(Magic, StringComparison.Ordinal)) throw new InvalidDataException();
        using var json = JsonDocument.Parse(Convert.FromBase64String(encoded[Magic.Length..]));
        if (json.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
        foreach (var item in json.RootElement.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String) throw new InvalidDataException();
            if (type.GetString() is "bookmark" or "last-read")
            {
                bool removed = item.TryGetProperty("removed", out var deleted) && deleted.ValueKind == JsonValueKind.True;
                if (!removed && (!item.TryGetProperty("pos", out var pos) ||
                    pos.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(pos.GetString())))
                    throw new InvalidDataException();
                continue;
            }
            // Other annotations, such as notes and highlights, are protected too.
            hasOther = true;
            byte[] other = Encoding.UTF8.GetBytes(item.GetRawText());
            content.AppendData(BitConverter.GetBytes(-other.Length));
            content.AppendData(other);
        }
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal static bool Verify(FileStream input, string original, string actual, EpubIntegrity? known,
        CancellationToken token, out EpubIntegrity? verified)
    {
        verified = known;
        if (actual == known?.FileHash) return true;
        verified = Inspect(input, actual, token);
        if (actual == original) return true;
        if (verified == null) return false;
        if (known == null)
            return !verified.HasOtherAnnotations && verified.BookmarkHash != null && LegacyCalibreZip.Matches(input, original, token);
        return verified.BookmarkHash != known.BookmarkHash && verified.ContentHash == known.ContentHash;
    }
}

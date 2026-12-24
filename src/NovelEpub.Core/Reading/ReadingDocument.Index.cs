using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Reading;

public sealed partial class ReadingDocument
{
    private const int IndexVersion = 3;
    private const int ChunkSize = 128;
    private const int MaxChunkBytes = 16 * 1024 * 1024;
    private const int MaxDirectoryBytes = 64 * 1024 * 1024;
    private static readonly JsonSerializerOptions Pack = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record SourceStamp(long Bytes, long Ticks, string Sha256, bool Epub, string Parsing);
    private sealed record StoredBlock(int Line, int Part, int Character, ReadingBlock Block);
    private sealed record Chunk(long Start, int Compressed, int Expanded, byte[] Digest);
    private sealed record DirectoryInfo(int Version, Guid Generation, SourceStamp Source, string? Encoding, bool Automatic,
        int Count, int MainCount, string? Cover, bool Rtl, string? Warning, List<string> Fonts,
        List<string> Parts, Dictionary<string,int> Ends, Dictionary<string,TextPoint> Links,
        IReadOnlyList<ChapterLink> Chapters, List<Chunk> Chunks);

    private ChunkReader? index;
    private Task<bool>? verification;
    private Func<string, CancellationToken, bool>? checkFileHash;
    private string? storage;
    private Guid generation;
    public bool ReusedIndex => index != null;
    public bool HasPersistentIndex => storage != null;

    private Entry EntryAt(int block)
    {
        if (index == null) return entries[block];
        var item = index.Get(block);
        return new(0, 0, item.Line, item.Part, item.Character, item.Block.Heading, item.Block.Continued);
    }

    private static string ParsingKey(bool epub, ConversionOptions? options, ChapterOverrides? decisions)
    {
        if (epub) return "";
        var settings = new
        {
            regex = options?.Chapters == ChapterMode.Regex ? options.ChapterPattern : null,
            edits = decisions?.Ordered
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(settings)));
    }

    // Positional reads never change the ZIP reader's cursor on the shared read-only handle.
    private bool Matches(string expected, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        long offset = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int n = RandomAccess.Read(sourceHandle, buffer, offset);
            if (n == 0) break;
            hash.AppendData(buffer, 0, n);
            offset += n;
        }
        string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        return checkFileHash?.Invoke(actual, token) ?? expected.Equals(actual, StringComparison.OrdinalIgnoreCase);
    }

    public Task<bool> VerifySourceAsync(CancellationToken token)
    {
        if (index == null) return Task.FromResult(true);
        lock (resourceLock) return verification ??= Task.Run(() =>
        {
            try
            {
                bool valid = Matches(index.Info.Source.Sha256, token);
                token.ThrowIfCancellationRequested();
                if (!valid) index.Invalidate();
                return valid;
            }
            finally { if (!IsEpub) source.Dispose(); }
        }, token);
    }

    private static bool CacheError(Exception ex) => ex is IOException or InvalidDataException or JsonException
        or UnauthorizedAccessException or ArgumentException or OverflowException or NotSupportedException;

    private static void ReadExactly(FileStream file, Span<byte> buffer, long offset)
    {
        while (!buffer.IsEmpty)
        {
            int n = RandomAccess.Read(file.SafeFileHandle, buffer, offset);
            if (n == 0) throw new EndOfStreamException();
            offset += n;
            buffer = buffer[n..];
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (CacheError(ex)) { }
    }

    private static void WriteAtomic(string path, Action<FileStream> write, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            {
                write(output);
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally { TryDelete(temp); }
    }

    private void PublishIndex(string path, SourceStamp stamp, string encoding, CancellationToken token)
    {
        var id = Guid.NewGuid();
        try
        {
            WriteAtomic(path, output =>
            {
                var chunks = new List<Chunk>();
                using var buffer = new MemoryStream();
                // One buffered sequential pass, instead of a separate file operation per paragraph.
                Cache.Position = 0;
                byte[] text = new byte[16384];
                for (int first = 0; first < Count; first += ChunkSize)
                {
                    token.ThrowIfCancellationRequested();
                    var rows = new StoredBlock[Math.Min(ChunkSize, Count - first)];
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var e = entries[first + i];
                        if (e.Bytes > text.Length) text = new byte[e.Bytes];
                        var bytes = text.AsSpan(0, e.Bytes);
                        Cache.ReadExactly(bytes);
                        rows[i] = new(e.Line, e.Part, e.Character, FromSpool(first + i, bytes));
                    }
                    buffer.SetLength(0);
                    JsonSerializer.Serialize(buffer, rows, Pack);
                    if (buffer.Length > MaxChunkBytes) throw new InvalidDataException();
                    var raw = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
                    long start = output.Position;
                    using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, true)) deflate.Write(raw);
                    chunks.Add(new(start, checked((int)(output.Position - start)), raw.Length, SHA256.HashData(raw)));
                }
                var info = new DirectoryInfo(IndexVersion, id, stamp, EncodingName, encoding == "auto", Count, MainCount,
                    cover, RightToLeft, Warning, fontPaths, parts, linkedParts, anchors, Chapters, chunks);
                var data = JsonSerializer.SerializeToUtf8Bytes(info, Pack);
                if (data.Length > MaxDirectoryBytes) throw new InvalidDataException();
                output.Write(data);
                output.Write(SHA256.HashData(data));
                output.Write(BitConverter.GetBytes(data.Length));
                output.Write("NRI1"u8);
            }, token);
            generation = id;
            storage = path;
        }
        catch (Exception ex) when (CacheError(ex))
        {
            Warning ??= "독서 색인을 저장할 수 없어 이번에는 임시 파일로 읽습니다.";
        }
    }

    private bool TryReuse(string path, SourceStamp stamp, string encoding, ReadingPlace? saved, CancellationToken token)
    {
        if (!File.Exists(path)) return false;
        FileStream? file = null;
        try
        {
            file = OpenCache(path);
            var info = ReadDirectory(file);
            if (info.Source != stamp || (!stamp.Epub && !(encoding == "auto" && info.Automatic) &&
                !string.Equals(encoding, info.Encoding, StringComparison.OrdinalIgnoreCase))) return false;
            token.ThrowIfCancellationRequested();
            var reader = new ChunkReader(file, info);
            // Validate the landing area before handing the book to the UI.
            int landing = Math.Clamp(saved?.Position.Block ?? 0, 0, info.Count - 1);
            reader.Get(landing);
            if (landing > 0) reader.Get(landing - 1);
            if (landing + 1 < info.Count) reader.Get(landing + 1);
            if (stamp.Epub)
            {
                zip = new ZipArchive(source, ZipArchiveMode.Read, true);
                package = new EpubArchive(zip, token, inspectText: false);
            }
            index = reader;
            file = null;
            storage = path;
            generation = info.Generation;
            EncodingName = info.Encoding;
            mainCount = info.MainCount;
            RightToLeft = info.Rtl;
            Warning = info.Warning;
            cover = info.Cover;
            fontPaths.AddRange(info.Fonts);
            parts.AddRange(info.Parts);
            toc.AddRange(info.Chapters);
            foreach (var pair in info.Links) anchors.Add(pair.Key, pair.Value);
            foreach (var pair in info.Ends) linkedParts.Add(pair.Key, pair.Value);
            return true;
        }
        catch (Exception ex) when (CacheError(ex) && index == null)
        {
            zip?.Dispose();
            zip = null;
            package = null;
            source.Position = 0;
            return false;
        }
        finally { file?.Dispose(); }
    }

    private static FileStream OpenCache(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.RandomAccess);

    private static DirectoryInfo ReadDirectory(FileStream file)
    {
        Span<byte> footer = stackalloc byte[40];
        if (file.Length < footer.Length) throw new InvalidDataException();
        ReadExactly(file, footer, file.Length - footer.Length);
        int size = BitConverter.ToInt32(footer[32..36]);
        long start = file.Length - footer.Length - size;
        if (!footer[36..].SequenceEqual("NRI1"u8) || size is < 1 or > MaxDirectoryBytes || start < 1)
            throw new InvalidDataException();
        byte[] data = new byte[size];
        ReadExactly(file, data, start);
        if (!SHA256.HashData(data).AsSpan().SequenceEqual(footer[..32])) throw new InvalidDataException();
        var info = JsonSerializer.Deserialize<DirectoryInfo>(data, Pack);
        if (info == null || info.Version != IndexVersion || info.Count is < 1 or > 8_000_000 ||
            info.MainCount < 1 || info.MainCount > info.Count || info.Chunks?.Count != (info.Count + ChunkSize - 1) / ChunkSize ||
            info.Source == null || info.Chapters is not { Count: > 0 } || info.Parts == null || info.Links == null ||
            info.Ends == null || info.Fonts == null || info.Chapters.Any(c => c == null || c.Title == null ||
                c.Point.Block < 0 || c.Point.Block >= info.MainCount)) throw new InvalidDataException();
        long offset = 0;
        foreach (var chunk in info.Chunks)
        {
            if (chunk == null || chunk.Start != offset || chunk.Expanded is < 1 or > MaxChunkBytes ||
                chunk.Compressed is < 1 or > MaxChunkBytes + 65536 || chunk.Digest?.Length != 32) throw new InvalidDataException();
            offset += chunk.Compressed;
        }
        if (offset != start) throw new InvalidDataException();
        return info;
    }

    // The foreground, prefetcher and layout worker can be far apart in the same book.
    private sealed class ChunkReader(FileStream file, DirectoryInfo info) : IDisposable
    {
        internal DirectoryInfo Info => info;
        private readonly Dictionary<int, StoredBlock[]> loaded = [];
        private readonly Queue<int> order = new();

        internal StoredBlock Get(int number)
        {
            if ((uint)number >= info.Count) throw new ArgumentOutOfRangeException(nameof(number));
            int part = number / ChunkSize;
            lock (loaded)
            {
                if (!loaded.TryGetValue(part, out var rows))
                {
                    try { rows = Load(part); }
                    catch (Exception ex) when (CacheError(ex))
                    {
                        Invalidate();
                        throw new InvalidDataException("독서 색인이 손상되었습니다. 책을 다시 열면 색인을 재생성합니다.", ex);
                    }
                    if (order.Count >= 6) loaded.Remove(order.Dequeue());
                    loaded.Add(part, rows);
                    order.Enqueue(part);
                }
                return rows[number % ChunkSize];
            }
        }

        private StoredBlock[] Load(int part)
        {
            var chunk = info.Chunks[part];
            var compressed = new byte[chunk.Compressed];
            ReadExactly(file, compressed, chunk.Start);
            using var input = new DeflateStream(new MemoryStream(compressed), CompressionMode.Decompress);
            var raw = new byte[chunk.Expanded];
            input.ReadExactly(raw);
            if (!SHA256.HashData(raw).AsSpan().SequenceEqual(chunk.Digest)) throw new InvalidDataException();
            var rows = JsonSerializer.Deserialize<StoredBlock[]>(raw, Pack);
            if (rows == null || rows.Length != Math.Min(ChunkSize, info.Count - part * ChunkSize) ||
                rows.Any(x => x?.Block?.Text == null || x.Block.Runs == null || x.Part < -1 || x.Part >= info.Parts.Count))
                throw new InvalidDataException();
            return rows;
        }

        internal void Invalidate()
        {
            // A newer reader may already have replaced this generation.
            try
            {
                using var current = OpenCache(file.Name);
                if (ReadDirectory(current).Generation != info.Generation) return;
                TryDelete(file.Name + ".pages");
                TryDelete(file.Name);
            }
            catch (Exception ex) when (CacheError(ex)) { }
        }
        public void Dispose() => file.Dispose();
    }
}

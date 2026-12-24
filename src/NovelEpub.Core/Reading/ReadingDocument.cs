using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;
using NovelEpub.Core.Parsing;

namespace NovelEpub.Core.Reading;

public readonly record struct TextPoint(int Block, int Offset = 0) : IComparable<TextPoint>
{
    public int CompareTo(TextPoint other) => Block != other.Block ? Block.CompareTo(other.Block) : Offset.CompareTo(other.Offset);
}
public sealed record ChapterLink(string Title, TextPoint Point);
public sealed record TextRun(int Start, int Length, bool Bold = false, bool Italic = false, string? Link = null,
    string? Ruby = null, float Scale = 1, string? Family = null, bool Underline = false);
public sealed record BlockStyle(string? Align = null, float Margin = 0, float Indent = 0, float? Width = null);
public sealed record ReadingBlock(string Text, bool Heading, bool Continued, string? Image, TextRun[] Runs, BlockStyle? Style);
public sealed record ReadingPlace(TextPoint Position, long Line, string? Part, int Spine, string? Encoding,
    bool Cover = false, int Paragraph = 0, int Character = 0);

public sealed class EncodingChoiceRequired(string message) : IOException(message);

public sealed class ReadingFileChangedException() : IOException("등록한 뒤 파일이 바뀌었습니다. 무결성 검사 후 새 버전을 연결하세요.");

// Initial parsing uses a temporary UTF-8 spool. Reopening a library book uses only
// its directory of compressed chunks and the chunks needed for the current view.
public sealed partial class ReadingDocument : IDisposable
{
    private readonly record struct Entry(long Offset, int Bytes, int Line, int Part, int Character, bool Heading, bool Continued);
    private readonly List<Entry> entries = [];
    private readonly Dictionary<int, (string? Image, TextRun[] Runs, BlockStyle? Style)> features = [];
    private readonly Dictionary<string, TextPoint> anchors = new(StringComparer.Ordinal);
    private readonly List<string> parts = [];
    private readonly List<ChapterLink> headings = [];
    private readonly List<ChapterLink> toc = [];
    private FileStream? spool;
    private FileStream Cache => spool ??= new(Path.Combine(Path.GetTempPath(), $"novel-read-{Guid.NewGuid():N}.tmp"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
    private readonly FileStream source;
    private readonly Microsoft.Win32.SafeHandles.SafeFileHandle sourceHandle;
    private ZipArchive? zip;
    private EpubArchive? package;
    private long length;
    private int part = -1;
    private int line;
    private string? cover;
    public int Count => index?.Info.Count ?? entries.Count;
    public bool HasCover => cover != null;
    public bool RightToLeft { get; private set; }
    public bool IsEpub => package != null;
    public string? EncodingName { get; private set; }
    public string? Warning { get; private set; }
    public IReadOnlyList<ChapterLink> Chapters => toc.Count != 0 ? toc : headings;
    public bool TryResolve(string link, out TextPoint target) => anchors.TryGetValue(link, out target) && target.Block < Count;

    private ReadingDocument(FileStream stream)
    {
        source = stream;
        sourceHandle = stream.SafeFileHandle;
    }

    public static ReadingDocument Open(string path, string? expectedHash = null, string encoding = "auto",
        ConversionOptions? options = null, ChapterOverrides? decisions = null, CancellationToken token = default)
    {
        try { return OpenIndexed(path, expectedHash, encoding, options, decisions, null, null, token); }
        catch (ReadingFileChangedException ex) { throw new InvalidDataException(ex.Message, ex); }
    }

    internal static ReadingDocument OpenIndexed(string path, string? expectedHash, string encoding,
        ConversionOptions? options, ChapterOverrides? decisions, string? indexPath, ReadingPlace? saved,
        CancellationToken token, Func<string, CancellationToken, bool>? checkFileHash = null)
    {
        token.ThrowIfCancellationRequested();
        var stream = TextSource.Open(path);
        ReadingDocument? doc = null;
        try
        {
            doc = new(stream) { checkFileHash = checkFileHash };
            bool epub = Path.GetExtension(path).Equals(".epub", StringComparison.OrdinalIgnoreCase);
            var stamp = new SourceStamp(stream.Length, File.GetLastWriteTimeUtc(path).Ticks,
                expectedHash ?? "", epub, ParsingKey(epub, options, decisions));
            if (indexPath != null && doc.TryReuse(indexPath, stamp, encoding, saved, token)) return doc;
            if (expectedHash != null && !doc.Matches(expectedHash, token))
                throw new ReadingFileChangedException();
            token.ThrowIfCancellationRequested();
            if (epub)
                doc.LoadEpub(token);
            else
                doc.LoadText(encoding, options, decisions, token);
            if (doc.Count == 0) throw new InvalidDataException("읽을 수 있는 본문이 없습니다.");
            doc.Cache.Flush();
            if (epub) doc.InferMissingChapters(token);
            if (doc.Chapters.Count == 0) doc.headings.Add(new("본문", new(0)));
            if (indexPath != null) doc.PublishIndex(indexPath, stamp, encoding, token);
            if (!epub) stream.Dispose();
            return doc;
        }
        catch { doc?.Dispose(); stream.Dispose(); throw; }
    }

    private void LoadText(string encoding, ConversionOptions? options, ChapterOverrides? decisions, CancellationToken token)
    {
        var detect = EncodingDetector.Detect(source, encoding, token);
        if (detect.Encoding == null || detect.Result.Confidence == EncodingConfidence.LegacyGuess)
            throw new EncodingChoiceRequired(detect.Result.Message ?? "원본 TXT의 인코딩을 선택하세요.");
        EncodingName = detect.Result.EncodingName;
        var detector = new ChapterDetector((options ?? new()) with
        { Chapters = options?.Chapters == ChapterMode.Regex ? ChapterMode.Regex : ChapterMode.Auto });
        var lines = TextSource.ReadLines(source, detect, token, null);
        foreach (var (text, number, heading, _) in detector.Scan(lines, token, _ => { }, decisions))
        {
            line = checked((int)number);
            Append(text, heading);
        }
    }

    private void Append(string text, bool heading = false, bool continuation = false, string? image = null,
        List<TextRun>? runs = null, BlockStyle? style = null)
    {
        if (heading && headings.Count < 50000 && !string.IsNullOrWhiteSpace(text))
            headings.Add(new(text[..Math.Min(text.Length, 160)].Trim(), new(Count)));
        int start = 0;
        do
        {
            int end = Math.Min(start + 4096, text.Length);
            if (end < text.Length)
            {
                int boundary = text.LastIndexOf(' ', end - 1, 256);
                if (boundary >= 0) end = boundary + 1;
                else
                {
                    int i = start;
                    while (i < end)
                    {
                        int next = i + StringInfo.GetNextTextElementLength(text.AsSpan(i));
                        if (next > end) { end = i == start ? next : i; break; }
                        i = next;
                    }
                }
            }
            if (entries.Count >= 8_000_000 || length > 4L * 1024 * 1024 * 1024)
                throw new InvalidDataException("독서 색인의 안전 한도를 초과했습니다.");
            if (image != null || runs?.Count > 0 || style != null)
            {
                var spans = runs?.Where(r => r.Start < end && r.Start + r.Length > start)
                    .Select(r => r with
                    {
                        Start = Math.Max(0, r.Start - start),
                        Length = Math.Min(end, r.Start + r.Length) - Math.Max(start, r.Start)
                    }).ToArray();
                features[Count] = (image, spans ?? [], style);
            }
            byte[] bytes = Encoding.UTF8.GetBytes(text[start..end]);
            entries.Add(new(length, bytes.Length, line, part, start, heading, start > 0 || continuation));
            Cache.Write(bytes);
            length += bytes.Length;
            start = end;
        } while (start < text.Length);
    }

    public ReadingBlock Read(int index)
    {
        if (this.index != null) return this.index.Get(index).Block;
        var e = entries[index];
        byte[] data = new byte[e.Bytes];
        for (int n = 0; n < data.Length;)
        {
            int read = RandomAccess.Read(Cache.SafeFileHandle, data.AsSpan(n), e.Offset + n);
            if (read == 0) throw new EndOfStreamException();
            n += read;
        }
        return FromSpool(index, data);
    }

    private ReadingBlock FromSpool(int index, ReadOnlySpan<byte> data)
    {
        var e = entries[index];
        var f = features.GetValueOrDefault(index);
        return new(Encoding.UTF8.GetString(data), e.Heading, e.Continued, f.Image, f.Runs ?? [], f.Style);
    }

    public ReadingPlace Locate(TextPoint p, bool isCover = false)
    {
        var e = EntryAt(p.Block);
        return new(p, e.Line, e.Part < 0 ? null : parts[e.Part], e.Part, EncodingName, isCover, e.Line, e.Character + p.Offset);
    }

    public TextPoint Restore(ReadingPlace place)
    {
        if (place.Encoding != EncodingName) return default;
        int index = place.Position.Block;
        if (index < 0 || index >= Count || EntryAt(index).Line != place.Line || EntryAt(index).Part != place.Spine)
        {
            index = -1;
            // Text lines and EPUB paragraphs are ordered within each spine item.
            int lo = 0, hi = Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                var e = EntryAt(mid);
                if (e.Part < place.Spine || e.Part == place.Spine && e.Line < place.Line) lo = mid + 1;
                else hi = mid;
            }
            if (lo < Count && EntryAt(lo).Part == place.Spine && EntryAt(lo).Line == place.Line) index = lo;
        }
        if (index < 0 || place.Spine >= 0 && (place.Spine >= parts.Count || parts[place.Spine] != place.Part)) return default;
        var value = Read(index).Text;
        int offset = Math.Clamp(place.Character - EntryAt(index).Character, 0, value.Length);
        if (offset > 0 && offset < value.Length)
        {
            var starts = StringInfo.ParseCombiningCharacters(value);
            int found = Array.BinarySearch(starts, offset);
            if (found < 0) offset = starts[Math.Max(0, ~found - 1)];
        }
        return new(index, offset);
    }

    public void Dispose()
    {
        lock (resourceLock)
        {
            zip?.Dispose();
            source.Dispose();
            spool?.Dispose();
            index?.Dispose();
        }
    }
}

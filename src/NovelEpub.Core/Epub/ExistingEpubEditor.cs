using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Epub;

public sealed record EpubEditJob(string InputPath, string OutputDirectory, BlankLineMode BlankLines = BlankLineMode.Preserve,
    ConversionOptions? Style = null);

public sealed record EpubEditResult(ConversionStatus Status, string? OutputPath, string? Error,
    int UpdatedDocuments, int RemovedBlankParagraphs, IReadOnlyList<string> Warnings);

public sealed class ExistingEpubEditor
{
    private const string StylesheetId = "novel-epub-style";
    private const string Marker = "/* NovelEPUB revision stylesheet */";
    private static readonly XNamespace Html = EpubFormat.Xhtml;
    private static readonly XNamespace Opf = EpubFormat.Opf;

    public Task<EpubEditResult> EditAsync(EpubEditJob job, IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Task.Run(() => Edit(job, progress, cancellationToken));
    }

    private static EpubEditResult Edit(EpubEditJob job, IProgress<int>? progress, CancellationToken token)
    {
        string? temp = null;
        var warnings = new List<string>();
        try
        {
            token.ThrowIfCancellationRequested();
            if (!Enum.IsDefined(job.BlankLines) || (job.BlankLines == BlankLineMode.Preserve && job.Style is null))
                throw new ArgumentException("스타일이나 빈 줄 정리 중 하나를 선택하세요.");
            if (job.Style is not null)
                EpubConverter.ValidateOptions(job.Style);
            string inputPath = Path.GetFullPath(job.InputPath);
            string directory = Path.GetFullPath(job.OutputDirectory);
            if (!Path.GetExtension(inputPath).Equals(".epub", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("정리할 EPUB 파일을 선택하세요.");

            using var input = File.Open(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            PackageValidator.CheckMimetypeHeader(input);
            input.Position = 0;
            using var original = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
            var book = new EpubArchive(original, token);
            book.CheckReferences(token);
            if (book.Editable.Count == 0)
                throw new InvalidDataException("정리할 수 있는 가변 레이아웃 본문 XHTML이 없습니다.");
            if (job.BlankLines != BlankLineMode.Preserve && book.Editable.Overlaps(book.CfiTargets))
                warnings.Add("EPUB CFI로 연결된 문서의 빈 문단은 위치 참조를 보존하기 위해 유지했습니다.");

            string? stylePath = job.Style is null ? null : PrepareStyle(book);
            if (book.IsVersion3)
                UpdateTimestamp(book.Metadata);

            int changed = 0, removed = 0;
            Directory.CreateDirectory(directory);
            string pending = Path.Combine(directory, $".novel-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                temp = pending;
                using (var copy = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    copy.Comment = original.Comment;
                    WriteMimetype(copy, book.Entry("mimetype"));
                    int previous = -1, count = 0;
                    foreach (var entry in original.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        string name = entry.FullName;
                        if (name != "mimetype" && name != stylePath)
                        {
                            using var target = CloneEntry(copy, entry).Open();
                            if (name == book.PackagePath)
                            {
                                WriteXml(book.Package, target);
                            }
                            else if (book.Editable.Contains(name))
                            {
                                var doc = book.ReadXml(name);
                                bool linked = stylePath is not null && EnsureStyle(doc, name, stylePath);
                                int removedHere = 0;
                                bool normalized = job.BlankLines != BlankLineMode.Preserve && !book.CfiTargets.Contains(name) &&
                                    NormalizeBlanks(doc, job.BlankLines, token, out removedHere);
                                if (linked || normalized)
                                {
                                    removed += removedHere;
                                    changed++;
                                    WriteXml(doc, target);
                                }
                                else
                                {
                                    Copy(entry, target, token);
                                }
                            }
                            else
                            {
                                Copy(entry, target, token);
                            }
                        }

                        int step = ++count * 88 / original.Entries.Count;
                        if (step != previous)
                        {
                            progress?.Report(step);
                            previous = step;
                        }
                    }
                    if (stylePath is not null)
                    {
                        using var css = copy.CreateEntry(stylePath, CompressionLevel.Optimal).Open();
                        CssBuilder.Write(css, job.Style!, Marker);
                    }
                }

                PackageValidator.CheckMimetypeHeader(stream);
                stream.Position = 0;
                using var verified = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                var result = new EpubArchive(verified, token);
                result.CheckReferences(token);
                if (!book.Entries.Keys.All(result.Entries.ContainsKey))
                    throw new InvalidDataException("정리한 EPUB에서 기존 리소스가 누락됐습니다.");
            }

            string outputName = Path.GetFileNameWithoutExtension(inputPath) + " - 정리.txt";
            string output = OutputFile.Commit(pending, directory, outputName, overwrite: false, token);
            temp = null;
            progress?.Report(100);
            return new(ConversionStatus.Succeeded, output, null, changed, removed, warnings.AsReadOnly());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(ConversionStatus.Cancelled, null, "EPUB 정리를 취소했습니다.", 0, 0, warnings.AsReadOnly());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                                    ArgumentException or XmlException or NotSupportedException)
        {
            return new(ConversionStatus.Failed, null, ex.Message, 0, 0, warnings.AsReadOnly());
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add($"정리 작업의 임시 파일을 지우지 못했습니다. ({temp}) {ex.Message}");
                }
            }
        }
    }

    private static string PrepareStyle(EpubArchive book)
    {
        var knownIds = book.Package.Descendants().Attributes("id").Select(id => id.Value).ToHashSet(StringComparer.Ordinal);
        var paths = book.Entries.Keys.Select(path => path.TrimEnd('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string prefix = book.PackagePath[..(book.PackagePath.LastIndexOf('/') + 1)];
        for (int index = 1; ; index++)
        {
            string id = index == 1 ? StylesheetId : FormattableString.Invariant($"{StylesheetId}-{index}");
            string href = id + ".css";
            string path = prefix + href;
            var existing = book.Manifest.Elements(Opf + "item").SingleOrDefault(element => (string?)element.Attribute("id") == id);
            if (existing is not null && (string?)existing.Attribute("href") == href &&
                (string?)existing.Attribute("media-type") == EpubFormat.CssMediaType &&
                book.Entries.TryGetValue(path, out var prior) && HasMarker(prior))
                return path;
            if (knownIds.Contains(id) || paths.Contains(path))
                continue;
            book.Manifest.Add(new XElement(Opf + "item", new XAttribute("id", id),
                new XAttribute("href", href), new XAttribute("media-type", EpubFormat.CssMediaType)));
            return path;
        }
    }

    private static bool HasMarker(ZipArchiveEntry entry)
    {
        using var source = entry.Open();
        Span<byte> data = stackalloc byte[Marker.Length];
        return source.ReadAtLeast(data, data.Length, false) == data.Length && EpubFormat.Utf8.GetString(data) == Marker;
    }

    private static bool EnsureStyle(XDocument doc, string from, string path)
    {
        var head = doc.Root!.Element(Html + "head")!;
        if (head.Elements(Html + "link").Any(link => EpubArchive.Tokens(link, "rel").Contains("stylesheet") &&
                ArchiveLocation.Resolve(from, (string?)link.Attribute("href") ?? "") is { } target && target.Path == path))
            return false;
        head.Add(new XElement(Html + "link", new XAttribute("rel", "stylesheet"),
            new XAttribute("type", EpubFormat.CssMediaType), new XAttribute("href", ArchiveLocation.RelativeTo(from, path))));
        return true;
    }

    private static bool NormalizeBlanks(XDocument doc, BlankLineMode mode, CancellationToken token, out int removed)
    {
        removed = 0;
        bool changed = false;
        var body = doc.Root!.Element(Html + "body")!;
        var parents = body.DescendantsAndSelf().Where(element =>
            element.Name.Namespace == Html && element.Name.LocalName is "body" or "div" or "main" or "section" or "article" &&
            !element.Ancestors().Any(ancestor => ancestor.Name.Namespace == Html &&
                ancestor.Name.LocalName is "pre" or "table" or "figure" or "nav" or "svg" or "form"));
        foreach (var parent in parents)
        {
            bool lastBlank = false;
            foreach (var node in parent.Nodes().ToArray())
            {
                token.ThrowIfCancellationRequested();
                if (node is XText text && string.IsNullOrWhiteSpace(text.Value))
                    continue;
                if (node is not XElement p || p.Name != Html + "p" || !IsPlainBlank(p))
                {
                    lastBlank = false;
                    continue;
                }

                if (mode == BlankLineMode.Remove || lastBlank)
                {
                    p.Remove();
                    removed++;
                    changed = true;
                }
                else if ((string?)p.Attribute("class") != "blank-line" || p.FirstNode is not XText { Value: "\u00A0" } || p.LastNode != p.FirstNode)
                {
                    p.SetAttributeValue("class", "blank-line");
                    p.ReplaceNodes("\u00A0");
                    changed = true;
                }
                lastBlank = true;
            }
        }
        return changed;
    }

    private static bool IsPlainBlank(XElement p) =>
        p.Attributes().All(attribute => attribute.Name == "class" && attribute.Value.Trim() == "blank-line") &&
        p.Nodes().All(node => node switch
        {
            XText text => string.IsNullOrWhiteSpace(text.Value),
            XElement child => child.Name == Html + "br" && !child.HasAttributes && child.FirstNode is null,
            _ => false
        });

    private static void UpdateTimestamp(XElement metadata)
    {
        string time = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var modified = metadata.Elements(Opf + "meta").FirstOrDefault(element => (string?)element.Attribute("property") == "dcterms:modified");
        if (modified is null)
            metadata.Add(new XElement(Opf + "meta", new XAttribute("property", "dcterms:modified"), time));
        else
            modified.Value = time;
    }

    private static void WriteMimetype(ZipArchive target, ZipArchiveEntry source)
    {
        using var entry = CloneEntry(target, source, CompressionLevel.NoCompression).Open();
        entry.Write(EpubFormat.Mimetype);
    }

    private static ZipArchiveEntry CloneEntry(ZipArchive target, ZipArchiveEntry source, CompressionLevel level = CompressionLevel.Optimal)
    {
        var copy = target.CreateEntry(source.FullName, level);
        copy.LastWriteTime = source.LastWriteTime;
        copy.ExternalAttributes = source.ExternalAttributes;
        copy.Comment = source.Comment;
        return copy;
    }

    private static void WriteXml(XDocument doc, Stream output)
    {
        using var writer = EpubFormat.WriteDocument(output);
        doc.Save(writer);
    }

    private static void Copy(ZipArchiveEntry entry, Stream output, CancellationToken token)
    {
        using var source = entry.Open();
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long copied = 0;
            int count;
            while ((count = source.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                copied += count;
                if (copied > entry.Length)
                    throw new InvalidDataException($"ZIP 항목의 크기가 메타데이터와 다릅니다. ({entry.FullName})");
                output.Write(buffer.AsSpan(0, count));
            }
            if (copied != entry.Length)
                throw new InvalidDataException($"ZIP 항목의 크기가 메타데이터와 다릅니다. ({entry.FullName})");
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

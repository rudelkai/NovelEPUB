using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Parsing;

namespace NovelEpub.Core.Reading;

public sealed partial class ReadingDocument
{
    private readonly XhtmlInput xhtml = new();
    private readonly Dictionary<string, string> cachedStyles = new(StringComparer.Ordinal);
    private int styleBytes;
    private readonly List<string> fontPaths = [];
    private readonly object resourceLock = new();
    private int mainCount;
    public IReadOnlyList<byte[]> LoadEmbeddedFonts()
    {
        lock (resourceLock)
        {
            List<byte[]> result = [];
            int budget = 24 * 1024 * 1024;
            foreach (var path in fontPaths.Take(10))
            {
                var entry = package!.Entry(path);
                if (entry.Length < 12 || entry.Length > budget) continue;
                byte[] data = new byte[(int)entry.Length];
                using var input = entry.Open();
                input.ReadExactly(data);
                budget -= data.Length;
                if (data.AsSpan(0, 4).SequenceEqual("OTTO"u8) || data.AsSpan(0, 4).SequenceEqual("ttcf"u8) ||
                    data.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 1, 0, 0 })) result.Add(data);
            }
            return result;
        }
    }
    public int MainCount => IsEpub ? mainCount : Count;
    private readonly Dictionary<string, int> linkedParts = new();
    private static string? Address(string path, string? href) => href != null && ArchiveLocation.Resolve(path, href) is { } r
        ? r.Path + (r.Fragment.Length > 0 ? "#" + r.Fragment : "") : null;

    private void LoadEpub(CancellationToken token)
    {
        zip = new ZipArchive(source, ZipArchiveMode.Read, true);
        package = new EpubArchive(zip, token, inspectText: false);
        var opf = EpubArchive.Opf;
        var spine = package.Package.Root!.Element(opf + "spine")!;
        RightToLeft = (string?)spine.Attribute("page-progression-direction") == "rtl";
        if (package.Metadata.Elements().Any(x => x.Value.Trim() == "pre-paginated" ||
            ((string?)x.Attribute("name") == "fixed-layout" && (string?)x.Attribute("content") == "true")) ||
            spine.Elements().Any(x => EpubArchive.Tokens(x, "properties").Contains("rendition:layout-pre-paginated")))
            throw new InvalidDataException("고정 레이아웃 EPUB입니다. 외부 앱으로 열어 주세요.");
        cover = package.FindCover()?.Entry.FullName;
        var items = package.Manifest.Elements(opf + "item").ToDictionary(x => (string)x.Attribute("id")!);
        foreach (var resource in items.Values)
        {
            var url = Address(package.PackagePath, (string?)resource.Attribute("href"));
            if (url != null && Path.GetExtension(url).ToLowerInvariant() is ".otf" or ".ttc" or ".ttf")
                fontPaths.Add(url);
        }
        var auxiliary = new List<string>();
        foreach (var item in spine.Elements(opf + "itemref"))
            if ((string?)item.Attribute("linear") == "no" &&
                items.TryGetValue((string)item.Attribute("idref")!, out var entry) &&
                (string?)entry.Attribute("media-type") == "application/xhtml+xml" &&
                !EpubArchive.Tokens(entry, "properties").Contains("nav") &&
                Address(package.PackagePath, (string?)entry.Attribute("href")) is { } path)
                auxiliary.Add(path);

        long remaining = 4L * 1024 * 1024 * 1024;
        foreach (string path in package.ReadingOrder)
            LoadPart(path);
        mainCount = Count;
        if (mainCount == 0) throw new InvalidDataException("이 EPUB에서 가변 레이아웃 본문을 찾을 수 없습니다.");
        foreach (string path in auxiliary.Distinct().Where(x => !anchors.ContainsKey(x)))
        {
            int start = Count;
            LoadPart(path);
            if (Count > start) linkedParts[path] = Count;
        }
        headings.RemoveAll(h => h.Point.Block >= mainCount);
        foreach (var item in items.Values.OrderByDescending(e => EpubArchive.Tokens(e, "properties").Contains("nav")))
        {
            bool nav = EpubArchive.Tokens(item, "properties").Contains("nav");
            if (!nav && (string?)item.Attribute("media-type") != "application/x-dtbncx+xml") continue;
            if (Address(package.PackagePath, (string?)item.Attribute("href")) is not { } path) continue;
            try { ReadToc(path, nav, token); }
            catch (Exception ex) when (ex is XmlException or InvalidDataException)
            { Warning = "목차 일부를 읽지 못해 사용할 수 있는 항목만 표시합니다."; }
            if (toc.Count > 0) break;
        }

        void LoadPart(string path)
        {
            var entry = package.Entry(path);
            if ((remaining -= entry.Length) < 0) throw new InvalidDataException("읽기 순서의 본문이 4 GiB를 초과합니다.");
            part = parts.Count;
            parts.Add(path);
            line = 0;
            anchors.TryAdd(path, new(Count));
            ParsePart(path, entry, token);
        }
    }

    private void InferMissingChapters(CancellationToken token)
    {
        // Keep the publisher's navigation and markup. Only fill an empty or placeholder TOC.
        if (headings.Count > 0 || (toc.Count != 0 && toc is not [{ Title: "본문" }])) return;
        var detector = new ChapterDetector(new());
        var inferred = new List<ChapterLink>();
        foreach (var (text, number, heading, _) in detector.Scan(Paragraphs(), token, _ => { }))
        {
            if (heading) inferred.Add(new(text.Trim(), new((int)number - 1)));
            if (inferred.Count >= 50000) break;
        }
        if (inferred.Count < 2) return;
        toc.Clear();
        toc.AddRange(inferred);

        // Sequential read of the temporary text cache, never reopen or modify the EPUB.
        IEnumerable<(string Text, long Number)> Paragraphs()
        {
            Cache.Position = 0;
            byte[] buffer = new byte[16384];
            for (int i = 0; i < mainCount; i++)
            {
                token.ThrowIfCancellationRequested();
                var e = entries[i];
                if (e.Bytes > buffer.Length) buffer = new byte[e.Bytes];
                Cache.ReadExactly(buffer.AsSpan(0, e.Bytes));
                if (e.Bytes > 300 || e.Continued || (i + 1 < mainCount && entries[i + 1].Continued) ||
                    features.TryGetValue(i, out var f) && f.Image != null)
                {
                    // Skipped paragraphs and images still separate two otherwise identical headings.
                    yield return ("\uFFFC", i + 1);
                    continue;
                }
                yield return (Encoding.UTF8.GetString(buffer, 0, e.Bytes), i + 1);
            }
        }
    }

    private void ReadToc(string path, bool nav, CancellationToken token)
    {
        if (package!.Entry(path).Length > 8 * 1024 * 1024) return;
        using var reader = xhtml.Open(package.Entry(path), false, token);
        var doc = XDocument.Load(reader);
        var root = nav ? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "nav" &&
            EpubArchive.Tokens(e, EpubArchive.Epub + "type").Contains("toc")) : doc.Root;
        if (root == null) return;
        foreach (var el in root.Descendants().Where(x => x.Name.LocalName == (nav ? "a" : "navPoint")))
        {
            token.ThrowIfCancellationRequested();
            string? href = nav ? (string?)el.Attribute("href") :
                (string?)el.Elements().FirstOrDefault(x => x.Name.LocalName == "content")?.Attribute("src");
            string? label = nav ? el.Value : el.Elements().FirstOrDefault(x => x.Name.LocalName == "navLabel")?.Value;
            if (label?.Trim() is { Length: > 0 } title && Address(path, href) is { } address &&
                TryResolve(address, out var target) && target.Block < MainCount)
                toc.Add(new(title[..Math.Min(title.Length, 256)], target));
            if (toc.Count >= 50000) break;
        }
    }

    public int SectionEnd(int block) => block < MainCount ? MainCount : linkedParts.GetValueOrDefault(parts[EntryAt(block).Part], Count);

    public byte[]? ImageBytes(string? path = null)
    {
        path ??= cover;
        if (path == null || package == null || !package.Entries.TryGetValue(path, out var item) ||
            item.Length is < 8 or > CoverImage.Limit) return null;
        var bytes = new byte[(int)item.Length];
        lock (resourceLock)
        {
            using var input = item.Open();
            input.ReadExactly(bytes);
        }
        return CoverImage.Parse(bytes, bytes[0] == 137 ? ".png" : ".jpg", false).Bytes;
    }

    private void ParsePart(string path, ZipArchiveEntry item, CancellationToken token)
    {
        bool generated = path.StartsWith("EPUB/Text/part-", StringComparison.Ordinal);
        using var xml = xhtml.Open(item, generated, token);
        var text = new StringBuilder();
        var runs = new List<TextRun>();
        var stack = new Stack<(int Depth, TextRun Format)>();
        var css = new ReaderCss();
        bool heading = false, continued = false, space = false, blank = false, sawBody = false;
        int skip = -1, body = -1, paragraph = -1, pre = -1;
        var buffer = new char[4096];
        BlockStyle? style = null;
        void Emit(bool force = false, bool more = false)
        {
            if (text.Length > 0 || force)
            {
                line++;
                Append(blank ? "" : text.ToString(), heading, continued, runs: runs, style: style);
            }
            text.Clear(); runs.Clear(); space = false; continued = more;
            if (!more) { heading = false; blank = false; style = null; }
        }
        while (xml.Read())
        {
            token.ThrowIfCancellationRequested();
            string name = xml.LocalName;
            if (xml.Depth > 128) throw new InvalidDataException("EPUB 본문의 중첩 깊이가 너무 큽니다.");
            if (skip >= 0)
            {
                if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == skip) skip = -1;
                continue;
            }
            if (xml.NodeType == XmlNodeType.Element && name == "body") { body = xml.Depth; sawBody = true; }
            if (body < 0 && xml.NodeType == XmlNodeType.Element)
            {
                if (name == "link" && xml.GetAttribute("rel") == "stylesheet")
                {
                    var key = Address(path, xml.GetAttribute("href"));
                    if (key != null && !cachedStyles.ContainsKey(key) && package!.Entries.TryGetValue(key, out var sheet) &&
                        sheet.Length <= 2 * 1024 * 1024 - styleBytes)
                    {
                        using var stream = sheet.Open();
                        using var reader = new StreamReader(stream, Encoding.UTF8);
                        cachedStyles[key] = reader.ReadToEnd();
                        styleBytes += (int)sheet.Length;
                    }
                    if (key != null && cachedStyles.TryGetValue(key, out var sheetText)) css.Include(key, sheetText);
                }
                if (name == "style" && !xml.IsEmptyElement)
                {
                    using var sub = xml.ReadSubtree();
                    sub.Read();
                    var content = new StringBuilder();
                    while (sub.Read())
                    {
                        if (sub.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA)) continue;
                        int length;
                        while ((length = sub.ReadValueChunk(buffer, 0, buffer.Length)) > 0)
                        {
                            if (content.Length + length > 256 * 1024) throw new InvalidDataException("본문 내 스타일이 너무 큽니다.");
                            content.Append(buffer, 0, length);
                        }
                    }
                    css.Add(content.ToString());
                }
            }
            if (body < 0) continue;
            bool block = name is "p" or "div" or "section" or "article" or "blockquote" or "li" or "pre" or "tr" or "figure"
                or "figcaption" or "aside" or "dt" or "dd" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
            if (xml.NodeType == XmlNodeType.Element)
            {
                var classes = (xml.GetAttribute("class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var fields = css.Match(name, classes, xml.GetAttribute("id"), xml.GetAttribute("style"));
                if (name is "math" or "video" or "audio" or "script" or "table" ||
                    fields.GetValueOrDefault("writing-mode")?.StartsWith("vertical", StringComparison.OrdinalIgnoreCase) == true)
                    Warning ??= "일부 서식과 미디어는 단순화됩니다. 원래 배치는 본문 우클릭 → 외부 앱으로 열기에서 확인하세요.";
                if (fields.GetValueOrDefault("display") == "none" || fields.GetValueOrDefault("visibility") == "hidden" ||
                    name is "script" or "style" or "nav" or "template" or "rp" || xml.GetAttribute("hidden") != null ||
                    xml.GetAttribute("aria-hidden") == "true" ||
                    (xml.GetAttribute("type", EpubArchive.Epub.NamespaceName) ?? "").Split(' ').Any(t => t is "cover" or "toc" or "landmarks" or "page-list"))
                {
                    if (!xml.IsEmptyElement) skip = xml.Depth;
                    continue;
                }
                if (block) Emit();
                if ((xml.GetAttribute("id") ?? xml.GetAttribute("name")) is { Length: > 0 } id && anchors.Count < 250000)
                    anchors.TryAdd(path + "#" + id, new(Count, text.Length));
                if (name == "br") { Emit(true); paragraph = -1; continue; }
                if (name is "img" or "image")
                {
                    var src = xml.GetAttribute("src") ?? xml.GetAttribute("href") ?? xml.GetAttribute("href", "http://www.w3.org/1999/xlink");
                    if (Address(path, src) is { } resource && package!.Entries.ContainsKey(resource))
                    {
                        Emit(); line++;
                        Append(xml.GetAttribute("alt") ?? "삽화", image: resource, style: ReaderCss.Paragraph(fields, null));
                        paragraph = -1;
                    }
                    continue;
                }
                if (name == "rt")
                {
                    if (!xml.IsEmptyElement && text.Length > 0)
                    {
                        using var sub = xml.ReadSubtree();
                        sub.Read();
                        string ruby = sub.ReadString();
                        if (ruby.Length > 128) continue;
                        int start = stack.Count > 0 ? stack.Peek().Format.Start : 0;
                        if (start < text.Length && ruby.Length is > 0 and < 128) runs.Add(new(start, text.Length - start, Ruby: ruby));
                    }
                    continue;
                }
                if (block)
                {
                    style = ReaderCss.Paragraph(fields, xml.GetAttribute("align"));
                    if (name == "blockquote" && style == null) style = new(Margin: 1.5f);
                    heading = name is "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
                    continued = classes.Contains("continuation");
                    blank = classes.Contains("blank-line");
                    if (name == "p") paragraph = xml.Depth;
                    if (name == "pre" || generated && (name == "p" || heading)) pre = xml.Depth;
                }
                var parent = stack.Count > 0 ? stack.Peek().Format : new TextRun(0, 0);
                var format = parent with
                {
                    Start = text.Length,
                    Bold = parent.Bold || name is "strong" or "b",
                    Italic = parent.Italic || name is "i" or "em",
                    Underline = parent.Underline || name == "u",
                    Link = name == "a" ? Address(path, xml.GetAttribute("href")) : parent.Link
                };
                format = ReaderCss.Inline(format, fields);
                if (!xml.IsEmptyElement) { stack.Push((xml.Depth, format)); continue; }
            }
            if (xml.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace or XmlNodeType.CDATA)
            {
                int n;
                while ((n = xml.ReadValueChunk(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (text.Length >= 32768 && !char.IsHighSurrogate(text[^1])) { Emit(more: true); paragraph = -1; }
                    int start = text.Length;
                    for (int j = 0; j < n; j++)
                    {
                        char c = buffer[j];
                        if (pre < 0 && c is ' ' or '\t' or '\n' or '\r') { space = text.Length > 0; continue; }
                        if (space) text.Append(' ');
                        space = false;
                        text.Append(c);
                    }
                    if (stack.Count > 0 && text.Length > start)
                    {
                        var f = stack.Peek().Format;
                        if (f.Bold || f.Italic || f.Link != null || f.Underline || f.Scale != 1 || f.Family != null)
                            runs.Add(f with { Start = start, Length = text.Length - start });
                    }
                }
            }
            else if (xml.NodeType is XmlNodeType.EndElement or XmlNodeType.Element)
            {
                if (block) Emit(paragraph == xml.Depth);
                if (name is "td" or "th") space = text.Length > 0;
                if (stack.Count > 0 && stack.Peek().Depth == xml.Depth) stack.Pop();
                if (pre == xml.Depth) pre = -1;
                if (paragraph == xml.Depth) paragraph = -1;
                if (body == xml.Depth) { Emit(); body = -1; }
            }
        }
        if (!sawBody) throw new InvalidDataException("EPUB의 XHTML 본문을 찾지 못했습니다.");
    }
}

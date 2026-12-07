using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Xml;

namespace NovelEpub.Core.Epub;

/// <summary>Checks the ZIP structure and XML references produced by NovelEPUB.</summary>
public static class PackageValidator
{
    public static void Validate(string epubPath, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(epubPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Validate(stream, 512 * 1024, cancellationToken);
    }

    internal static void Validate(Stream stream, int maxPartBytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckMimetypeHeader(stream);
        stream.Position = 0;

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entries.TryAdd(entry.FullName, entry))
                throw Invalid($"ZIP 항목 이름이 중복됩니다. ({entry.FullName})");
        }
        if (archive.Entries.Count == 0 || archive.Entries[0].FullName != "mimetype")
            throw Invalid("ZIP 중앙 디렉터리의 첫 항목은 mimetype이어야 합니다.");

        using (var mimetype = Require(entries, "mimetype").Open())
        {
            Span<byte> canonical = stackalloc byte[20];
            if (mimetype.ReadAtLeast(canonical, 20, false) != 20 ||
                !canonical.SequenceEqual(EpubFormat.Mimetype) || mimetype.ReadByte() != -1)
            {
                throw Invalid("ZIP 중앙 디렉터리의 mimetype 내용이 올바르지 않습니다.");
            }
        }

        CheckContainer(Require(entries, EpubFormat.ContainerPath), token);
        var package = ReadPackage(Require(entries, EpubFormat.PackagePath), token);
        CheckManifest(package, entries, token);
        var nav = ReadNavigation(Require(entries, EpubFormat.InPackage(EpubFormat.NavHref)), package.Language, token);
        if (package.NcxId is not null)
            CheckNcx(Require(entries, EpubFormat.InPackage(NcxWriter.Href)), package.Identifier, nav, token);
        var targets = nav.ToHashSet(StringComparer.Ordinal);
        int documentLinks = targets.Count(href => !href.Contains('#'));
        int headings = 0;
        foreach (var part in package.Spine)
        {
            token.ThrowIfCancellationRequested();
            var href = package.Manifest[part].Href;
            if (href == CoverImage.Page)
            {
                var image = package.Manifest.Values.Single(item => item.Properties == "cover-image");
                CheckCoverPage(Require(entries, EpubFormat.InPackage(href)), package.Language, image.Href, token);
                continue;
            }
            headings += CheckPart(Require(entries, EpubFormat.InPackage(href)), href,
                package.Language, maxPartBytes, targets, token);
        }
        if (targets.Count != 0 || documentLinks > 1 || (headings == 0 && documentLinks != 1))
            throw Invalid("목차의 본문 파일 또는 제목 ID 참조가 올바르지 않습니다.");
    }

    internal static void CheckMimetypeHeader(Stream stream)
    {
        stream.Position = 0;
        Span<byte> header = stackalloc byte[58]; // Local header, eight-byte name, twenty-byte payload.
        if (stream.ReadAtLeast(header, header.Length, false) != header.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x04034b50 ||
            (BinaryPrimitives.ReadUInt16LittleEndian(header[6..]) & 0x09) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[8..]) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[18..]) != 20 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[22..]) != 20 ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) != 8 ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) != 0 ||
            !header[30..38].SequenceEqual("mimetype"u8) ||
            !header[38..].SequenceEqual(EpubFormat.Mimetype))
        {
            throw Invalid("첫 ZIP 로컬 항목의 mimetype 헤더나 내용이 올바르지 않습니다.");
        }
    }

    private static void CheckContainer(ZipArchiveEntry entry, CancellationToken token)
    {
        using var xml = ReadXml(entry, "container", EpubFormat.Ocf);
        if (xml.GetAttribute("version") != "1.0")
            throw Invalid("container.xml 버전이 올바르지 않습니다.");
        int rootfiles = 0;
        while (xml.Read())
        {
            token.ThrowIfCancellationRequested();
            if (!Element(xml, "rootfile", EpubFormat.Ocf))
                continue;
            rootfiles++;
            if (xml.Depth != 2 || xml.GetAttribute("full-path") != EpubFormat.PackagePath ||
                xml.GetAttribute("media-type") != EpubFormat.OpfMediaType)
            {
                throw Invalid("container.xml의 OPF 경로 또는 미디어 타입이 올바르지 않습니다.");
            }
        }
        if (rootfiles != 1)
            throw Invalid("container.xml에는 OPF 경로가 하나 있어야 합니다.");
    }

    private static Package ReadPackage(ZipArchiveEntry entry, CancellationToken token)
    {
        using var xml = ReadXml(entry, "package", EpubFormat.Opf);
        string? uniqueId = xml.GetAttribute("unique-identifier");
        if (xml.GetAttribute("version") != "3.0" || string.IsNullOrEmpty(uniqueId))
            throw Invalid("OPF 버전 또는 고유 식별자 참조가 올바르지 않습니다.");

        var manifest = new Dictionary<string, ManifestItem>(StringComparer.Ordinal);
        var spine = new List<string>();
        string? language = null;
        string? identifier = null;
        string? ncxId = null;
        string? section = null;
        bool hasTitle = false, hasModified = false;
        while (xml.Read())
        {
            token.ThrowIfCancellationRequested();
            if (xml.NodeType != XmlNodeType.Element)
                continue;
            if (xml.Depth == 1)
            {
                section = xml.NamespaceURI == EpubFormat.Opf ? xml.LocalName : null;
                if (section == "spine")
                    ncxId = xml.GetAttribute("toc");
            }
            if (xml.Depth != 2)
                continue;

            if (section == "metadata")
            {
                if (Element(xml, "title", EpubFormat.Dc))
                    hasTitle = !string.IsNullOrWhiteSpace(xml.ReadString());
                else if (Element(xml, "language", EpubFormat.Dc))
                    language = xml.ReadString();
                else if (Element(xml, "identifier", EpubFormat.Dc) && xml.GetAttribute("id") == uniqueId)
                {
                    var value = xml.ReadString();
                    if (value.StartsWith("urn:uuid:", StringComparison.Ordinal) &&
                        Guid.TryParseExact(value.AsSpan(9), "D", out _))
                        identifier = value;
                }
                else if (Element(xml, "meta", EpubFormat.Opf) && xml.GetAttribute("property") == "dcterms:modified")
                    hasModified = DateTime.TryParseExact(xml.ReadString(), "yyyy-MM-dd'T'HH:mm:ss'Z'",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _);
            }

            if (section == "manifest" && Element(xml, "item", EpubFormat.Opf))
            {
                string id = Attribute(xml, "id");
                var item = new ManifestItem(Attribute(xml, "href"), Attribute(xml, "media-type"), xml.GetAttribute("properties"));
                if (!manifest.TryAdd(id, item))
                    throw Invalid($"OPF manifest ID가 중복됩니다. ({id})");
            }
            if (section == "spine" && Element(xml, "itemref", EpubFormat.Opf))
                spine.Add(Attribute(xml, "idref"));
        }

        if (!hasTitle || identifier is null || !hasModified || string.IsNullOrWhiteSpace(language) || spine.Count == 0)
            throw Invalid("OPF의 필수 메타데이터 또는 본문 spine이 누락됐습니다.");
        return new(language, identifier, manifest, spine, ncxId);
    }

    private static void CheckManifest(Package package, Dictionary<string, ZipArchiveEntry> entries, CancellationToken token)
    {
        var manifest = package.Manifest;
        var hrefs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in manifest.Values)
        {
            token.ThrowIfCancellationRequested();
            if (!hrefs.Add(item.Href))
                throw Invalid($"OPF manifest 경로가 중복됩니다. ({item.Href})");
            Require(entries, EpubFormat.InPackage(item.Href));
        }
        var covers = manifest.Values.Where(item => item.Properties == "cover-image").ToArray();
        if (covers.Length > 1 || covers.Any(cover =>
                (cover.Href, cover.MediaType) is not (("Images/cover.png", "image/png") or ("Images/cover.jpg", "image/jpeg"))))
            throw Invalid("OPF 표지 이미지 등록이 올바르지 않습니다.");
        bool coverPage = manifest.Values.Contains(new(CoverImage.Page, EpubFormat.XhtmlMediaType, null));
        if (coverPage && (covers.Length != 1 || manifest.GetValueOrDefault(package.Spine[0])?.Href != CoverImage.Page))
            throw Invalid("표지 페이지와 spine 연결이 올바르지 않습니다.");
        if (package.NcxId is { } ncx && (!manifest.TryGetValue(ncx, out var navPoint) ||
                navPoint != new ManifestItem(NcxWriter.Href, NcxWriter.MediaType, null)))
            throw Invalid("OPF에 NCX가 올바르게 등록되지 않았습니다.");
        if (manifest.Count != package.Spine.Count + 2 + covers.Length + (package.NcxId is null ? 0 : 1) ||
            entries.Count != manifest.Count + 3 || (coverPage && package.Spine.Count < 2))
            throw Invalid("ZIP 항목이 OPF manifest와 일치하지 않습니다.");
        if (!manifest.Values.Contains(new(EpubFormat.NavHref, EpubFormat.XhtmlMediaType, "nav")) ||
            !manifest.Values.Contains(new(EpubFormat.CssHref, EpubFormat.CssMediaType, null)))
        {
            throw Invalid("OPF에 목차 또는 CSS가 올바르게 등록되지 않았습니다.");
        }
        int firstBody = coverPage ? 1 : 0;
        for (int index = firstBody; index < package.Spine.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (!manifest.TryGetValue(package.Spine[index], out var item) ||
                item != new ManifestItem(EpubFormat.PartHref(index - firstBody + 1), EpubFormat.XhtmlMediaType, null))
            {
                throw Invalid("OPF spine 참조 또는 본문 파트 순서가 올바르지 않습니다.");
            }
        }
    }

    private static List<string> ReadNavigation(ZipArchiveEntry entry, string language, CancellationToken token)
    {
        using var xml = ReadHtml(entry, language);
        int tocDepth = -1;
        int tocCount = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var targets = new List<string>();
        while (xml.Read())
        {
            token.ThrowIfCancellationRequested();
            if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == tocDepth)
                tocDepth = -1;
            if (Element(xml, "nav", EpubFormat.Xhtml) && xml.GetAttribute("type", EpubFormat.Ops) == "toc" && !xml.IsEmptyElement)
            {
                tocDepth = xml.Depth;
                tocCount++;
            }
            if (tocDepth >= 0 && Element(xml, "a", EpubFormat.Xhtml))
            {
                string href = Attribute(xml, "href");
                if (!seen.Add(href) || string.IsNullOrWhiteSpace(xml.ReadString()))
                    throw Invalid($"목차 링크 또는 제목이 올바르지 않습니다. ({href})");
                targets.Add(href);
            }
        }
        if (tocCount != 1 || targets.Count == 0)
            throw Invalid("항목이 있는 EPUB 목차가 하나 필요합니다.");
        return targets;
    }

    private static void CheckNcx(ZipArchiveEntry entry, string identifier, IReadOnlyList<string> nav, CancellationToken token)
    {
        using var xml = ReadXml(entry, "ncx", NcxWriter.Namespace);
        var targets = new List<string>();
        bool hasUid = false;
        while (xml.Read())
        {
            token.ThrowIfCancellationRequested();
            if (Element(xml, "meta", NcxWriter.Namespace) && xml.GetAttribute("name") == "dtb:uid")
                hasUid = xml.GetAttribute("content") == identifier;
            else if (Element(xml, "content", NcxWriter.Namespace))
                targets.Add(Attribute(xml, "src"));
        }
        if (!hasUid || !targets.SequenceEqual(nav, StringComparer.Ordinal))
            throw Invalid("NCX 식별자 또는 링크가 EPUB 목차와 일치하지 않습니다.");
    }

    private static void CheckCoverPage(ZipArchiveEntry entry, string language, string href, CancellationToken token)
    {
        using var xml = ReadHtml(entry, language);
        bool linked = false;
        while (xml.Read())
        {
            token.ThrowIfCancellationRequested();
            if (Element(xml, "img", EpubFormat.Xhtml) && xml.GetAttribute("src") == $"../{href}" &&
                !string.IsNullOrWhiteSpace(xml.GetAttribute("alt")))
                linked = true;
        }
        if (!linked)
            throw Invalid("표지 페이지의 이미지 링크 또는 대체 텍스트가 누락됐습니다.");
    }

    private static int CheckPart(ZipArchiveEntry entry, string href, string language, int maxBytes,
        HashSet<string> targets, CancellationToken token)
    {
        if (entry.Length > maxBytes)
            throw Invalid($"XHTML 파트가 분할 상한을 초과합니다. ({href})");
        using var xml = ReadHtml(entry, language);
        targets.Remove(href);
        bool hasBody = false, hasCss = false, hasTitle = false;
        var ids = new HashSet<string>(StringComparer.Ordinal);

        while (xml.Read())
        {
            token.ThrowIfCancellationRequested();
            if (xml.NodeType != XmlNodeType.Element || xml.NamespaceURI != EpubFormat.Xhtml)
                continue;
            switch (xml.LocalName)
            {
                case "title" when xml.Depth == 2:
                    hasTitle = !string.IsNullOrWhiteSpace(xml.ReadString());
                    break;
                case "body" when xml.Depth == 1:
                    hasBody = true;
                    break;
                case "link" when xml.Depth == 2 && xml.GetAttribute("rel") == "stylesheet":
                    hasCss = xml.GetAttribute("href") == $"../{EpubFormat.CssHref}";
                    break;
                case "h1" or "h2" when hasBody:
                    var id = Attribute(xml, "id");
                    if (!ids.Add(id) || !targets.Remove($"{href}#{id}"))
                        throw Invalid($"본문 제목 ID 또는 목차 참조가 올바르지 않습니다. ({href}#{id})");
                    break;
            }
        }
        if (!hasBody || !hasCss || !hasTitle)
            throw Invalid($"XHTML 본문, 제목 또는 CSS 링크가 누락됐습니다. ({href})");
        return ids.Count;
    }

    private static XmlReader ReadHtml(ZipArchiveEntry entry, string language)
    {
        var xml = ReadXml(entry, "html", EpubFormat.Xhtml);
        if (xml.GetAttribute("lang") == language && xml.GetAttribute("lang", EpubFormat.Xml) == language)
            return xml;
        xml.Dispose();
        throw Invalid($"XHTML의 언어가 OPF 메타데이터와 다릅니다. ({entry.FullName})");
    }

    private static XmlReader ReadXml(ZipArchiveEntry entry, string root, string ns)
    {
        var xml = XmlReader.Create(entry.Open(), new XmlReaderSettings
        {
            CloseInput = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null
        });
        try
        {
            xml.MoveToContent();
            if (Element(xml, root, ns))
                return xml;
            throw Invalid($"XML 루트 요소 또는 네임스페이스가 올바르지 않습니다. ({entry.FullName})");
        }
        catch
        {
            xml.Dispose();
            throw;
        }
    }

    private static bool Element(XmlReader reader, string name, string ns) =>
        reader.NodeType == XmlNodeType.Element && reader.LocalName == name && reader.NamespaceURI == ns;

    private static ZipArchiveEntry Require(Dictionary<string, ZipArchiveEntry> entries, string path) =>
        entries.TryGetValue(path, out var entry) ? entry : throw Invalid($"ZIP 항목이 없습니다. ({path})");

    private static string Attribute(XmlReader xml, string name) => xml.GetAttribute(name) is { Length: > 0 } value
        ? value : throw Invalid($"{xml.LocalName}에 {name} 속성이 없습니다.");

    private static InvalidDataException Invalid(string detail) => new($"EPUB 구조 검사 실패. {detail}");

    private sealed record ManifestItem(string Href, string MediaType, string? Properties);
    private sealed record Package(string Language, string Identifier, Dictionary<string, ManifestItem> Manifest,
        List<string> Spine, string? NcxId);
}

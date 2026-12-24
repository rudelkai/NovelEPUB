using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace NovelEpub.Core.Epub;

internal sealed class EpubArchive
{
    private const long MaxMarkupBytes = 8 * 1024 * 1024;
    private const long MaxExpandedBytes = 4L * 1024 * 1024 * 1024;
    internal static readonly XNamespace Opf = EpubFormat.Opf;
    internal static readonly XNamespace Xhtml = EpubFormat.Xhtml;
    private static readonly XNamespace Ocf = EpubFormat.Ocf;
    private static readonly XNamespace Ncx = NcxWriter.Namespace;
    internal static readonly XNamespace Epub = EpubFormat.Ops;
    private static readonly XNamespace Xml = EpubFormat.Xml;

    private readonly Dictionary<string, Resource> manifest;
    internal Dictionary<string, ZipArchiveEntry> Entries { get; } = new(StringComparer.Ordinal);
    internal string PackagePath { get; }
    internal XDocument Package { get; }
    internal XElement Manifest { get; }
    internal XElement Metadata { get; }
    internal List<string> ReadingOrder { get; } = [];
    internal HashSet<string> Editable { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> CfiTargets { get; } = new(StringComparer.Ordinal);
    internal bool IsVersion3 { get; }

    internal EpubArchive(ZipArchive archive, CancellationToken token, bool inspectText = true)
    {
        var foldedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        if (archive.Entries.Count > 50_000)
            throw new InvalidDataException("ZIP 항목이 50,000개를 초과합니다.");
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName;
            ArchiveLocation.CheckEntry(name);
            if (!foldedPaths.Add(name.TrimEnd('/')) || !Entries.TryAdd(name, entry))
                throw new InvalidDataException($"ZIP 항목 이름이 중복됩니다. ({name})");
            if (entry.IsEncrypted || name.Equals("META-INF/encryption.xml", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("META-INF/rights.xml", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("암호화 또는 DRM 표시가 있는 EPUB은 처리할 수 없습니다.");
            if (name.Equals("META-INF/signatures.xml", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("전자 서명이 있는 EPUB은 서명을 보존하기 위해 정리할 수 없습니다.");
            if ((entry.ExternalAttributes & unchecked((int)0xF0000000)) == unchecked((int)0xA0000000))
                throw new InvalidDataException($"ZIP 심볼릭 링크는 사용할 수 없습니다. ({name})");
            if (entry.Length > MaxExpandedBytes - bytes)
                throw new InvalidDataException("EPUB 압축 해제 크기가 4 GiB를 초과합니다.");
            bytes += entry.Length;
        }
        var files = Entries.Keys.Where(name => !name.EndsWith('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Entries.Keys)
        {
            for (int slash = name.IndexOf('/'); slash >= 0; slash = name.IndexOf('/', slash + 1))
            {
                if (files.Contains(name[..slash]))
                    throw new InvalidDataException($"ZIP 파일과 폴더의 경로가 겹칩니다. ({name})");
            }
        }

        using (var mime = Entry("mimetype").Open())
        {
            Span<byte> type = stackalloc byte[20];
            if (mime.ReadAtLeast(type, type.Length, false) != type.Length || !type.SequenceEqual(EpubFormat.Mimetype) ||
                mime.ReadByte() != -1)
                throw new InvalidDataException("EPUB mimetype이 올바르지 않습니다.");
        }
        var container = ReadXml(EpubFormat.ContainerPath, allowDtd: inspectText);
        if (container.Root?.Name != Ocf + "container")
            throw new InvalidDataException("EPUB 컨테이너를 읽을 수 없습니다.");
        var roots = container.Root.Element(Ocf + "rootfiles")?.Elements(Ocf + "rootfile").ToArray();
        if (roots is not { Length: > 0 } || (inspectText && roots.Length != 1) ||
            (string?)roots[0].Attribute("media-type") != EpubFormat.OpfMediaType)
            throw new InvalidDataException("지원하는 EPUB OPF 패키지를 찾을 수 없습니다.");
        var rootfile = ArchiveLocation.Resolve(string.Empty, Required(roots[0], "full-path"));
        if (rootfile is not { Fragment.Length: 0 })
            throw new InvalidDataException("EPUB 패키지 경로가 올바르지 않습니다.");
        PackagePath = rootfile.Value.Path;
        Package = ReadXml(PackagePath, allowDtd: inspectText);
        var package = Package.Root;
        if (package?.Name != Opf + "package")
            throw new InvalidDataException("EPUB 패키지 문서의 형식이 올바르지 않습니다.");
        string version = Required(package, "version");
        IsVersion3 = version.StartsWith("3.", StringComparison.Ordinal);
        if (!IsVersion3 && !version.StartsWith("2.", StringComparison.Ordinal))
            throw new InvalidDataException("EPUB 2 및 EPUB 3 패키지를 정리할 수 있습니다.");

        Metadata = package.Element(Opf + "metadata") ?? throw new InvalidDataException("OPF metadata가 없습니다.");
        Manifest = package.Element(Opf + "manifest") ?? throw new InvalidDataException("OPF manifest가 없습니다.");
        var spine = package.Element(Opf + "spine") ?? throw new InvalidDataException("OPF spine이 없습니다.");
        manifest = ReadManifest(token);
        CheckSpine(spine, inspectText);
    }

    internal void CheckReferences(CancellationToken token)
    {
        var ids = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var links = new List<(string From, string To, string Fragment)>();
        Index(PackagePath, Package.Root!);
        foreach (var resource in manifest.Values)
        {
            token.ThrowIfCancellationRequested();
            if (resource.Path is { } path && IsXmlResource(resource.MediaType))
                Index(path, ReadXml(path).Root!);
        }

        foreach (var (from, target, fragment) in links)
        {
            token.ThrowIfCancellationRequested();
            Entry(target);
            if (fragment.Length == 0)
                continue;
            if (fragment.StartsWith("epubcfi(", StringComparison.OrdinalIgnoreCase))
            {
                CfiTargets.Add(target);
                continue;
            }
            if (fragment.StartsWith("svgView(", StringComparison.Ordinal) || fragment.Contains('='))
                continue;
            if (ids.TryGetValue(target, out var names) && !names.Contains(fragment))
                throw new InvalidDataException($"EPUB 내부 ID를 찾을 수 없습니다. ({from} → {target}#{fragment})");
        }

        void Index(string path, XElement root)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            ids.Add(path, names);
            foreach (var element in root.DescendantsAndSelf())
            {
                token.ThrowIfCancellationRequested();
                string? primary = (string?)element.Attribute("id");
                string? xmlId = (string?)element.Attribute(Xml + "id");
                if (primary is not null && !names.Add(primary) || xmlId is not null && xmlId != primary && !names.Add(xmlId))
                    throw new InvalidDataException($"EPUB 내부 ID가 중복됩니다. ({path})");
                if (element.Name == Xhtml + "a" && (string?)element.Attribute("name") is { } legacy)
                    names.Add(legacy);
                foreach (var attribute in element.Attributes())
                {
                    if (attribute.IsNamespaceDeclaration)
                        continue;
                    string name = attribute.Name.LocalName;
                    if ((name is "href" or "src" or "poster" or "data" || (name == "refines" && element.Name.Namespace == Opf)) &&
                        ArchiveLocation.Resolve(path, attribute.Value) is { } target)
                    {
                        links.Add((path, target.Path, target.Fragment));
                    }
                }
            }
        }
    }

    internal XDocument ReadXml(string path, bool allowDtd = true)
    {
        var entry = Entry(path);
        if (entry.Length > MaxMarkupBytes)
            throw new InvalidDataException($"EPUB의 XML 리소스가 8 MiB를 초과합니다. ({path})");
        using var source = entry.Open();
        using var reader = XmlReader.Create(source, new XmlReaderSettings
        {
            XmlResolver = null, DtdProcessing = allowDtd ? DtdProcessing.Parse : DtdProcessing.Prohibit,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = MaxMarkupBytes
        });
        var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        if (doc.Root is null || doc.Root.DescendantsAndSelf().Any(element =>
                element.Attribute(Xml + "base") is not null || element.Name == Xhtml + "base"))
            throw new InvalidDataException($"지원하지 않는 기준 URL 또는 빈 XML 리소스입니다. ({path})");
        return doc;
    }

    internal ZipArchiveEntry Entry(string path) =>
        Entries.TryGetValue(path, out var item) && !item.FullName.EndsWith('/') ? item :
            throw new InvalidDataException($"EPUB 내부 리소스가 없습니다. ({path})");

    private Dictionary<string, Resource> ReadManifest(CancellationToken token)
    {
        var resources = new Dictionary<string, Resource>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Manifest.Elements(Opf + "item"))
        {
            token.ThrowIfCancellationRequested();
            string href = Required(item, "href");
            var location = ArchiveLocation.Resolve(PackagePath, href);
            string? path = location?.Path;
            if (path is not null)
            {
                if (location!.Value.Fragment.Length != 0 || !paths.Add(path) || path == PackagePath)
                    throw new InvalidDataException($"OPF manifest 경로가 올바르지 않습니다. ({href})");
                Entry(path);
            }
            var resource = new Resource(path, Required(item, "media-type"), item);
            if (!resources.TryAdd(Required(item, "id"), resource))
                throw new InvalidDataException("OPF manifest ID가 중복됩니다.");
        }
        foreach (var resource in resources.Values)
        {
            foreach (string attribute in new[] { "fallback", "media-overlay" })
            {
                if ((string?)resource.Element.Attribute(attribute) is { } id && !resources.ContainsKey(id))
                    throw new InvalidDataException($"OPF manifest 참조가 없습니다. ({id})");
            }
        }
        return resources;
    }

    private void CheckSpine(XElement spine, bool inspectText)
    {
        var positions = spine.Elements(Opf + "itemref").ToArray();
        if (positions.Length == 0 || ((string?)spine.Attribute("toc") is { } nav && !manifest.ContainsKey(nav)))
            throw new InvalidDataException("OPF의 본문 또는 NCX 참조가 누락됐습니다.");
        bool fixedLayout = Metadata.Elements(Opf + "meta").Any(meta =>
            ((string?)meta.Attribute("property") == "rendition:layout" && meta.Value.Trim() == "pre-paginated") ||
            ((string?)meta.Attribute("name") == "fixed-layout" && (string?)meta.Attribute("content") == "true"));
        var guideCovers = (Package.Root!.Element(Opf + "guide")?.Elements(Opf + "reference") ?? [])
            .Where(reference => Tokens(reference, "type").Contains("cover"))
            .Select(reference => ArchiveLocation.Resolve(PackagePath, Required(reference, "href"))?.Path)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var position in positions)
        {
            string id = Required(position, "idref");
            if (!manifest.TryGetValue(id, out var resource) || resource.Path is not { } path)
                throw new InvalidDataException($"OPF spine이 내부 리소스를 가리키지 않습니다. ({id})");
            if (resource.MediaType != EpubFormat.XhtmlMediaType ||
                Tokens(resource.Element, "properties").Contains("nav") ||
                (string?)position.Attribute("linear") == "no" || guideCovers.Contains(path))
                continue;
            ReadingOrder.Add(path);
            if (!inspectText)
                continue;
            var properties = Tokens(position, "properties");
            if (properties.Contains("rendition:layout-pre-paginated") ||
                (fixedLayout && !properties.Contains("rendition:layout-reflowable")))
                continue;
            var root = ReadXml(path).Root!;
            if (root.Name != Xhtml + "html" || root.Element(Xhtml + "head") is null || root.Element(Xhtml + "body") is null)
                throw new InvalidDataException($"본문 XHTML의 head 또는 body가 없습니다. ({path})");
            if (root.Element(Xhtml + "body")!.DescendantsAndSelf().Any(element =>
                    Tokens(element, Epub + "type").Contains("cover")))
                continue;
            Editable.Add(path);
        }
    }

    internal (ZipArchiveEntry Entry, string Type)? FindCover()
    {
        string? legacy = (string?)Metadata.Elements(Opf + "meta")
            .FirstOrDefault(m => (string?)m.Attribute("name") == "cover")?.Attribute("content");
        var image = manifest.Values.FirstOrDefault(r => Tokens(r.Element, "properties").Contains("cover-image"))
            ?? (legacy is null ? null : manifest.GetValueOrDefault(legacy))
            ?? manifest.Values.FirstOrDefault(r => r.Path is not null && r.MediaType is "image/jpeg" or "image/png" &&
                Path.GetFileNameWithoutExtension(r.Path).Equals("cover", StringComparison.OrdinalIgnoreCase));
        return image?.Path is { } path && image.MediaType is "image/jpeg" or "image/png"
            ? (Entry(path), image.MediaType) : null;
    }

    internal static string[] Tokens(XElement element, XName attribute) =>
        ((string?)element.Attribute(attribute) ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string Required(XElement element, XName name) =>
        (string?)element.Attribute(name) is { Length: > 0 } value ? value :
            throw new InvalidDataException($"EPUB의 {element.Name.LocalName} 요소에서 {name.LocalName} 값이 빠졌습니다.");

    private static bool IsXmlResource(string type) => type is
        EpubFormat.XhtmlMediaType or "image/svg+xml" or NcxWriter.MediaType or "application/smil+xml";

    private sealed record Resource(string? Path, string MediaType, XElement Element);
}

using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Epub;

public sealed record EpubMetadata(BookMetadata Book, string? Identifier, string? Description);

public static class EpubMetadataReader
{
    public static byte[]? ReadCover(Stream stream, CancellationToken token = default)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var epub = new EpubArchive(archive, token, inspectText: false);
        if (epub.FindCover() is not { } cover || cover.Entry.Length is < 8 or > CoverImage.Limit)
            return null;
        using var input = cover.Entry.Open();
        var data = new byte[(int)cover.Entry.Length];
        input.ReadExactly(data);
        token.ThrowIfCancellationRequested();
        return CoverImage.Parse(data, cover.Type == "image/png" ? ".png" : ".jpg", false).Bytes;
    }

    public static byte[] ReadCoverFile(string path) => CoverImage.Read(new(path, false)).Bytes;

    public static EpubMetadata Read(Stream stream, CancellationToken token = default)
    {
        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var epub = new EpubArchive(archive, token, inspectText: false);
            XNamespace dc = EpubFormat.Dc;
            var metadata = epub.Metadata;
            var meta = metadata.Elements(EpubArchive.Opf + "meta").ToArray();
            string? calibreSeries = Value(meta.FirstOrDefault(e =>
                (string?)e.Attribute("name") == "calibre:series")?.Attribute("content")?.Value);
            string? calibreIndex = Value(meta.FirstOrDefault(e =>
                (string?)e.Attribute("name") == "calibre:series_index")?.Attribute("content")?.Value);
            var seriesIds = meta.Where(e => (string?)e.Attribute("property") == "collection-type" &&
                    e.Value.Trim() == "series").Select(e => (string?)e.Attribute("refines")).ToHashSet();
            var set = meta.FirstOrDefault(e => (string?)e.Attribute("property") == "belongs-to-collection" &&
                (string?)e.Attribute("id") is { } id && seriesIds.Contains("#" + id));
            string? series = Value(set?.Value) ?? calibreSeries;
            string? index = set is not null
                ? Value(meta.FirstOrDefault(e => (string?)e.Attribute("refines") == "#" + set.Attribute("id")!.Value &&
                    (string?)e.Attribute("property") == "group-position")?.Value) : calibreIndex;
            decimal? volume = series is not null && decimal.TryParse(index, NumberStyles.Float,
                CultureInfo.InvariantCulture, out decimal parsed) && parsed > 0 ? parsed : null;
            string? uniqueId = (string?)epub.Package.Root!.Attribute("unique-identifier");
            var identifiers = metadata.Elements(dc + "identifier").ToArray();
            return new(new(Value(metadata.Element(dc + "title")?.Value),
                Value(string.Join(", ", metadata.Elements(dc + "creator").Select(e => e.Value.Trim()).Where(v => v.Length > 0))),
                Value(metadata.Element(dc + "language")?.Value) ?? "ko", series, volume),
                Value((identifiers.FirstOrDefault(e => (string?)e.Attribute("id") == uniqueId) ??
                    identifiers.FirstOrDefault())?.Value), Value(metadata.Element(dc + "description")?.Value));
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("EPUB 메타데이터 XML이 유효하지 않습니다.", ex);
        }
    }

    private static string? Value(string? text)
    {
        string? value = text?.Trim();
        return string.IsNullOrEmpty(value) ? null : value.Length <= 16_384 ? value : value[..16_384];
    }
}

using System.Globalization;
using System.Xml;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Epub;

internal static class PackageWriter
{
    internal static void Write(
        ZipPackageWriter zip, ContentIndex content, BookMetadata metadata, string identifier, CoverImage? cover,
        bool ncx, CancellationToken token)
    {
        using var stream = zip.Open(EpubFormat.PackagePath);
        using var xml = EpubFormat.WriteDocument(stream);

        xml.WriteStartDocument();
        xml.WriteStartElement("package", EpubFormat.Opf);
        xml.WriteAttributeString("version", "3.0");
        xml.WriteAttributeString("unique-identifier", "bookid");
        xml.WriteAttributeString("xml", "lang", EpubFormat.Xml, metadata.Language);
        xml.WriteAttributeString("xmlns", "dc", EpubFormat.Xmlns, EpubFormat.Dc);
        xml.WriteStartElement("metadata", EpubFormat.Opf);

        xml.WriteStartElement("dc", "identifier", EpubFormat.Dc);
        xml.WriteAttributeString("id", "bookid");
        xml.WriteString(identifier);
        xml.WriteEndElement();
        EpubFormat.WriteText(xml, "title", EpubFormat.Dc, metadata.Title!, "dc");
        EpubFormat.WriteText(xml, "language", EpubFormat.Dc, metadata.Language, "dc");
        if (!string.IsNullOrWhiteSpace(metadata.Author))
            EpubFormat.WriteText(xml, "creator", EpubFormat.Dc, metadata.Author, "dc");
        if (metadata.Series is { } series)
        {
            WriteMeta(xml, "belongs-to-collection", series, id: "series");
            WriteMeta(xml, "collection-type", "series", refines: "#series");
            if (metadata.Volume is { } volume)
                WriteMeta(xml, "group-position", volume.ToString(CultureInfo.InvariantCulture), refines: "#series");
        }

        xml.WriteStartElement("meta", EpubFormat.Opf);
        xml.WriteAttributeString("property", "dcterms:modified");
        xml.WriteString(DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        xml.WriteEndElement();
        xml.WriteEndElement();

        xml.WriteStartElement("manifest", EpubFormat.Opf);
        WriteItem(xml, "nav", EpubFormat.NavHref, EpubFormat.XhtmlMediaType, "nav");
        WriteItem(xml, "css", EpubFormat.CssHref, EpubFormat.CssMediaType);
        if (ncx)
            WriteItem(xml, "ncx", NcxWriter.Href, NcxWriter.MediaType);
        if (cover is not null)
        {
            WriteItem(xml, "cover-image", cover.Href, cover.MediaType, "cover-image");
            if (cover.IncludePage)
                WriteItem(xml, "cover-page", CoverImage.Page, EpubFormat.XhtmlMediaType);
        }
        for (int i = 1; i <= content.PartCount; i++)
        {
            token.ThrowIfCancellationRequested();
            WriteItem(xml, EpubFormat.PartId(i), EpubFormat.PartHref(i), EpubFormat.XhtmlMediaType);
        }
        xml.WriteEndElement();

        xml.WriteStartElement("spine", EpubFormat.Opf);
        if (ncx)
            xml.WriteAttributeString("toc", "ncx");
        if (cover?.IncludePage == true)
        {
            xml.WriteStartElement("itemref", EpubFormat.Opf);
            xml.WriteAttributeString("idref", "cover-page");
            xml.WriteEndElement();
        }
        for (int i = 1; i <= content.PartCount; i++)
        {
            token.ThrowIfCancellationRequested();
            xml.WriteStartElement("itemref", EpubFormat.Opf);
            xml.WriteAttributeString("idref", EpubFormat.PartId(i));
            xml.WriteEndElement();
        }
        xml.WriteEndDocument();
    }

    private static void WriteMeta(XmlWriter xml, string property, string value, string? id = null, string? refines = null)
    {
        xml.WriteStartElement("meta", EpubFormat.Opf);
        xml.WriteAttributeString("property", property);
        if (id is not null)
            xml.WriteAttributeString("id", id);
        if (refines is not null)
            xml.WriteAttributeString("refines", refines);
        xml.WriteString(value);
        xml.WriteEndElement();
    }

    private static void WriteItem(XmlWriter xml, string id, string href, string mediaType, string? properties = null)
    {
        xml.WriteStartElement("item", EpubFormat.Opf);
        xml.WriteAttributeString("id", id);
        xml.WriteAttributeString("href", href);
        xml.WriteAttributeString("media-type", mediaType);
        if (properties is not null)
            xml.WriteAttributeString("properties", properties);
        xml.WriteEndElement();
    }
}

using System.Globalization;
using System.Xml;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Epub;

internal static class NcxWriter
{
    internal const string Href = "toc.ncx";
    internal const string MediaType = "application/x-dtbncx+xml";
    internal const string Namespace = "http://www.daisy.org/z3986/2005/ncx/";

    internal static void Write(ZipPackageWriter zip, ContentIndex content, BookMetadata metadata, string identifier,
        CancellationToken token)
    {
        using var stream = zip.Open(EpubFormat.InPackage(Href));
        using var xml = EpubFormat.WriteDocument(stream);
        xml.WriteStartDocument();
        xml.WriteStartElement("ncx", Namespace);
        xml.WriteAttributeString("version", "2005-1");
        xml.WriteAttributeString("xml", "lang", EpubFormat.Xml, metadata.Language);
        xml.WriteStartElement("head", Namespace);
        Meta(xml, "dtb:uid", identifier);
        Meta(xml, "dtb:depth", "1");
        Meta(xml, "dtb:totalPageCount", "0");
        Meta(xml, "dtb:maxPageNumber", "0");
        xml.WriteEndElement();
        Label(xml, "docTitle", metadata.Title!);
        xml.WriteStartElement("navMap", Namespace);
        for (int i = 0; i < content.Toc.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = content.Toc[i];
            string order = (i + 1).ToString(CultureInfo.InvariantCulture);
            xml.WriteStartElement("navPoint", Namespace);
            xml.WriteAttributeString("id", $"toc-{order}");
            xml.WriteAttributeString("playOrder", order);
            Label(xml, "navLabel", entry.Title);
            xml.WriteStartElement("content", Namespace);
            xml.WriteAttributeString("src", entry.Href);
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        xml.WriteEndDocument();
    }

    private static void Meta(XmlWriter xml, string name, string value)
    {
        xml.WriteStartElement("meta", Namespace);
        xml.WriteAttributeString("name", name);
        xml.WriteAttributeString("content", value);
        xml.WriteEndElement();
    }

    private static void Label(XmlWriter xml, string tag, string label)
    {
        xml.WriteStartElement(tag, Namespace);
        EpubFormat.WriteText(xml, "text", Namespace, label);
        xml.WriteEndElement();
    }
}

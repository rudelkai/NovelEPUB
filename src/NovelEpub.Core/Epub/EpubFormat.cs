using System.Text;
using System.Xml;

namespace NovelEpub.Core.Epub;

internal static class EpubFormat
{
    internal const string ContainerPath = "META-INF/container.xml";
    internal const string PackagePath = "EPUB/content.opf";
    internal const string NavHref = "nav.xhtml";
    internal const string CssHref = "Styles/book.css";
    internal const string Xhtml = "http://www.w3.org/1999/xhtml";
    internal const string Ops = "http://www.idpf.org/2007/ops";
    internal const string Ocf = "urn:oasis:names:tc:opendocument:xmlns:container";
    internal const string Opf = "http://www.idpf.org/2007/opf";
    internal const string Dc = "http://purl.org/dc/elements/1.1/";
    internal const string Xml = "http://www.w3.org/XML/1998/namespace";
    internal const string Xmlns = "http://www.w3.org/2000/xmlns/";
    internal const string XhtmlMediaType = "application/xhtml+xml";
    internal const string OpfMediaType = "application/oebps-package+xml";
    internal const string CssMediaType = "text/css";

    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    internal static ReadOnlySpan<byte> Mimetype => "application/epub+zip"u8;

    private static readonly XmlWriterSettings DocumentSettings = new()
    {
        Encoding = Utf8, NewLineHandling = NewLineHandling.None
    };

    private static readonly XmlWriterSettings FragmentSettings = new()
    {
        Encoding = Utf8, NewLineHandling = NewLineHandling.None, ConformanceLevel = ConformanceLevel.Fragment
    };

    internal static string PartHref(int number) => FormattableString.Invariant($"Text/part-{number:D6}.xhtml");
    internal static string PartId(int number) => FormattableString.Invariant($"part-{number:D6}");
    internal static string ChapterId(int number) => FormattableString.Invariant($"chapter-{number:D4}");
    internal static string InPackage(string href) => $"EPUB/{href}";
    internal static XmlWriter WriteDocument(Stream stream) => XmlWriter.Create(stream, DocumentSettings);
    internal static XmlWriter WriteFragment(Stream stream) => XmlWriter.Create(stream, FragmentSettings);

    internal static void WriteHtmlStart(XmlWriter xml, string language, string title, string? cssHref = null)
    {
        xml.WriteStartDocument();
        xml.WriteStartElement("html", Xhtml);
        xml.WriteAttributeString("lang", language);
        xml.WriteAttributeString("xml", "lang", Xml, language);
        xml.WriteStartElement("head", Xhtml);
        WriteText(xml, "title", Xhtml, title);
        if (cssHref is not null)
        {
            xml.WriteStartElement("link", Xhtml);
            xml.WriteAttributeString("rel", "stylesheet");
            xml.WriteAttributeString("href", cssHref);
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.WriteStartElement("body", Xhtml);
    }

    internal static void WriteText(XmlWriter xml, string element, string ns, string text, string? prefix = null)
    {
        xml.WriteStartElement(prefix, element, ns);
        xml.WriteString(text);
        xml.WriteFullEndElement();
    }
}

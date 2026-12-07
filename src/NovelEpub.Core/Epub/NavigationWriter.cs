namespace NovelEpub.Core.Epub;

internal static class NavigationWriter
{
    internal static void Write(ZipPackageWriter package, ContentIndex content, string language, CancellationToken token)
    {
        string label = language.Split('-')[0].Equals("ko", StringComparison.OrdinalIgnoreCase) ? "목차" : "Contents";
        using var stream = package.Open(EpubFormat.InPackage(EpubFormat.NavHref));
        using var xml = EpubFormat.WriteDocument(stream);
        EpubFormat.WriteHtmlStart(xml, language, label);
        xml.WriteStartElement("nav", EpubFormat.Xhtml);
        xml.WriteAttributeString("epub", "type", EpubFormat.Ops, "toc");
        EpubFormat.WriteText(xml, "h1", EpubFormat.Xhtml, label);
        xml.WriteStartElement("ol", EpubFormat.Xhtml);
        foreach (var entry in content.Toc)
        {
            token.ThrowIfCancellationRequested();
            xml.WriteStartElement("li", EpubFormat.Xhtml);
            xml.WriteStartElement("a", EpubFormat.Xhtml);
            xml.WriteAttributeString("href", entry.Href);
            xml.WriteString(entry.Title);
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        xml.WriteEndDocument();
    }
}

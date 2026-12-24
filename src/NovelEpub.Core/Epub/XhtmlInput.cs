using System.IO.Compression;
using System.Xml;
using System.Xml.Resolvers;

namespace NovelEpub.Core.Epub;

internal sealed class XhtmlInput
{
    // Resolve named characters locally, without opening files or fetching DTDs.
    private const string Entities = """
        <!ENTITY % latin SYSTEM "http://www.w3.org/TR/xhtml1/DTD/xhtml-lat1.ent">%latin;
        <!ENTITY % special SYSTEM "http://www.w3.org/TR/xhtml1/DTD/xhtml-special.ent">%special;
        <!ENTITY % symbols SYSTEM "http://www.w3.org/TR/xhtml1/DTD/xhtml-symbol.ent">%symbols;
        """;
    private static XmlPreloadedResolver LocalEntities()
    {
        var resolver = new XmlPreloadedResolver(XmlKnownDtds.Xhtml10);
        resolver.Add(new Uri("http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd"), Entities);
        return resolver;
    }

    private readonly XmlReaderSettings settings = new()
    {
        CloseInput = true,
        DtdProcessing = DtdProcessing.Parse,
        XmlResolver = LocalEntities(),
        MaxCharactersFromEntities = 256 * 1024,
        IgnoreProcessingInstructions = true,
        IgnoreComments = true,
        MaxCharactersInDocument = 4L * 1024 * 1024 * 1024
    };

    private bool HasDoctype(ZipArchiveEntry part, CancellationToken token)
    {
        using var input = part.Open();
        using var header = XmlReader.Create(input, settings);
        while (header.Read())
        {
            token.ThrowIfCancellationRequested();
            if (header.NodeType is XmlNodeType.DocumentType or XmlNodeType.Element)
                return header.NodeType == XmlNodeType.DocumentType;
        }
        return false;
    }

    internal XmlReader Open(ZipArchiveEntry part, bool preserveParagraphs, CancellationToken token)
    {
        // A parser context supplies HTML entities for older books missing the doctype.
        // XML does not allow this context alongside a document's own DTD.
        var context = preserveParagraphs || HasDoctype(part, token) ? null :
            new XmlParserContext(null, null, "html", null, null, Entities, "", "", XmlSpace.None);
        var input = part.Open();
        try { return XmlReader.Create(input, settings, context); }
        catch { input.Dispose(); throw; }
    }
}

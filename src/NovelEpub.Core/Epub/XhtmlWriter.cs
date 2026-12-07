using System.Xml;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Epub;

internal sealed class XhtmlWriter : IDisposable
{
    private const string BlankClass = "blank-line";
    private const string ContinuationClass = "continuation";
    private readonly MemoryStream block = new();
    private readonly XmlWriter fragment;

    internal XhtmlWriter(string title, string language)
    {
        using var envelope = new MemoryStream();
        using (var document = EpubFormat.WriteDocument(envelope))
        {
            EpubFormat.WriteHtmlStart(document, language, title, $"../{EpubFormat.CssHref}");
            document.WriteWhitespace("\n");
            document.Flush();
            int headerLength = checked((int)envelope.Length);
            document.WriteFullEndElement();
            document.WriteFullEndElement();
            document.WriteEndDocument();
            document.Flush();

            var bytes = envelope.ToArray();
            Header = bytes[..headerLength];
            Footer = bytes[headerLength..];
        }

        fragment = EpubFormat.WriteFragment(block);
        BlankLine = Render(new(TextBlockKind.BlankLine, string.Empty, 0)).ToArray();
        ParagraphOverhead = Render(new(TextBlockKind.Paragraph, string.Empty, 0)).Length;
        ContinuationOverhead = Render(new(TextBlockKind.Paragraph, string.Empty, 0, true)).Length;
    }

    internal byte[] Header { get; }
    internal byte[] Footer { get; }
    internal byte[] BlankLine { get; }
    internal int ParagraphOverhead { get; }
    internal int ContinuationOverhead { get; }

    internal ReadOnlySpan<byte> Render(TextBlock value, string? id = null)
    {
        block.SetLength(0);
        fragment.WriteStartElement(value.Kind == TextBlockKind.Heading ? "h1" : "p");
        if (id is not null)
            fragment.WriteAttributeString("id", id);
        if (value.Kind == TextBlockKind.BlankLine)
            fragment.WriteAttributeString("class", BlankClass);
        else if (value.IsContinuation)
            fragment.WriteAttributeString("class", ContinuationClass);

        fragment.WriteString(value.Kind == TextBlockKind.BlankLine ? "\u00A0" : value.Text);
        fragment.WriteFullEndElement();
        fragment.Flush();
        return block.GetBuffer().AsSpan(0, checked((int)block.Length));
    }

    internal static int EscapedTextBytes(ReadOnlySpan<char> text)
    {
        int bytes = EpubFormat.Utf8.GetByteCount(text);
        foreach (char value in text)
        {
            bytes += value switch
            {
                '&' => 4,
                '<' or '>' => 3,
                _ => 0
            };
        }
        return bytes;
    }

    public void Dispose()
    {
        fragment.Dispose();
        block.Dispose();
    }
}

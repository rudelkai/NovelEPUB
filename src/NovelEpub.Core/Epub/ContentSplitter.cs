using System.Globalization;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Epub;

internal sealed class ContentSplitter(
    ConversionOptions options, XhtmlWriter xhtml, ZipPackageWriter package,
    Action<string> warn, CancellationToken token)
{
    private readonly int envelopeBytes = xhtml.Header.Length + xhtml.Footer.Length;
    private readonly List<TocEntry> toc = [];
    private int partCount;
    private int chapterCount;
    private bool partHasText;
    private bool partEndsInHeading;
    private int preamblePart;

    internal ContentIndex Write(IEnumerable<TextBlock> blocks)
    {
        if (options.MaxXhtmlBytes - envelopeBytes <= Math.Max(xhtml.ContinuationOverhead, xhtml.BlankLine.Length))
            throw new InvalidDataException("책 제목과 XHTML 헤더가 분할 상한에 비해 너무 큽니다.");

        using var part = new MemoryStream(options.TargetXhtmlBytes);
        foreach (var block in blocks)
        {
            token.ThrowIfCancellationRequested();
            switch (block.Kind)
            {
                case TextBlockKind.PartBoundary:
                    Flush(part);
                    break;
                case TextBlockKind.BlankLine:
                    Append(part, xhtml.BlankLine, TextBlockKind.BlankLine);
                    break;
                case TextBlockKind.Heading:
                    string id = EpubFormat.ChapterId(++chapterCount);
                    Append(part, xhtml.Render(block, id), TextBlockKind.Heading);
                    toc.Add(new(block.Text.Trim(), $"{EpubFormat.PartHref(partCount + 1)}#{id}"));
                    break;
                default:
                    WriteParagraph(part, block);
                    break;
            }
        }

        if (part.Length == 0 && partCount == 0)
            throw new InvalidDataException("본문이 없습니다. 빈 파일이나 공백만 있는 파일은 변환할 수 없습니다.");

        Flush(part);
        if (preamblePart > 0 || toc.Count == 0)
            toc.Insert(0, new("본문", EpubFormat.PartHref(Math.Max(preamblePart, 1))));
        return new(partCount, chapterCount, toc);
    }

    private void WriteParagraph(MemoryStream part, TextBlock block)
    {
        int maxPayload = options.MaxXhtmlBytes - envelopeBytes;
        int maxTextBytes = maxPayload - xhtml.ParagraphOverhead;
        string text = block.Text;
        if (text.Length <= maxTextBytes / 5 || XhtmlWriter.EscapedTextBytes(text) <= maxTextBytes)
        {
            Append(part, xhtml.Render(block), TextBlockKind.Paragraph);
            return;
        }

        warn($"{block.SourceLine}번째 줄이 XHTML 상한을 초과해 이어지는 문단으로 분할했습니다.");
        int offset = 0;
        while (offset < text.Length)
        {
            token.ThrowIfCancellationRequested();
            bool continuation = offset > 0;
            int capacity = maxPayload - (continuation ? xhtml.ContinuationOverhead : xhtml.ParagraphOverhead);
            int length = FindBreak(text.AsSpan(offset), capacity);
            if (length == 0)
                throw new InvalidDataException($"{block.SourceLine}번째 줄의 한 글자 묶음이 XHTML 분할 상한을 초과합니다.");

            var fragment = block with { Text = text.Substring(offset, length), IsContinuation = continuation };
            Append(part, xhtml.Render(fragment), TextBlockKind.Paragraph);
            offset += length;
        }
    }

    private int FindBreak(ReadOnlySpan<char> text, int capacity)
    {
        int consumed = 0;
        int sentence = 0;
        int whitespace = 0;
        int remaining = capacity;

        while (consumed < text.Length)
        {
            if ((consumed & 0xFFF) == 0)
                token.ThrowIfCancellationRequested();
            int length = StringInfo.GetNextTextElementLength(text[consumed..]);
            var element = text.Slice(consumed, length);
            remaining -= XhtmlWriter.EscapedTextBytes(element);
            if (remaining < 0)
                break;
            consumed += length;

            if (char.IsWhiteSpace(element[0]))
                whitespace = consumed;
            if (element[0] is '.' or '!' or '?' or '。' or '！' or '？' &&
                (consumed == text.Length || char.IsWhiteSpace(text[consumed])))
                sentence = consumed;
        }

        if (consumed == text.Length)
            return consumed;
        return sentence > 0 ? sentence : whitespace > 0 ? whitespace : consumed;
    }

    private void Append(MemoryStream part, ReadOnlySpan<byte> block, TextBlockKind kind)
    {
        if (block.Length + envelopeBytes > options.MaxXhtmlBytes)
            throw new InvalidDataException("XHTML 블록이 분할 상한을 초과합니다. 최대 분할 크기를 확인하세요.");

        if (part.Length > 0)
        {
            long nextSize = part.Length + block.Length + xhtml.Footer.Length;
            bool newChapter = kind == TextBlockKind.Heading && part.Length >= options.TargetXhtmlBytes / 2;
            bool reachedTarget = nextSize > options.TargetXhtmlBytes;
            if (nextSize > options.MaxXhtmlBytes ||
                (partHasText && (newChapter || (reachedTarget && kind != TextBlockKind.BlankLine && !partEndsInHeading))))
            {
                Flush(part);
            }
        }

        if (part.Length == 0)
            part.Write(xhtml.Header);
        part.Write(block);
        if (kind != TextBlockKind.BlankLine)
        {
            partHasText = true;
            partEndsInHeading = kind == TextBlockKind.Heading;
        }
        if (kind == TextBlockKind.Paragraph && chapterCount == 0 && preamblePart == 0)
            preamblePart = partCount + 1;
    }

    private void Flush(MemoryStream part)
    {
        if (part.Length == 0)
            return;
        token.ThrowIfCancellationRequested();
        part.Write(xhtml.Footer);
        if (part.Length > options.MaxXhtmlBytes)
            throw new InvalidDataException("직렬화한 XHTML 파트가 분할 상한을 초과합니다.");

        package.WritePart(++partCount, part.GetBuffer().AsSpan(0, checked((int)part.Length)));
        part.SetLength(0);
        partHasText = false;
        partEndsInHeading = false;
    }
}

internal sealed record TocEntry(string Title, string Href);
internal sealed record ContentIndex(int PartCount, int ChapterCount, IReadOnlyList<TocEntry> Toc);

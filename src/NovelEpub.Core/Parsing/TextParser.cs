using System.Xml;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Parsing;

internal static class TextParser
{
    internal static IEnumerable<TextBlock> Parse(
        IEnumerable<(string Text, long Number)> lines, ConversionOptions options, ChapterDetector chapters,
        Action<string> warn, CancellationToken token, ChapterOverrides? overrides = null, long? partialLine = null)
    {
        var blocks = Classify(lines, chapters, warn, token, overrides, partialLine);
        if ((options.Cleanup & ~TextCleanupRules.NormalizeParagraphSpacing) != TextCleanupRules.None)
            blocks = TextCleaner.Clean(blocks, options, token, partialLine);
        return ApplySpacing(blocks, options, token);
    }

    internal static IEnumerable<TextBlock> Classify(IEnumerable<(string Text, long Number)> lines,
        ChapterDetector chapters, Action<string> warn, CancellationToken token, ChapterOverrides? overrides,
        long? partialLine, ChapterOrder? review = null)
    {
        var order = review ?? new ChapterOrder();
        foreach (var (text, number, heading, sequence) in chapters.Scan(lines, token, warn, overrides, partialLine))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                XmlConvert.VerifyXmlChars(text);
            }
            catch (XmlException ex)
            {
                int column = Math.Max(ex.LinePosition, 1);
                int invalid = text[Math.Min(column - 1, text.Length - 1)];
                throw new InvalidDataException(
                    $"{number}번째 줄 {column}번째 문자의 U+{invalid:X4}는 XML 1.0에서 허용되지 않습니다.", ex);
            }

            var trimmed = text.AsSpan().Trim();
            if (heading && sequence is { } item) order.Add(number, item, text);
            yield return new(trimmed.IsEmpty ? TextBlockKind.BlankLine : heading ? TextBlockKind.Heading : TextBlockKind.Paragraph,
                text, number);
        }

        if (review == null)
            foreach (var check in order.Check(token))
                if (check.NeedsReview) warn(check.Warning);
    }

    private static IEnumerable<TextBlock> ApplySpacing(IEnumerable<TextBlock> blocks, ConversionOptions options,
        CancellationToken token)
    {
        long blankStart = 0;
        long blankCount = 0;
        TextBlockKind? previous = null;
        bool normalizeSpacing = options.Cleanup.HasFlag(TextCleanupRules.NormalizeParagraphSpacing);
        foreach (var block in blocks)
        {
            if (block.Kind == TextBlockKind.BlankLine)
            {
                if (blankCount == 0)
                    blankStart = block.SourceLine;
                blankCount++;
                continue;
            }

            if (normalizeSpacing && previous == TextBlockKind.Paragraph && block.Kind == TextBlockKind.Paragraph)
                yield return new(TextBlockKind.BlankLine, string.Empty, blankCount > 0 ? blankStart : block.SourceLine);
            else if (previous is not null || !options.TrimLeadingBlankLines)
            {
                foreach (var blank in BlankLines(blankStart, blankCount, options.BlankLines, token))
                    yield return blank;
            }

            blankCount = 0;
            previous = block.Kind;
            yield return block;
        }

        if (previous is not null && !options.TrimTrailingBlankLines)
        {
            foreach (var blank in BlankLines(blankStart, blankCount, options.BlankLines, token))
                yield return blank;
        }
    }

    private static IEnumerable<TextBlock> BlankLines(long start, long count, BlankLineMode mode, CancellationToken token)
    {
        long kept = mode switch
        {
            BlankLineMode.Preserve => count,
            BlankLineMode.Collapse => Math.Min(1, count),
            _ => 0
        };

        for (long index = 0; index < kept; index++)
        {
            token.ThrowIfCancellationRequested();
            yield return new(TextBlockKind.BlankLine, string.Empty, start + index);
        }
    }
}

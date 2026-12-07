namespace NovelEpub.Core.Models;

internal enum TextBlockKind { Paragraph, BlankLine, Heading, PartBoundary }

internal readonly record struct TextBlock(
    TextBlockKind Kind, string Text, long SourceLine, bool IsContinuation = false);

namespace NovelEpub.Core.Models;

public enum BlankLineMode { Preserve, Collapse, Remove }
public enum ChapterMode { Auto, Regex, Disabled }
public enum StylePreset { KoreanNovel, ReaderDefaults, PreserveWhitespace, Custom }

[Flags]
public enum TextCleanupRules
{
    None = 0,
    NormalizeQuotes = 1,
    JoinWrappedLines = 2,
    SplitDialogue = 4,
    TrimLeadingSpaces = 8,
    NormalizeParagraphSpacing = 16,
    SplitLongParagraphs = 32,
    All = NormalizeQuotes | JoinWrappedLines | SplitDialogue | TrimLeadingSpaces |
        NormalizeParagraphSpacing | SplitLongParagraphs
}

public sealed record ConversionOptions(
    string EncodingName = "auto",
    BlankLineMode BlankLines = BlankLineMode.Collapse,
    ChapterMode Chapters = ChapterMode.Auto,
    int TargetXhtmlBytes = 256 * 1024,
    int MaxXhtmlBytes = 512 * 1024)
{
    public const int DefaultParagraphLength = 240;
    public const int MinimumParagraphLength = 40;
    public const int MaximumParagraphLength = 4000;
    public TextCleanupRules Cleanup { get; init; }
    public int ParagraphLength { get; init; } = DefaultParagraphLength;
    public bool TrimLeadingBlankLines { get; init; }
    public bool TrimTrailingBlankLines { get; init; }
    public string? ChapterPattern { get; init; }
    public StylePreset Style { get; init; } = StylePreset.KoreanNovel;
    public string? CustomCss { get; init; }
    public decimal? ParagraphIndentEm { get; init; }
    public decimal? LineHeight { get; init; }
    public bool Overwrite { get; init; }
    public bool IncludeNcx { get; init; }
}

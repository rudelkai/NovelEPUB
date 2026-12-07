namespace NovelEpub.Core.Models;

public sealed record BookMetadata(string? Title = null, string? Author = null, string Language = "ko",
    string? Series = null, decimal? Volume = null);

public sealed record CoverOptions(string Path, bool IncludePage = true);

public sealed record ConversionJob(
    string InputPath,
    string OutputDirectory,
    ConversionOptions? Options = null,
    BookMetadata? Metadata = null,
    ChapterOverrides? Chapters = null,
    CoverOptions? Cover = null);

public sealed record MergeSource(string Path, string? EncodingName = null, string? Heading = null,
    ChapterOverrides? Chapters = null);

public sealed record MergeJob(
    IReadOnlyList<MergeSource> Sources,
    string OutputDirectory,
    string OutputName,
    ConversionOptions? Options = null,
    BookMetadata? Metadata = null,
    CoverOptions? Cover = null,
    bool IncludeFileHeadings = true);

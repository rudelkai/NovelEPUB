using NovelEpub.Core.Models;

namespace NovelEpub.Library;

public enum SourceStorage { Reference, ManagedCopy }
public enum Availability { Available, Missing, Inaccessible, Changed, Damaged, Removed }
public enum BookStatus
{
    Unconverted, Complete, SourceChanged, SettingsChanged, EpubMissing, SourceMissing,
    ExistingEpub, ReviewLink, Running, Failed, Cancelled, LinkedEpub
}
public enum BookFilter { All, Complete, Unconverted, Stale, Errors, EpubMissing, SourceMissing, Review, EpubOnly, Archived }
public enum BookSort { Title, Author, Series, Format, Status, Converted, Added, Size }
public enum ImportOutcome { Added, Duplicate, Revision, ChangedCandidate }
public sealed record ImportResult(string BookId, ImportOutcome Outcome, IReadOnlyList<string>? Candidates = null,
    bool ChangedAtKnownPath = false);
public sealed record BookRow(string Id, string Title, string Author, string Series, decimal? Volume, bool HasTxt,
    bool HasEpub, BookStatus Status, string? LastConvertedUtc, string AddedUtc, long SourceBytes, long EpubBytes,
    bool RecentFailure, bool AcceptedExisting);
public sealed record BookPage(int Count, IReadOnlyList<BookRow> Rows);
public sealed record LibraryFacets(IReadOnlyDictionary<BookFilter, int> Counts, IReadOnlyList<string> Tags,
    IReadOnlyList<string> Authors, IReadOnlyList<string> Series);
public sealed record SourceLocation(string Path, SourceStorage Storage, Availability Availability, long Bytes,
    long LastWriteTicks);
public sealed record SourceRevision(string Id, string Sha256, long Bytes, IReadOnlyList<SourceLocation> Locations);
public sealed record Edition(string Id, string Path, string Provenance, string? Key, string? SettingsHash,
    string? SourceSha256, string Sha256, long Bytes, long LastWriteTicks, Availability Availability,
    string CreatedUtc, string? Encoding, string? Preset, string? Warnings)
{
    internal EpubIntegrity? Integrity { get; init; }
    internal string FileHash => Integrity?.FileHash ?? Sha256;
}
public sealed record LibraryProfile(ConversionOptions Options, string? CoverPath = null, bool IncludeCoverPage = true,
    string? CoverSha256 = null, Dictionary<long, bool>? ChapterEdits = null, string? ChapterSourceSha256 = null,
    bool UseDefaultOptions = false)
{
    public LibraryProfile Effective(LibraryProfile defaults) =>
        UseDefaultOptions ? this with { Options = defaults.Options } : this;
    public ChapterOverrides? ChaptersFor(string sourceHash) =>
        ChapterSourceSha256 == sourceHash && ChapterEdits is { Count: > 0 } ? new(ChapterEdits) : null;
}
public sealed record BookDetails(string Id, BookMetadata Metadata, string Description, IReadOnlyList<string> Tags,
    SourceRevision? Source, IReadOnlyList<Edition> Editions, LibraryProfile? Override, string AddedUtc,
    bool Archived, bool AcceptedExisting, string? PreferredEditionId);
public sealed record JobHistory(string Id, string State, string StartedUtc, string? FinishedUtc, string? Message);
public sealed record LibraryProgress(string BookId, string State, ConversionProgress? Progress = null,
    string? Message = null);
public sealed record LibraryConversionResult(string State, string? Message = null, string? EditionId = null);
public sealed record ScanResult(IReadOnlyList<string> Files, IReadOnlyList<string> Errors);
public sealed record LinkCandidate(string BookId, string Title, string Format, string? EditionId, string? File);

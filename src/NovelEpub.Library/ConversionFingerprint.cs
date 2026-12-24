using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.Library;

public sealed record ConversionFingerprint(string SettingsHash, string Key, string OptionsJson)
{
    public const int EngineVersion = 3;

    // Versions 2 and 3 changed automatic chapter recognition only.
    internal static int VersionFor(ConversionOptions options) =>
        options.Chapters == ChapterMode.Auto ? EngineVersion : 1;

    public static ConversionFingerprint Create(string sourceHash, LibraryProfile profile, BookMetadata metadata,
        int? engineVersion = null) => Create(sourceHash, profile, metadata,
            EpubConverter.GetEffectiveStylesheet(profile.Options), engineVersion);

    internal static ConversionFingerprint Create(string sourceHash, LibraryProfile profile, BookMetadata metadata,
        string css, int? engineVersion = null)
    {
        var options = profile.Options;
        string json = JsonSerializer.Serialize(new
        {
            version = 1,
            encoding = options.EncodingName.Trim().ToLowerInvariant(),
            blankLines = (int)options.BlankLines,
            chapters = (int)options.Chapters,
            chapterPattern = options.Chapters == ChapterMode.Regex ? options.ChapterPattern : null,
            chapterEdits = profile.ChapterSourceSha256 == sourceHash && profile.ChapterEdits is { Count: > 0 } edits
                ? edits.OrderBy(item => item.Key).Select(item => new { line = item.Key, include = item.Value }).ToArray() : [],
            options.TargetXhtmlBytes,
            options.MaxXhtmlBytes,
            cleanup = (int)options.Cleanup,
            paragraphLength = options.Cleanup.HasFlag(TextCleanupRules.SplitLongParagraphs) ? options.ParagraphLength : 0,
            options.TrimLeadingBlankLines,
            options.TrimTrailingBlankLines,
            options.IncludeNcx,
            css,
            title = metadata.Title,
            author = string.IsNullOrWhiteSpace(metadata.Author) ? null : metadata.Author,
            language = metadata.Language,
            series = string.IsNullOrWhiteSpace(metadata.Series) ? null : metadata.Series.Trim(),
            volume = metadata.Volume?.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
            coverSha256 = profile.CoverSha256,
            coverPage = profile.CoverSha256 is not null && profile.IncludeCoverPage
        });
        string settingsHash = Hash(json);
        return new(settingsHash, Hash(JsonSerializer.Serialize(new
        {
            sourceSha256 = sourceHash, settingsHash, engineCompatibilityVersion = engineVersion ?? VersionFor(options)
        })), json);
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

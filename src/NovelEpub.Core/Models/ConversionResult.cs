using NovelEpub.Core.Input;

namespace NovelEpub.Core.Models;

public enum ConversionStatus { Succeeded, Failed, Cancelled }
public enum ConversionStage { DetectingEncoding, Converting, Validating, Completed }

public sealed record ConversionProgress(ConversionStage Stage, long InputBytesRead, long InputBytes);

public sealed record ConversionResult(
    ConversionStatus Status,
    string? OutputPath,
    string? Error,
    EncodingDetectionResult? Encoding,
    IReadOnlyList<string> Warnings,
    long InputBytes,
    long OutputBytes,
    int PartCount,
    int ChapterCount)
{
    public IReadOnlyList<SourceEncoding> SourceEncodings { get; init; } = [];
}

public sealed record SourceEncoding(string Path, EncodingDetectionResult Encoding);

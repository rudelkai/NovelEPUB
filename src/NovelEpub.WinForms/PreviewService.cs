using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

internal static class PreviewService
{
    internal static Task<TextPreview> ReadAsync(string path, ConversionOptions options, ChapterOverrides? chapters,
        CancellationToken token) => Task.Run(() => TextPreviewReader.Read(path, options, chapters, token), token);

    internal static string EncodingText(EncodingDetectionResult encoding, bool preview = false)
    {
        string name = encoding.EncodingName?.ToUpperInvariant() ?? "직접 선택";
        string label = encoding.Confidence switch
        {
            EncodingConfidence.Manual => "수동",
            EncodingConfidence.ByteOrderMark => "BOM",
            EncodingConfidence.LegacyGuess => preview ? "미리보기 추정" : "호환 추정",
            EncodingConfidence.Utf8Compatible => preview ? "미리보기 후보" : "유효",
            _ => string.Empty
        };
        return label.Length > 0 ? $"{name} · {label}" : name;
    }
}

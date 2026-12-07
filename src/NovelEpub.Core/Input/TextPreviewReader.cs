using System.Text;
using NovelEpub.Core.Models;
using NovelEpub.Core.Parsing;

namespace NovelEpub.Core.Input;

public sealed record PreviewBlock(string Text, long Line, bool IsBlank, bool IsHeading);
public sealed record TextPreview(string Source, IReadOnlyList<PreviewBlock> Blocks,
    EncodingDetectionResult Encoding, bool Truncated, IReadOnlyList<string> Warnings, string? Error = null);

public static class TextPreviewReader
{
    public const int LineLimit = 160;
    public const int CharacterLimit = 32 * 1024;
    private const int ProbeLimit = 128 * 1024;

    public static TextPreview Read(string path, ConversionOptions options, ChapterOverrides? overrides = null,
        CancellationToken cancellationToken = default)
    {
        var token = cancellationToken;
        using var input = TextSource.Open(path);
        token.ThrowIfCancellationRequested();
        var probe = new byte[(int)Math.Min(ProbeLimit, input.Length)];
        int count = input.ReadAtLeast(probe, probe.Length, false);
        bool complete = count == input.Length;
        using var sample = new MemoryStream(probe, 0, count, writable: false);
        var detection = EncodingDetector.Detect(sample, options.EncodingName, token, complete: complete);
        var result = detection.Result;
        if (detection.Encoding is null)
            return new(string.Empty, [], result, !complete, [], result.Message);
        var warnings = new List<string>();
        if (result.Message is { } warning)
            warnings.Add(warning);

        input.Position = detection.BomLength;
        using var reader = new StreamReader(input, detection.Encoding, detectEncodingFromByteOrderMarks: false);
        var text = new char[CharacterLimit + 2];
        var lines = new List<(string Text, long Number)>();
        int length = 0;
        string source = string.Empty;
        bool truncated = false;
        try
        {
            while (length < text.Length)
            {
                token.ThrowIfCancellationRequested();
                int n = reader.Read(text, length, Math.Min(8192, text.Length - length));
                if (n == 0)
                    break;
                length += n;
            }

            int limit = Math.Min(length, CharacterLimit);
            if (limit > 0 && char.IsHighSurrogate(text[limit - 1]))
                limit--;
            int position = 0;
            long? partialLine = null;
            while (position < limit && lines.Count < LineLimit)
            {
                int end = text.AsSpan(position, limit - position).IndexOfAny('\r', '\n');
                int lineLength = end < 0 ? limit - position : end;
                lines.Add((new string(text, position, lineLength), lines.Count + 1));
                position += lineLength;
                if (end < 0)
                {
                    if (position < length && text[position] is not ('\r' or '\n'))
                        partialLine = lines.Count;
                    break;
                }
                if (text[position++] == '\r' && position < limit && text[position] == '\n')
                    position++;
            }

            truncated = position < length;
            source = new string(text, 0, position);
            var parseOptions = truncated ? options with { TrimTrailingBlankLines = false } : options;
            var blocks = TextParser.Parse(lines, parseOptions, new ChapterDetector(options), warnings.Add, token,
                    overrides, partialLine)
                .Select(block => new PreviewBlock(block.Text, block.SourceLine,
                    block.Kind == TextBlockKind.BlankLine, block.Kind == TextBlockKind.Heading)).ToArray();
            return new(source, blocks, result, truncated, warnings);
        }
        catch (DecoderFallbackException)
        {
            return new(source, [], result, truncated, warnings, "미리보기 구간에 읽을 수 없는 바이트가 있습니다.");
        }
        catch (InvalidDataException ex)
        {
            return new(source, [], result, truncated, warnings, ex.Message);
        }
    }
}

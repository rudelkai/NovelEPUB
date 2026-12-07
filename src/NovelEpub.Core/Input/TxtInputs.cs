using System.Text;
using NovelEpub.Core.Models;
using NovelEpub.Core.Parsing;

namespace NovelEpub.Core.Input;

internal sealed record TxtInput(MergeSource Source, long Size, DateTime WriteTime)
{
    internal string Path => Source.Path;
    internal string Filename => System.IO.Path.GetFileName(Path);

    internal static TxtInput Inspect(MergeSource source)
    {
        string path = System.IO.Path.GetFullPath(source.Path);
        if (!System.IO.Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("TXT 파일만 변환할 수 있습니다.");
        using var file = TextSource.Open(path);
        return new(source with { Path = path }, file.Length, File.GetLastWriteTimeUtc(file.SafeFileHandle));
    }

    internal FileStream Open()
    {
        var file = TextSource.Open(Path);
        if (file.Length == Size && File.GetLastWriteTimeUtc(file.SafeFileHandle) == WriteTime)
            return file;
        file.Dispose();
        throw new InvalidDataException($"변환 중 원본 파일이 변경됐습니다. ({Filename})");
    }

    internal static IEnumerable<TextBlock> Read(
        IReadOnlyList<(TxtInput Input, EncodingDetector.Detection Detection)> files, ConversionOptions options,
        bool addHeadings, Action<string> warn, Action<long> report, CancellationToken token)
    {
        bool multiple = files.Count > 1;
        long offset = 0;
        for (int index = 0; index < files.Count; index++)
        {
            var (input, detection) = files[index];
            using var file = input.Open();
            string prefix = multiple ? $"[{input.Filename}] " : string.Empty;
            Action<string> inputWarning = message => warn(prefix + message);
            var chapters = new ChapterDetector(options);
            var lines = TextSource.ReadLines(file, detection, token, bytes => report(offset + bytes));
            using var blocks = TextParser.Parse(lines, options, chapters, inputWarning, token, input.Source.Chapters)
                .GetEnumerator();

            if (index > 0)
                yield return new(TextBlockKind.PartBoundary, string.Empty, 0);
            bool hasText = false;
            while (Advance(blocks, detection.Result.EncodingName, prefix))
            {
                var block = blocks.Current;
                if (!hasText && block.Kind != TextBlockKind.BlankLine)
                {
                    hasText = true;
                    if (multiple && addHeadings)
                    {
                        string heading = string.IsNullOrWhiteSpace(input.Source.Heading)
                            ? System.IO.Path.GetFileNameWithoutExtension(input.Path)
                            : input.Source.Heading.Trim();
                        if (string.IsNullOrWhiteSpace(heading)) heading = "본문";
                        if (!heading.Equals(block.Text.Trim(), StringComparison.Ordinal))
                            yield return new(TextBlockKind.Heading, heading, 0);
                        else
                            block = block with { Kind = TextBlockKind.Heading };
                    }
                }
                yield return block;
            }

            if (!hasText)
                throw new InvalidDataException($"{prefix}본문이 없습니다. 빈 파일이나 공백만 있는 파일은 변환할 수 없습니다.");
            offset += input.Size;
            report(offset);
        }
    }

    private static bool Advance(IEnumerator<TextBlock> blocks, string? encoding, string prefix)
    {
        try { return blocks.MoveNext(); }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"{prefix}선택한 인코딩({encoding})으로 읽을 수 없는 바이트가 있습니다. 인코딩을 확인하세요.", ex);
        }
        catch (InvalidDataException ex) when (prefix.Length != 0)
        {
            throw new InvalidDataException(prefix + ex.Message, ex);
        }
    }
}

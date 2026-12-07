using NovelEpub.Core.Models;
using NovelEpub.Core.Parsing;

namespace NovelEpub.Core.Input;

public readonly record struct CleanupComparisonRow(string? Original, string? Result)
{
    public bool Changed => !string.Equals(Original, Result, StringComparison.Ordinal);
}

public sealed record TextCleanupComparison(IReadOnlyList<CleanupComparisonRow> Rows, IReadOnlyList<int> ChangeStarts)
{
    public static TextCleanupComparison Read(string path, ConversionOptions options, ChapterOverrides? chapters = null,
        CancellationToken cancellationToken = default)
    {
        var token = cancellationToken;
        token.ThrowIfCancellationRequested();
        TextCleaner.Validate(options);
        var input = TxtInput.Inspect(new(path));
        using var file = input.Open();
        var detection = EncodingDetector.Detect(file, options.EncodingName, token);
        if (detection.Encoding is null)
            throw new InvalidDataException(detection.Result.Message);
        if (detection.Encoding.CodePage == 51949)
            EncodingDetector.ValidateEucKr(file, token);

        var originals = new Queue<string>();
        var rows = new List<CleanupComparisonRow>();
        var changes = new List<int>();

        IEnumerable<(string Text, long Number)> CaptureOriginals()
        {
            foreach (var line in TextSource.ReadLines(file, detection, token, null))
            {
                originals.Enqueue(line.Text);
                yield return line;
            }
        }

        void Add(string? original, string? result)
        {
            var row = new CleanupComparisonRow(original, result);
            if (row.Changed && (rows.Count == 0 || !rows[^1].Changed))
                changes.Add(rows.Count);
            rows.Add(row);
        }

        using var blocks = TextParser.Parse(CaptureOriginals(), options, new ChapterDetector(options), _ => { },
            token, chapters).GetEnumerator();
        bool hasBlock = blocks.MoveNext();
        // The parser preserves source order. A joined line has no output of its own,
        // and split paragraphs can produce several blocks from a single source line.
        for (long line = 1; originals.TryDequeue(out string? original); line++)
        {
            token.ThrowIfCancellationRequested();
            bool paired = false;
            while (hasBlock && blocks.Current.SourceLine == line)
            {
                var block = blocks.Current;
                bool blank = block.Kind == TextBlockKind.BlankLine;
                bool matchOriginal = !paired && (!blank || string.IsNullOrWhiteSpace(original));
                Add(matchOriginal ? original : null, blank ? string.Empty : block.Text);
                paired |= matchOriginal;
                hasBlock = blocks.MoveNext();
            }
            if (!paired)
                Add(original, null);
        }
        return new(rows.AsReadOnly(), changes.AsReadOnly());
    }
}

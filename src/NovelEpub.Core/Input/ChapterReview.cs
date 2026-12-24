using NovelEpub.Core.Models;
using NovelEpub.Core.Parsing;

namespace NovelEpub.Core.Input;

public sealed record ChapterCheck(long Line, string Section, string Unit, int Number,
    long? PreviousLine, int? PreviousNumber, string? PreviousUnit, long? DuplicateLine, int? MissingFrom,
    bool Continuation, bool Restart, long? DisplacedLine)
{
    public int MissingCount => MissingFrom is { } start ? Number - start : 0;
    public bool Reversed => !Restart && Number < PreviousNumber;
    public bool NeedsReview => MissingFrom != null || DuplicateLine != null ||
        (!Continuation && PreviousNumber is { } previous && Number != (long)previous + 1);

    public string Status => Restart ? "재시작 확인" : Continuation ? "분할 연속" :
        DuplicateLine != null ? (Reversed ? "역순·중복" : "번호 중복") :
        Reversed ? (MissingFrom != null ? "역순·누락 의심" : "역순") :
        MissingFrom != null ? "누락 의심" :
        PreviousNumber == null ? "시작" : NeedsReview ? "순서 확인" : "연속";

    private string Label(int number, string? unit = null) => (unit ?? Unit) == "chapter" ? $"Chapter {number}" : $"{number}{unit ?? Unit}";

    public string Detail
    {
        get
        {
            var parts = new List<string>();
            if (Section.Length > 0) parts.Add(Section);
            if (PreviousNumber is { } previous)
                parts.Add($"{PreviousLine:N0}줄 {Label(previous, PreviousUnit)} → {Label(Number)}");
            else parts.Add(Label(Number));
            if (Restart) parts.Add("1부터 다시 시작하는 구간");
            if (DuplicateLine is { } first) parts.Add($"{first:N0}줄과 같은 번호");
            if (MissingFrom is { } start)
                parts.Add((MissingCount == 1 ? Label(start) : $"{Label(start)}~{Label(Number - 1)}") +
                    $" 미감지 ({MissingCount:N0}개)");
            else if (DisplacedLine is { } other)
                parts.Add($"{Number - 1}번은 {other:N0}줄에 있음");
            return string.Join(" · ", parts);
        }
    }

    internal string Warning => $"{Line}번째 줄 챕터 번호 검증 · {Status}" +
        (PreviousNumber is { } previous ? $" ({previous} → {Number})" : "") + $" · {Detail}";
}

public sealed record ChapterCandidate(long Line, string Title, bool Included, bool? Decision, ChapterCheck? Check)
{
    public BodyComparison Body { get; init; }
    public long BodyCharacters { get; init; }
    public long BodyLines { get; init; }
    public ChapterGapEstimate? Gap { get; init; }
    internal IReadOnlyList<ChapterTextClue>? Clues { get; init; }
}

public sealed record ChapterReview(IReadOnlyList<ChapterCandidate> Rows, long Lines)
{
    public static ChapterReview Read(string path, ConversionOptions options, ChapterOverrides? overrides = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var file = TextSource.Open(path);
        var detection = EncodingDetector.Detect(file, options.EncodingName, token);
        if (detection.Encoding == null) throw new InvalidDataException(detection.Result.Message);
        if (detection.Encoding.CodePage == 51949) EncodingDetector.ValidateEucKr(file, token);

        var order = new ChapterOrder();
        using var bodies = new ChapterBodies();
        var rows = new List<ChapterCandidate>();
        var lines = TextSource.ReadLines(file, detection, token, null);
        long count = 0;
        foreach (var block in TextParser.Classify(lines, new ChapterDetector(options), _ => { }, token,
                     overrides, null, order))
        {
            count = block.SourceLine;
            var decision = overrides?.ForLine(count);
            bool included = block.Kind == TextBlockKind.Heading;
            if (included) bodies.Begin(count);
            else bodies.Append(block.Text, count, decision == false);
            if (!included && decision == null) continue;
            string title = block.Text.Length > 160 ? block.Text[..160] + "…" : block.Text;
            rows.Add(new(count, title, included, decision, null));
        }

        bodies.Begin(0);
        var checks = order.Check(token).ToDictionary(check => check.Line);
        for (int i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            if (!row.Included) continue;
            checks.TryGetValue(row.Line, out var check);
            rows[i] = row with
            {
                Check = check, BodyCharacters = bodies.Characters(row.Line), BodyLines = bodies.Lines(row.Line),
                Clues = bodies.Clues(row.Line),
                Body = check == null ? BodyComparison.NotCompared : bodies.Compare(check)
            };
        }
        if (checks.Values.Any(c => c.MissingFrom != null))
        {
            // Manually excluded lines are part of the body. Unnumbered headings are still boundaries.
            var headings = rows.Where(r => r.Included).ToArray();
            int index = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                if (!rows[i].Included) continue;
                if (rows[i].Check?.MissingFrom != null)
                {
                    token.ThrowIfCancellationRequested();
                    rows[i] = rows[i] with { Gap = ChapterGapEstimate.Measure(headings, index) };
                }
                index++;
            }
        }
        return new(rows, count);
    }
}

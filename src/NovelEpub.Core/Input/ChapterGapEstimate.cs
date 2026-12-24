namespace NovelEpub.Core.Input;

public enum GapKind { Uncertain, HeadingMissing, BodyMissing, Numbering }

/// <summary>Local length evidence for a number gap. It never changes a heading or its warning.</summary>
public sealed partial record ChapterGapEstimate(GapKind Kind, string Reason, long? Characters = null,
    int BeforeCount = 0, int AfterCount = 0, double? MedianCharacters = null)
{
    public string Basis { get; init; } = "주변 분량";
    public double? Ratio => Characters / MedianCharacters;
    public string Label => Kind switch
    {
        GapKind.HeadingMissing => "제목 누락 추정",
        GapKind.BodyMissing => "본문 누락 의심",
        GapKind.Numbering => "번호·인식 의심",
        _ => "판단 보류"
    };

    public string Detail
    {
        get
        {
            if (Characters == null) return Reason;
            string size = $"구간 {Characters:N0}자";
            if (MedianCharacters != null)
                size += $" · 주변 중앙값 {MedianCharacters:N0}자 · {Ratio:N2}배";
            if (BeforeCount + AfterCount > 0) size += $" (앞 {BeforeCount}회, 뒤 {AfterCount}회)";
            return Reason + Environment.NewLine + size;
        }
    }

    // With 12 → 14, the text AFTER 12 and BEFORE 14 holds either one or two episodes.
    // Never include that text in the baseline. The text after 14 is a possible sample.
    internal static ChapterGapEstimate Measure(IReadOnlyList<ChapterCandidate> headings, int index)
    {
        var local = MeasureLocal(headings, index);
        if (local.Kind != GapKind.Uncertain || index == 0) return local;
        return local.ReviewContext(headings, index);
    }

    private static ChapterGapEstimate MeasureLocal(IReadOnlyList<ChapterCandidate> headings, int index)
    {
        var gap = headings[index].Check!;
        if (index == 0 || !SameRun(headings[index - 1].Check, gap) ||
            gap.PreviousNumber != gap.MissingFrom - 1)
            return new(GapKind.Uncertain, "번호 순서나 구간 경계가 불분명합니다.") { Basis = "구간 경계" };

        var left = headings[index - 1];
        long size = left.BodyCharacters;
        if (!Usable(left.Check!) || (index + 1 < headings.Count &&
            headings[index + 1].Check is { } next && SameRun(gap, next) && !Usable(next)))
            return new(GapKind.Uncertain, "인접한 중복·역순·분할 번호를 먼저 확인하세요.", size) { Basis = "인접 번호" };
        if (size == 0) return new(GapKind.Uncertain, "두 제목 사이에 본문이 없습니다.", size) { Basis = "빈 본문" };

        var before = Sample(headings, index - 2, -1);
        var after = Sample(headings, index, 1);
        if (before.Count < 2 || after.Count < 2)
            return new(GapKind.Uncertain, "앞뒤에 각각 비교 가능한 회차가 2개 이상 필요합니다.",
                size, before.Count, after.Count) { Basis = "표본 부족" };

        var values = before.Concat(after).ToArray();
        double median = Median(values);
        ChapterGapEstimate Estimate(GapKind kind, string reason) =>
            new(kind, reason, size, before.Count, after.Count, median);

        // Robust to a single abnormally long episode, but reject erratic lengths and changes in format.
        if (median < 200)
            return Estimate(GapKind.Uncertain, "주변 본문이 너무 짧아 비교하기 어렵습니다.") with { Basis = "짧은 본문" };
        if (Median(values.Select(n => Math.Abs(n - median))) > 0.20 * median ||
            Math.Abs(Median(before) - Median(after)) > 0.35 * median)
            return Estimate(GapKind.Uncertain, "주변 회차의 분량 차이가 큽니다.") with { Basis = "분량 편차" };

        double ratio = size / median;
        long expected = (long)gap.MissingCount + 1;
        if (ratio is >= 0.65 and <= 1.35)
            return Estimate(GapKind.BodyMissing, "약 1회분입니다. 번호 오기일 수도 있습니다.");
        // Even for a large gap, avoid accepting a whole missing episode as rounding error.
        if (Math.Abs(ratio - expected) <= Math.Min(0.45, 0.20 * expected))
            return Estimate(GapKind.HeadingMissing, $"예상 분량인 {expected:N0}회분에 가깝습니다.");
        string reason = ratio < 0.65 ? "한 회보다도 짧아 본문 일부만 남았는지 확인이 필요합니다." :
            ratio > expected ? $"예상 {expected:N0}회분보다 깁니다. 합본·추가 본문 여부를 확인하세요." :
            $"한 회보다 길지만 예상 {expected:N0}회분에는 못 미칩니다.";
        return Estimate(GapKind.Uncertain, reason) with { Basis = ratio > expected ? "분량 초과" : "분량 미달" };
    }

    private static bool SameRun(ChapterCheck? first, ChapterCheck? second) =>
        first != null && second != null && first.Section == second.Section && first.Unit == second.Unit &&
        first.Line == second.PreviousLine && !second.Restart;

    private static bool Usable(ChapterCheck check) => !check.Continuation && !check.Reversed &&
        check.DuplicateLine == null && check.DisplacedLine == null && !check.Restart;

    private static List<double> Sample(IReadOnlyList<ChapterCandidate> headings, int index, int direction,
        bool extended = false, List<double>? lineCounts = null)
    {
        int limit = extended ? 12 : 5;
        int window = extended ? 30 : 9;
        var lengths = new List<double>(limit);
        for (int i = 0; i < window && lengths.Count < limit && index >= 0 && index + 1 < headings.Count; i++, index += direction)
        {
            var row = headings[index];
            var next = headings[index + 1].Check;
            if (row.Check is not { } current || next == null ||
                !(SameRun(current, next) || extended && LinkedUnits(current, next))) break;
            if (Usable(current) && !next.NeedsReview && !next.Continuation &&
                next.Number == (long)current.Number + 1 && row.BodyCharacters > 0)
            {
                lengths.Add(row.BodyCharacters);
                lineCounts?.Add(row.BodyLines);
            }
        }
        return lengths;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }
}

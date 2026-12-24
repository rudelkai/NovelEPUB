using System.Text.RegularExpressions;

namespace NovelEpub.Core.Input;

public sealed partial record ChapterGapEstimate
{
    private ChapterGapEstimate ReviewContext(IReadOnlyList<ChapterCandidate> rows, int i)
    {
        var gap = rows[i].Check!;
        var left = rows[i - 1];
        if (gap.Unit == "권")
            return this with { Basis = "권 경계", Reason = "권 번호는 장·화 분량으로 비교할 수 없습니다. 권 표기와 분권 위치를 확인하세요." };

        if (CheckNumbering(rows, i, gap) is { } numbering) return numbering;
        if (gap.Reversed)
            return this with { Basis = "역순", Reason = "앞 번호가 더 큽니다. 원문 순서와 번호 순서가 다릅니다." };
        if (left.Check is not { } prior || prior.Section != gap.Section)
            return this with { Basis = "구간 전환", Reason = "권·부가 바뀌거나 번호 없는 제목이 끼어 있습니다." };
        if (prior.Number != gap.MissingFrom - 1 || !(SameRun(prior, gap) || LinkedUnits(prior, gap)))
            return prior.Unit != gap.Unit
                ? this with { Basis = "단위 전환", Reason = "단위가 바뀌어 비어 있는 번호의 시작점을 확인하기 어렵습니다." }
                : this with { Basis = "번호 혼재", Reason = "다른 위치의 번호가 섞여 미감지 범위와 실제 앞뒤 제목이 맞지 않습니다." };

        if (InspectClues(left, gap) is { } evidence) return evidence;
        if (CheckRepeat(rows, i, gap) is { } repeat) return repeat;
        if (left.BodyCharacters == 0 || !Usable(prior) || (i + 1 < rows.Count &&
            rows[i + 1].Check is { } next && (SameRun(gap, next) || LinkedUnits(gap, next)) && !Usable(next)))
            return this;

        return WiderComparison(rows, i, gap);
    }

    // Only follow a change of unit when ChapterOrder already linked the two physical neighbours.
    private static bool LinkedUnits(ChapterCheck a, ChapterCheck b) =>
        a.Section == b.Section && a.Line == b.PreviousLine && !b.Restart &&
        a.Unit is "장" or "화" && b.Unit is "장" or "화";

    private ChapterGapEstimate? InspectClues(ChapterCandidate left, ChapterCheck gap)
    {
        if (left.Clues is not { Count: > 0 and <= ChapterTextClue.Limit } clues ||
            gap.Unit is not ("장" or "화" or "회")) return null;
        int found = 0;
        long first = 0, end = 0;
        foreach (var clue in clues)
        {
            if (clue.Number < gap.MissingFrom || clue.Number >= gap.Number) continue;
            if (clue.Unit == '\0' ? gap.MissingCount < 2 :
                clue.Unit != gap.Unit[0] && (clue.Unit == '회' || gap.Unit == "회")) continue;
            if (clue.Number != gap.MissingFrom + found || clue.Offset - end < 200)
                return this with { Basis = "제목 단서 불충분", Reason = $"{clue.Line:N0}줄의 번호가 있지만 순서나 본문 경계가 불분명합니다." };
            if (first == 0) first = clue.Line;
            end = clue.Offset + clue.Length;
            found++;
        }
        if (found == 0) return null;
        if (found != gap.MissingCount || left.BodyCharacters - end < 200)
            return this with { Basis = "제목 단서 불충분", Reason = $"{first:N0}줄부터 번호 일부만 확인되거나 뒤 본문이 짧습니다." };
        return this with
        {
            Kind = GapKind.HeadingMissing, Basis = "원문 제목 단서", Characters = left.BodyCharacters,
            Reason = $"{first:N0}줄부터 미감지 번호 {found}개가 본문을 사이에 두고 원문에 순서대로 나옵니다."
        };
    }

    private ChapterGapEstimate WiderComparison(IReadOnlyList<ChapterCandidate> rows, int i, ChapterCheck gap)
    {
        var earlierLines = new List<double>();
        var laterLines = new List<double>();
        var before = Sample(rows, i - 2, -1, extended: true, earlierLines);
        var after = Sample(rows, i, 1, extended: true, laterLines);
        if (before.Count == 0 || after.Count == 0 || before.Count + after.Count < 8) return this;
        double median = StableMedian(before, after);
        if (median == 0)
            return MedianCharacters != null ? this :
                this with { Basis = "분량 편차", Reason = "범위를 넓혀도 앞뒤 회차의 분량이 일정하지 않습니다.",
                    Characters = rows[i - 1].BodyCharacters, BeforeCount = before.Count, AfterCount = after.Count };
        long size = rows[i - 1].BodyCharacters;
        double ratio = size / median;
        long expected = (long)gap.MissingCount + 1;
        // A larger sample must support a clear match. Never round away a full missing episode.
        bool body = ratio is >= 0.78 and <= 1.22;
        bool heading = ratio >= expected - Math.Min(0.45, expected * 0.15) &&
                       ratio <= expected + Math.Min(0.35 * Math.Sqrt(expected), expected * 0.18);
        if (!body && !heading)
        {
            // A long chapter alone is weak evidence. Also compare nonblank lines against the same samples.
            if (before.Count >= 2 && after.Count >= 2 && before.Count + after.Count >= 12)
            {
                double lineMedian = StableMedian(earlierLines, laterLines, 20);
                long lines = rows[i - 1].BodyLines;
                if (lineMedian > 0 && ratio >= expected - 0.55 && ratio <= expected * 1.35 &&
                    Math.Abs(lines / lineMedian - expected) <= 0.4 &&
                    size >= Math.Max(before.Max(), after.Max()) * 1.25)
                    return new ChapterGapEstimate(GapKind.HeadingMissing,
                        $"빈 줄 제외 {lines:N0}줄 · 주변 중앙값 {lineMedian:N0}줄의 {lines / lineMedian:N2}배로 예상 {expected:N0}회분과 비슷합니다.",
                        size, before.Count, after.Count, median) { Basis = "본문 줄 수 대조" };
            }
            if (MedianCharacters != null) return this;
            return new ChapterGapEstimate(GapKind.Uncertain, $"범위를 넓혀도 1회분과 예상 {expected:N0}회분 어느 쪽에도 가깝지 않습니다.",
                size, before.Count, after.Count, median) { Basis = ratio > expected ? "분량 초과" : "분량 미달" };
        }
        return new ChapterGapEstimate(body ? GapKind.BodyMissing : GapKind.HeadingMissing,
            body ? "비교 범위를 넓혀도 약 1회분입니다. 번호 오기일 수 있습니다." :
                $"주변 {before.Count + after.Count}회와 비교하면 예상 {expected:N0}회분에 가깝습니다.",
            size, before.Count, after.Count, median) { Basis = "확장 분량 비교" };
    }

    private static double StableMedian(List<double> before, List<double> after, double minimum = 200)
    {
        var sample = before.Concat(after).ToArray();
        double median = Median(sample);
        if (median < minimum || Math.Abs(Median(before) - Median(after)) > median * 0.25 ||
            Median(sample.Select(n => Math.Abs(n - median))) > median * 0.16 ||
            sample.Count(n => Math.Abs(n - median) <= 0.35 * median) < sample.Length * 0.75) return 0;
        return median;
    }

    [GeneratedRegex(@"[(（]\s*(?:제\s*)?(?<number>[0-9]{1,7})\s*(?<unit>장|화|회)\s*[)）]", RegexOptions.CultureInvariant, 100)]
    private static partial Regex TotalNumber();

    [GeneratedRegex(@"(?:[0-9],[0-9]{3}\s*[장회]|[0-9]장\s*수심|[0-9]회\s*(?:기회|연재분)|제\s*[0-9]+회.{0,24}(?:시상식|위크))",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex QuantityOrEvent();

    private ChapterGapEstimate? CheckNumbering(IReadOnlyList<ChapterCandidate> rows, int i, ChapterCheck gap)
    {
        int count = gap.MissingCount;
        int start = i - count - 1;
        // Require every missing number in physical order, not just a nearby number in another series.
        if (count <= 1024 && start >= 0 && rows[start].Check is { } anchor &&
            anchor.Number == gap.MissingFrom - 1 && anchor.Section == gap.Section && anchor.Unit == gap.Unit)
        {
            bool switched = anchor.Line == gap.PreviousLine && gap.Unit is "화" or "장" or "회" or "chapter";
            bool parallel = count <= 16;
            int total = -1;
            string unit = "";
            for (int j = start; j <= i && (switched || parallel); j++)
            {
                var row = rows[j];
                if (row.Check is not { } current || current.Section != gap.Section || current.Restart ||
                    current.Continuation || j < i && row.BodyCharacters < 200) return null;
                if (j > start && j < i)
                    switched &= current.Unit != gap.Unit && current.Unit is "화" or "장" or "회" or "chapter" &&
                        current.Number == (long)anchor.Number + (j - start);
                if (!parallel) continue;
                var match = TotalNumber().Match(row.Title);
                if (current.Unit != gap.Unit || !int.TryParse(match.Groups["number"].ValueSpan, out var n) ||
                    j > start && (n != total + 1 || match.Groups["unit"].Value != unit)) parallel = false;
                else { total = n; unit = match.Groups["unit"].Value; }
            }
            if (switched)
                return this with { Kind = GapKind.Numbering, Basis = "단위 혼용", Reason = $"미감지 번호 {count}개가 {rows[start + 1].Line:N0}줄부터 다른 단위로 모두 이어집니다." };
            if (parallel)
                return this with { Kind = GapKind.Numbering, Basis = "통산 번호 연속", Reason = $"괄호 속 통산 번호는 {total - count - 1}{unit}부터 {total}{unit}까지 연속입니다." };
        }

        // A counter can interrupt consecutive headings. A short or empty chapter alone proves nothing.
        bool counter = QuantityOrEvent().IsMatch(rows[i].Title);
        if (rows[i].Decision == null && (counter || rows[i].BodyCharacters == 0))
        {
            for (int j = Math.Max(0, i - 2); j < i; j++)
            {
                if (rows[j].Check is not { } a || a.Section != gap.Section ||
                    !counter && gap.Number <= Math.Max(100, 3L * a.Number)) continue;
                for (int end = i + 1; end <= j + 3 && end < rows.Count; end++)
                {
                    if (rows[end].Check is not { } z || z.Section != a.Section || z.Unit != a.Unit ||
                        z.Number != (long)a.Number + 1 || gap.Number == z.Number) continue;
                    if (end - j == 3)
                    {
                        var other = rows[i == j + 1 ? i + 1 : j + 1];
                        if (other.Decision != null || other.Check?.Section != gap.Section ||
                            !QuantityOrEvent().IsMatch(other.Title)) continue;
                    }
                    string hint = counter ? "수량·행사명" : "본문 없는 큰 번호";
                    return this with { Kind = GapKind.Numbering, Basis = "제목 오인 단서",
                        Reason = $"{a.Number}{a.Unit} → {z.Number}{z.Unit} 사이의 {hint} 표기를 확인하세요." };
                }
            }
        }
        return null;
    }

    private ChapterGapEstimate? CheckRepeat(IReadOnlyList<ChapterCandidate> rows, int i, ChapterCheck gap)
    {
        if (gap.MissingCount != 1) return null;
        // n, n, n+2 or n, n+2, n+2. Require two distinct full bodies for the repeated number.
        bool early = i >= 2 && rows[i - 1].Check!.DuplicateLine == rows[i - 2].Line;
        int repeated = early ? i - 1 : i + 1;
        int start = early ? i - 2 : i - 1;
        int end = start + 2;
        if (start < 1 || end + 1 >= rows.Count || rows[repeated].Check?.DuplicateLine != rows[repeated - 1].Line ||
            rows[repeated].Body != BodyComparison.Different) return null;
        for (int j = start - 1; j <= end + 1; j++)
        {
            if (rows[j].Check is not { } c || c.Section != gap.Section || c.Unit != gap.Unit ||
                c.Continuation || c.Restart || c.Reversed || c.DisplacedLine != null) return null;
        }
        if (rows[start - 1].Check!.Number != gap.Number - 3 || rows[end + 1].Check!.Number != (long)gap.Number + 1)
            return null;
        var before = Sample(rows, start - 1, -1);
        var after = Sample(rows, end + 1, 1);
        if (before.Count < 2 || after.Count < 2) return null;
        double median = StableMedian(before, after);
        if (median == 0) return null;
        for (int j = start; j <= end; j++)
            if (rows[j].BodyCharacters / median is < 0.7 or > 1.3) return null;
        return new ChapterGapEstimate(GapKind.Numbering,
            $"{rows[repeated - 1].Line:N0}줄과 {rows[repeated].Line:N0}줄은 같은 번호지만 서로 다른 한 회 분량입니다.",
            rows[i - 1].BodyCharacters, before.Count, after.Count, median) { Basis = "번호 중복과 공백" };
    }
}

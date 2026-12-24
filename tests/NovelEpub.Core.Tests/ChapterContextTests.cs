using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class ChapterContextTests
{
    private static string Part(string title, int size = 1000, char fill = '가') => $"{title}\n{new string(fill, size)}\n";
    private static string Run(int first, int count, int size = 1000) =>
        string.Concat(Enumerable.Range(first, count).Select(n => Part($"{n}화", size)));

    private static ChapterGapEstimate Review(string text, int number, ChapterOverrides? edits = null)
    {
        using var book = new TestBook();
        book.Write(text);
        var result = ChapterReview.Read(book.Input, new(), edits);
        var row = Assert.Single(result.Rows, row => row.Check?.Number == number && row.Check.MissingFrom != null);
        Assert.True(row.Check!.NeedsReview);
        Assert.Equal(text, File.ReadAllText(book.Input));
        return Assert.IsType<ChapterGapEstimate>(row.Gap);
    }

    [Theory]
    [InlineData("## 다른 작품명 제2화 눈꽃", "## 작품명 변경 제3장 봄날")]
    [InlineData("2.", "3.")]
    [InlineData("## 달빛 작품 2화 옛날", "## 다른 작품 3화 내일")]
    [InlineData("[달빛] 제2화", "(본 장 완)제3화 다시")]
    public void FindsInterleavedHeadingsWithoutAddingThemToTheToc(string first, string second)
    {
        var text = Part("1화") + Part(first) + Part(second) + Part("4화");
        var gap = Review(text, 4);
        Assert.Equal(GapKind.HeadingMissing, gap.Kind);
        Assert.Equal("원문 제목 단서", gap.Basis);
        Assert.Contains("3줄", gap.Reason);
        Assert.Equal(GapKind.Uncertain, Review(text, 4, new(new Dictionary<long, bool> { [3] = false })).Kind);
    }

    [Fact]
    public void RejectsPartialReversedUnseparatedOrIncidentalNumbers()
    {
        foreach (string middle in new[]
        {
            Part("## 다른 작품 제2화 새벽"),
            Part("3.") + Part("2."),
            Part("2.", 5) + Part("3."),
            Part("2.") + Part("3.", 10),
            Part("제2화에서 말했다.") + Part("제3화로 가자."),
            Part("어제 제2화 인물 이야기를 했다.") + Part("다음 제3화 이야기를 했다.")
        })
            Assert.Equal(GapKind.Uncertain, Review(Part("1화") + middle + Part("4화"), 4).Kind);
    }

    [Fact]
    public void RecognizesContinuousTotalNumbersButNotAJumpInBothSeries()
    {
        var left = Part("3부 593화(1475화)") + Part("3부 59화(1476화)");
        var gap = Review(left + Part("3부 595화(1477화)"), 595);
        Assert.Equal(GapKind.Numbering, gap.Kind);
        Assert.Equal("통산 번호 연속", gap.Basis);
        Assert.Equal(GapKind.Uncertain, Review(left + Part("3부 595화(1478화)"), 595).Kind);
    }

    [Fact]
    public void MatchesEveryInterveningNumberInAnotherUnit()
    {
        var text = Part("15화") + Part("16회") + Part("17회") + Part("18화");
        var gap = Review(text, 18);
        Assert.Equal(GapKind.Numbering, gap.Kind);
        Assert.Equal("단위 혼용", gap.Basis);
        Assert.Equal(GapKind.Uncertain, Review(text.Replace("17회", "19회"), 18).Kind);
        Assert.Equal(GapKind.Uncertain, Review(text.Replace("17회", "외전"), 18).Kind);
    }

    [Fact]
    public void FlagsCounterOnlyWhenInterruptedSequenceResumes()
    {
        string text = Part("1회") + Part("100화") + Part("[999,999회]") + Part("101화");
        Assert.Equal("제목 오인 단서", Review(text, 999999).Basis);
        Assert.Equal(GapKind.Uncertain, Review(text.Replace("101화", "104화"), 999999).Kind);
        Assert.Equal(GapKind.Uncertain, Review(text, 999999, new(new Dictionary<long, bool> { [5] = true })).Kind);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(9)]
    public void ConfirmsOnlyIsolatedDuplicateWithDistinctNormalBodies(int duplicate)
    {
        string text = Run(1, 7) + Part($"{duplicate}화", 1000, '나') + Run(9, 6);
        var gap = Review(text, 9);
        Assert.Equal(GapKind.Numbering, gap.Kind);
        Assert.Equal("번호 중복과 공백", gap.Basis);
        Assert.Equal(GapKind.Uncertain, Review(text.Replace('나', '가'), 9).Kind);
        Assert.Equal(GapKind.Uncertain, Review(text.Replace(new string('나', 1000), "짧음"), 9).Kind);
    }

    [Fact]
    public void CorroboratesLongSectionsWithNonBlankLinesOnlyWhenBothSamplesAreStable()
    {
        static string Body(int width, int count) => string.Concat(Enumerable.Repeat(new string('가', width) + "\n\n", count));
        static string Series(int start) => string.Concat(Enumerable.Range(start, 9).Select(n => $"{n}화\n" + Body(20, 50)));
        var left = Series(1) + "10화\n";
        var right = Series(12);
        var gap = Review(left + Body(26, 100) + right, 12);
        Assert.Equal(GapKind.HeadingMissing, gap.Kind);
        Assert.Equal("본문 줄 수 대조", gap.Basis);
        Assert.Contains("100줄", gap.Reason);
        Assert.Equal(GapKind.Uncertain, Review(left + Body(52, 50) + right, 12).Kind);
    }

    [Fact]
    public void ExpandsShortSampleOnlyWithBothSidesAndStableLengths()
    {
        string right = Run(4, 15);
        var gap = Review(Run(1, 1) + Part("2화", 2000) + right, 4);
        Assert.Equal(GapKind.HeadingMissing, gap.Kind);
        Assert.Equal(1, gap.BeforeCount);
        Assert.Equal(12, gap.AfterCount);
        Assert.Equal(GapKind.BodyMissing, Review(Run(1, 2) + right, 4).Kind);
        Assert.Equal(GapKind.Uncertain, Review(Part("2화", 2000) + right, 4).Kind);
        Assert.Equal(GapKind.Uncertain, Review(Run(1, 1, 3000) + Part("2화", 2000) + right, 4).Kind);
        Assert.Equal(GapKind.Uncertain, Review(Run(1, 2) + Run(4, 4) + "에필로그\n" + Run(8, 12), 4).Kind);
    }
}

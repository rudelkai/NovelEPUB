using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class ChapterGapTests
{
    private static string Chapter(int number, int size) =>
        $"{number}화\n  {new string('가', size)}  \n\n";

    private static string Sequence(int start, params int[] lengths) =>
        string.Concat(lengths.Select((size, i) => Chapter(start + i, size)));

    private static ChapterCandidate Inspect(string source, ChapterOverrides? edits = null)
    {
        using var book = new TestBook();
        book.Write(source);
        var review = ChapterReview.Read(book.Input, new(), edits);
        Assert.Equal(source, File.ReadAllText(book.Input));
        Assert.All(review.Rows, row => Assert.Equal(row.Check?.MissingFrom != null, row.Gap != null));
        return Assert.Single(review.Rows, row => row.Gap != null);
    }

    [Theory]
    [InlineData(7, 1000, GapKind.BodyMissing)]
    [InlineData(7, 2000, GapKind.HeadingMissing)]
    [InlineData(7, 1500, GapKind.Uncertain)]
    [InlineData(7, 300, GapKind.Uncertain)]
    [InlineData(8, 3090, GapKind.HeadingMissing)]
    [InlineData(8, 2010, GapKind.Uncertain)]
    [InlineData(8, 1100, GapKind.BodyMissing)]
    [InlineData(2147483644, 2000, GapKind.Uncertain)]
    public void MeasuresTheTextBetweenTheTwoTitlesWithoutChangingTheWarning(int right, int length, GapKind expected)
    {
        var row = Inspect(Sequence(1, 1000, 1000, 980, 1000, length) +
                          Sequence(right, 1020, 1000, 1000, 9000));
        var gap = Assert.IsType<ChapterGapEstimate>(row.Gap);
        Assert.Equal(expected, gap.Kind);
        Assert.Equal(1000, gap.MedianCharacters);
        Assert.Equal(length, gap.Characters);
        Assert.Equal(length / 1000d, gap.Ratio);
        Assert.Equal(4, gap.BeforeCount);
        Assert.Equal(3, gap.AfterCount);
        Assert.Equal(1020, row.BodyCharacters);
        Assert.Equal("누락 의심", row.Check!.Status);
        Assert.True(row.Check.NeedsReview);
        Assert.Contains("배", gap.Detail);
    }

    [Fact]
    public void KeepsAnOutlierOutOfTheBaselineAndLimitsTheWindow()
    {
        var gap = Inspect(Sequence(1, 5000, 1000, 9000, 1000, 1000, 1000, 2000) +
                          Sequence(9, 1000, 1000, 1000, 1000, 1000, 5000, 5000)).Gap!;
        Assert.Equal(GapKind.HeadingMissing, gap.Kind);
        Assert.Equal(5, gap.BeforeCount);
        Assert.Equal(5, gap.AfterCount);
        Assert.Equal(1000, gap.MedianCharacters);
    }

    [Theory]
    [InlineData(1000, 1000, 2000, 2100, 2000)]
    [InlineData(1000, 2400, 2000, 1100, 2700)]
    [InlineData(100, 100, 200, 100, 100)]
    [InlineData(1000, 1000, 0, 1000, 1000)]
    public void WithholdsVerdictForUnstableOrEmptyText(int a, int b, int size, int c, int d)
    {
        var row = Inspect(Sequence(1, a, b, size) + Sequence(5, c, d, d));
        Assert.Equal(GapKind.Uncertain, row.Gap!.Kind);
        Assert.NotEmpty(row.Gap.Reason);
    }

    [Fact]
    public void RequiresBothSidesAndDoesNotCrossOtherHeadingsOrMisnumberedBoundaries()
    {
        var left = Sequence(1, 1000, 1000, 1000, 2000);
        var right = Sequence(6, 1000, 1000, 1000, 1000);
        foreach (var text in new[]
        {
            left + Chapter(6, 1000), Chapter(4, 2000) + right, left + "외전\n" + right,
            left + "1장\n" + right, left + Chapter(6, 1000) + right,
            left + Chapter(4, 2000) + right, left + "제6화 (상)\n제6화 (하)\n" + Sequence(7, 1000, 1000, 1000),
            left + "7화\n6화\n" + Sequence(8, 1000, 1000, 1000)
        })
            Assert.Equal(GapKind.Uncertain, Inspect(text).Gap!.Kind);
    }

    [Fact]
    public void ManualExclusionCountsAsBodyAndReinclusionClearsTheEstimate()
    {
        using var book = new TestBook();
        var text = Sequence(1, 1000, 1000, 1000, 1000, 1000, 1000, 1000);
        var gap = Inspect(text, new(new Dictionary<long, bool> { [10] = false })).Gap!;
        Assert.Equal(GapKind.HeadingMissing, gap.Kind);
        Assert.Equal(2002, gap.Characters);
        book.Write(text);
        var included = new ChapterOverrides(new Dictionary<long, bool> { [10] = true });
        Assert.DoesNotContain(ChapterReview.Read(book.Input, new(), included).Rows, row => row.Gap != null);
    }
}

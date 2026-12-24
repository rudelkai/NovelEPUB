using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class ChapterReviewTests
{
    [Fact]
    public async Task ChecksBeyondPreviewAndReportsOnlyGapsNotFilledLater()
    {
        using var book = new TestBook();
        book.Write("제20화\n" + string.Concat(Enumerable.Repeat("문단\n", 170)) +
                   "[제23화] 봄\n제21화\n제23화\n제27화\n에필로그");
        var options = new ConversionOptions();
        Assert.True(TextPreviewReader.Read(book.Input, options).Truncated);
        var review = ChapterReview.Read(book.Input, options);
        Assert.Equal(176, review.Lines);
        Assert.Equal(6, review.Rows.Count);
        var checks = review.Rows.Select(r => r.Check).OfType<ChapterCheck>().ToArray();
        Assert.Equal([20, 23, 21, 23, 27], checks.Select(c => c.Number));
        Assert.Equal(["시작", "누락 의심", "역순", "번호 중복", "누락 의심"], checks.Select(c => c.Status));
        Assert.Equal(22, checks[1].MissingFrom);
        Assert.Equal(1, checks[1].MissingCount);
        Assert.Equal(1, checks[1].PreviousLine);
        Assert.Equal(172, checks[1].Line);
        Assert.Equal(172, checks[3].DuplicateLine);
        Assert.Equal(3, checks[4].MissingCount);
        Assert.Contains("24화~26화", checks[4].Detail);
        var result = await book.Convert(options);
        Assert.Equal(6, result.ChapterCount);
        Assert.Contains(result.Warnings, w => w.Contains("172번째 줄") && w.Contains("22화 미감지"));
        Assert.Contains(result.Warnings, w => w.Contains("174번째 줄") && w.Contains("172줄과 같은 번호"));
        using var epub = TestBook.Open(result);
        Assert.Equal(review.Rows.Select(r => r.Title), TestBook.Blocks(epub)
            .Where(b => b.Name.LocalName == "h1").Select(b => b.Value));
    }

    [Fact]
    public void DoesNotTreatReorderingAsMissingAndHandlesLargeRanges()
    {
        using var book = new TestBook();
        book.Write("1화\n3화\n2화\n4화\n1장\n2147483647장");
        var rows = ChapterReview.Read(book.Input, new()).Rows;
        Assert.All(rows.Take(4), r => Assert.Null(r.Check!.MissingFrom));
        Assert.True(rows[1].Check!.NeedsReview);
        Assert.Equal(3, rows[1].Check!.DisplacedLine);
        Assert.Equal(2, rows[3].Check!.DisplacedLine);
        Assert.True(rows[2].Check!.Reversed);
        Assert.Equal(int.MaxValue - 2, rows[5].Check!.MissingCount);
    }

    [Fact]
    public void ComparesKoreanHanjaFullWidthAndInterleavedUnitsWithinEachSection()
    {
        using var book = new TestBook();
        book.Write("프롤로그\n제구장\n第十章\n제１１장\n第十二章\n첫날\n제14장\n" +
                   "외전 1\n외전 3화\n제15장\n제 ０１ 부 제1화\n1부 2화\n2부 1화\n" +
                   "1권\n1화\n2화\n2권\n1화\n2화\n제일백이십삼장\n第一二四章");
        var checks = ChapterReview.Read(book.Input, new()).Rows.Select(r => r.Check).OfType<ChapterCheck>().ToArray();
        Assert.Equal([9, 10, 11, 12, 14, 1, 3, 15, 1, 2, 1, 1, 1, 2, 2, 1, 2, 123, 124],
            checks.Select(c => c.Number));
        Assert.Equal([13, 2], checks.Where(c => c.NeedsReview).Select(c => c.MissingFrom!.Value));
        Assert.Equal("연속", checks[9].Status);
        Assert.Equal("시작", checks[10].Status);
    }

    [Fact]
    public void RecognizesMultipartChaptersAndOnlyCombinesUnitsWhenTheyFollowOneSequence()
    {
        using var book = new TestBook();
        book.Write("1장 (상)\n1장 (중)\n1장 (하)\n2화 (1)\n2화 (2)\n3장\n4화\n4화");
        var rows = ChapterReview.Read(book.Input, new()).Rows;
        Assert.Equal(3, rows.Count(r => r.Check?.Continuation == true));
        Assert.Contains("1장 → 2화", rows[3].Check!.Detail);
        Assert.Equal(8, Assert.Single(rows, row => row.Check?.NeedsReview == true).Line);
        book.Write("1장\n1화\n2장\n2화\n3장\n3화");
        var separate = ChapterReview.Read(book.Input, new()).Rows;
        Assert.DoesNotContain(separate, r => r.Check!.NeedsReview);
        Assert.Equal(1, separate[2].Check!.PreviousLine);
    }

    [Fact]
    public void FlagsUnlabelledRestartOnceButStillChecksTheNewRun()
    {
        using var book = new TestBook();
        book.Write("1장\n2장\n3장\n4장\n1장\n2장\n3장\n5장");
        var rows = ChapterReview.Read(book.Input, new()).Rows;
        Assert.Equal([5L, 8L], rows.Where(r => r.Check!.NeedsReview).Select(r => r.Line));
        Assert.True(rows[4].Check!.Restart);
        Assert.Equal(4, rows[7].Check!.MissingFrom);
    }

    [Fact]
    public void ManualEditsDetermineTheSequenceAndNoFileIsChanged()
    {
        using var book = new TestBook();
        const string text = "1화\n2화\n99화\n3화\n부록";
        book.Write(text);
        var overrides = new ChapterOverrides(new Dictionary<long, bool> { [2] = true, [3] = false, [5] = true });
        var options = new ConversionOptions(Chapters: ChapterMode.Regex) { ChapterPattern = "^[139]" };
        var rows = ChapterReview.Read(book.Input, options, overrides).Rows;
        Assert.Equal([1, 2, 3], rows.Select(row => row.Check).OfType<ChapterCheck>().Select(c => c.Number));
        Assert.DoesNotContain(rows, row => row.Check?.NeedsReview == true);
        Assert.False(rows[2].Included);
        Assert.True(rows[4].Included);
        Assert.Empty(ChapterReview.Read(book.Input, new(Chapters: ChapterMode.Disabled)).Rows);
        Assert.Equal(text, File.ReadAllText(book.Input));
        Assert.Throws<OperationCanceledException>(() => ChapterReview.Read(book.Input, options, token: new(true)));
    }
}

using NovelEpub.Core.Input;
using NovelEpub.Core.Models;
using NovelEpub.Core.Reading;

namespace NovelEpub.Core.Tests;

public sealed class ChapterSourceTests
{
    private static readonly string Body = string.Join('\n', Enumerable.Repeat("충분히 긴 본문이 제목 사이에서 여러 문단으로 계속 이어졌다.", 8));

    [Fact]
    public async Task RepeatedLabelsAndBylinesGiveOneLinkWithoutDiscardingAnyText()
    {
        using var book = new TestBook();
        string[] lines = ["=== 0001화_작품명 ===", "1화 새벽", "문단 1", "# 제2화 새벽", "제2화 새벽", "문단 2",
            "**제3화 달빛**", "2026-01-02 작가: 필명", "제3화 달빛(月光)", "문단 3",
            "第4화 내일", "제4화 내일!", "문단 4", "제5화 (상)", "제5화 (하)"];
        book.Write(string.Join('\n', lines));
        long[] expected = [2, 4, 7, 11, 14, 15];
        var review = ChapterReview.Read(book.Input, new());
        Assert.Equal(expected, review.Rows.Select(r => r.Line));
        Assert.Equal(expected, TextPreviewReader.Read(book.Input, new()).Blocks.Where(b => b.IsHeading).Select(b => b.Line));
        using var reader = ReadingDocument.Open(book.Input);
        Assert.Equal(expected, reader.Chapters.Select(c => (long)c.Point.Block + 1));
        var result = await book.Convert();
        using var epub = TestBook.Open(result);
        Assert.Equal(lines, TestBook.Text(epub));
        Assert.Equal(expected.Length, result.ChapterCount);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("중복"));
        var manual = new ChapterOverrides(new Dictionary<long, bool> { [1] = true, [5] = true });
        Assert.Equal(8, ChapterReview.Read(book.Input, new(), manual).Rows.Count);
        var regex = new ConversionOptions(Chapters: ChapterMode.Regex) { ChapterPattern = @"제2화" };
        Assert.Equal(2, ChapterReview.Read(book.Input, regex).Rows.Count);
    }

    [Theory]
    [InlineData("001 서막", "002 달빛", "003 눈", "004 봄")]
    [InlineData("001 첫날", "002 (상)새벽", "003 (하)새벽", "004 2단계 경보")]
    [InlineData("1=====", "2=====", "3회 >>====다음", "4=====")]
    [InlineData("00001 아침 =====", "00002 길 =====", "00003 길 =====", "00004 밤 =====")]
    [InlineData("달빛 소설 (1)", "달빛 소설 (2)(삽화)", "달빛 소설 (3)", "달빛 소설 (4)")]
    [InlineData("1. 달빛", "2. 밤", "3. 부름", "4. 약속")]
    public void LearnsFormatsOnlyWhenTheyRepeatAcrossBodyText(params string[] titles)
    {
        using var book = new TestBook();
        book.Write(string.Join("\n" + Body + "\n", titles));
        var review = ChapterReview.Read(book.Input, new());
        Assert.Equal(titles, review.Rows.Select(r => r.Title));
        Assert.DoesNotContain(review.Rows, r => r.Check!.NeedsReview);
        book.Write(string.Join('\n', titles));
        Assert.DoesNotContain(ChapterReview.Read(book.Input, new()).Rows, r => r.Title == titles[0]);
    }

    [Theory]
    [InlineData("제?2?화", "화")]
    [InlineData(".제2장 여름", "장")]
    [InlineData("제2장제목(題目)", "장")]
    [InlineData("(제1장: 끝)제2장 다음", "장")]
    [InlineData("2 다시 만나다", "화")]
    public void RecoversOneCandidateOnlyWithSupportingContext(string candidate, string unit)
    {
        using var book = new TestBook();
        string source = $"제1{unit}\n{Body}\n{candidate}\n{Body}\n제3{unit}";
        book.Write(source);
        var review = ChapterReview.Read(book.Input, new());
        Assert.Equal([1, 2, 3], review.Rows.Select(r => r.Check!.Number));
        var manuallyExcluded = new ChapterOverrides(new Dictionary<long, bool> { [10] = false });
        Assert.Equal(2, ChapterReview.Read(book.Input, new(), manuallyExcluded).Rows.Count(r => r.Included));
        book.Write(source.Replace($"제3{unit}", $"제4{unit}"));
        Assert.Equal(2, ChapterReview.Read(book.Input, new()).Rows.Count);
        book.Write(source.Replace(candidate, candidate + "\n" + candidate));
        Assert.Equal(2, ChapterReview.Read(book.Input, new()).Rows.Count);
    }

    [Fact]
    public void IgnoresQuantitiesCreditsAndGameMessagesButKeepsOrdinaryTitles()
    {
        using var book = new TestBook();
        book.Write("🍎제1장 길\n2장 완료~\n[1회 장비 뽑기를 시작합니다.]\n11회 연속 뽑기\n" +
            "1,000장 높이의 바위\n100장 밖.\n10장, 100장!\n제천화(齊天華)가 말했다.\n【제28권 완】\n제2장, 바다\n" +
            "제3장(상) 첫날\n제3장(하) 다음날");
        var rows = ChapterReview.Read(book.Input, new()).Rows;
        Assert.Equal([1, 2, 3, 3], rows.Select(r => r.Check!.Number));
        Assert.True(rows[^1].Check!.Continuation);
    }

    [Fact]
    public void ComparesRepeatedNumbersByActualBodyAndLeavesThemInOrder()
    {
        using var book = new TestBook();
        book.Write("제1장 봄\n 문단 하나 \n\n문단 둘\n제1장 봄\n문단 하나\n문단 둘\n" +
                   "제2장 여름\n내용 A\n제2장 여름\n내용 B\n3화\n3화\n여기까지");
        var rows = ChapterReview.Read(book.Input, new()).Rows;
        Assert.Equal(6, rows.Count);
        Assert.Equal(BodyComparison.Same, rows[1].Body);
        Assert.Equal(BodyComparison.Different, rows[3].Body);
        Assert.Equal(BodyComparison.Empty, rows[5].Body);
    }

    [Fact]
    public void KeepsPrintedContentsAsTextWhenTheNamedFirstChapterRepeats()
    {
        using var book = new TestBook();
        book.Write("목차\n제1장 빛\n제2장 봄\n제3장 여름\n제4장 가을\n\n제1장 빛\n본문\n제2장 봄");
        var preview = TextPreviewReader.Read(book.Input, new());
        Assert.Equal([7L, 9L], preview.Blocks.Where(b => b.IsHeading).Select(b => b.Line));
        Assert.Equal(9, preview.Blocks.Count);
        book.Write("제1장 빛\n제2장 봄\n제3장 여름\n제4장 가을\n본문\n제1장 빛");
        Assert.Equal(5, ChapterReview.Read(book.Input, new()).Rows.Count);
    }

    [Fact]
    public void HandlesNumberedPrefixesAndAlternativeScripts()
    {
        using var book = new TestBook();
        book.Write("1. 제1장 문\n제1장 문\n본문\n第2章 강\n제2장 강\n본문\n달의 뒷면 - 제3장 밤");
        Assert.Equal([1L, 4L, 7L], ChapterReview.Read(book.Input, new()).Rows.Select(r => r.Line));
    }

    [Fact]
    public void ImplicitVolumeAndNumberedPartsDoNotLeakAcrossRuns()
    {
        using var book = new TestBook();
        book.Write("[제1권 제1장]\n제2장\n제2권 제1장\n제2장\n제3장\n1장 (1)\n1장 (2)\n2장 (1)\n2장 (2)\n3장");
        var rows = ChapterReview.Read(book.Input, new()).Rows;
        Assert.Equal("1권", rows[1].Check!.Section);
        Assert.Equal("2권", rows[3].Check!.Section);
        Assert.True(Assert.Single(rows, r => r.Check!.NeedsReview).Check!.Restart);
    }
}

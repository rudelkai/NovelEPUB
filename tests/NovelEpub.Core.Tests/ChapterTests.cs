using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class ChapterTests
{
    [Fact]
    public async Task AutoDetectsSupportedHeadingsKeepsOriginalTitlesAndLinksEachOccurrence()
    {
        using var book = new TestBook();
        string[] source = ["서문", "1. 숫자만으로는 목차가 아니다", "#1", "1화가 재미있었다.",
            "  프롤로그  ", "첫 번째 문단", "제 1 화: 시작", "본문", "제 1 화: 시작", "본문",
            "12권. 전개", "Chapter 3 - Next", "외전 2", "에필로그: 끝"];
        book.Write(string.Join('\n', source));
        var result = await book.Convert(new(TargetXhtmlBytes: 600, MaxXhtmlBytes: 950));
        using var epub = TestBook.Open(result);
        Assert.Equal(source, TestBook.Text(epub));
        Assert.Equal(7, result.ChapterCount);
        Assert.Contains(result.Warnings, warning => warning.Contains("챕터 번호"));
        var nav = TestBook.Read(epub.GetEntry("EPUB/nav.xhtml")!);
        var links = nav.Descendants(TestBook.Xhtml + "a").ToArray();
        Assert.Equal("본문", links[0].Value);
        Assert.Equal("프롤로그", links[1].Value);
        string[] hrefs = links.Select(link => (string)link.Attribute("href")!).ToArray();
        Assert.Equal(hrefs.Length, hrefs.Distinct().Count());
        Assert.All(hrefs[1..], href =>
        {
            var pair = href.Split('#');
            Assert.Single(TestBook.Read(epub.GetEntry($"EPUB/{pair[0]}")!)
                .Descendants(TestBook.Xhtml + "h1"), heading => (string?)heading.Attribute("id") == pair[1]);
        });
    }

    [Fact]
    public async Task OverlongChapterCandidateIsReportedAndPreservedAsParagraph()
    {
        using var book = new TestBook();
        string paragraph = "1화: " + new string('가', 100);
        book.Write(paragraph);
        var result = await book.Convert();
        using var epub = TestBook.Open(result);
        Assert.Equal(0, result.ChapterCount);
        Assert.Contains(result.Warnings, warning => warning.Contains("제목 검사 한도"));
        Assert.Equal(paragraph, Assert.Single(TestBook.Blocks(epub)).Value);
    }

    [Theory]
    [InlineData(ChapterMode.Disabled, null, 0)]
    [InlineData(ChapterMode.Regex, "^#[0-9]+$", 1)]
    public async Task ChapterModeControlsHeadingsAndFallbackToc(ChapterMode mode, string? pattern, int expectedCount)
    {
        using var book = new TestBook();
        book.Write("1화\n#1\n" + new string('x', 2000));
        var options = new ConversionOptions(Chapters: mode, TargetXhtmlBytes: 600, MaxXhtmlBytes: 800)
        {
            ChapterPattern = pattern
        };
        var result = await book.Convert(options);
        using var epub = TestBook.Open(result);
        Assert.True(result.PartCount > 1);
        Assert.Equal(expectedCount, result.ChapterCount);
        Assert.Equal(expectedCount + 1, TestBook.Read(epub.GetEntry("EPUB/nav.xhtml")!)
            .Descendants(TestBook.Xhtml + "a").Count());
    }

    [Fact]
    public async Task UserRegexExceedingTimeoutFailsAtTheInputLine()
    {
        using var book = new TestBook();
        book.Write("어느 날\n" + new string('a', 98) + "!");
        var result = await book.Convert(new(Chapters: ChapterMode.Regex)
        {
            ChapterPattern = @"^(a+)+$"
        });
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Contains("2번째 줄", result.Error);
        Assert.Contains("시간이 초과", result.Error);
        book.AssertNoTemp();
    }
}

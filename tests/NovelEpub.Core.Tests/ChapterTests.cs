using NovelEpub.Core.Input;
using NovelEpub.Core.Models;
using NovelEpub.Core.Reading;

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
    public async Task DecoratedAndNumberedHeadingsAgreeAcrossPreviewReaderNavAndNcx()
    {
        using var book = new TestBook();
        string[] titles = ["🔖 제1장 봄", "(제2장 여름)", "## 3장", "**제 ４ 장: 가을**",
            "【제 005 장】 겨울", "[6장] 마지막", "第七章 새벽", "제팔장 밤", "第９章. 달",
            "===10화_시작 ===", "11화(상)", "|12화. 끝없는 길", "13화：돌아왔다.",
            "1,014화", "외전 1화", "2부 제1장", "1권 2화", "시즌2 3화", "제4화.", "제5화 — 내일",
            "제 6-1 장 봄이 왔다.", "(제7장 귀환(상))", "제8화 마침내 집으로 돌아왔다.",
            "【제9화】새로운 도시", "10. 제10장 서막"];
        var lines = titles.SelectMany(t => new[] { t, "다음은 본문이다." }).ToArray();
        book.Write(string.Join('\n', lines));
        var options = new ConversionOptions { IncludeNcx = true };
        var preview = TextPreviewReader.Read(book.Input, options);
        Assert.Equal(titles, preview.Blocks.Where(b => b.IsHeading).Select(b => b.Text));
        using var reader = ReadingDocument.Open(book.Input);
        Assert.Equal(titles, reader.Chapters.Select(c => c.Title));
        var result = await book.Convert(options);
        using var epub = TestBook.Open(result);
        Assert.Equal(lines, TestBook.Text(epub));
        Assert.Equal(titles, TestBook.Read(epub.GetEntry("EPUB/nav.xhtml")!)
            .Descendants(TestBook.Xhtml + "a").Select(a => a.Value));
        var ncx = TestBook.Read(epub.Entries.Single(e => e.Name.EndsWith(".ncx")));
        Assert.Equal(titles, ncx.Descendants().Where(e => e.Name.LocalName == "navLabel").Select(e => e.Value));
    }

    [Fact]
    public void RejectsProseEndMarkersAndAmbiguousNumbers()
    {
        using var book = new TestBook();
        string[] lines = ["1화에서", "2화가 재미있었다.", "3장씩", "1회용", "1장 더 내라.", "두 장 남았다.",
            "3장 남았다.", "4화 보고 올게요.", "제5화 끝", "(제6장: 끝)", "제 6-1 장 끝.", "6화 (끝)", "7화 完", "8화 다음 화에 계속",
            "[제9장]을 펴시오.", "[9화]에서 봤다.", "제10장면", "제사장", "일화", "외전 이야기", "제1화부터 읽었다.",
            "1. 제목", "#1", "007", "열린 괄호 [1장", "(2장", "오늘 13화", "“제2장”"];
        book.Write(string.Join('\n', lines));
        var preview = TextPreviewReader.Read(book.Input, new());
        Assert.Equal(lines.Length, preview.Blocks.Count);
        Assert.DoesNotContain(preview.Blocks, b => b.IsHeading);
    }

    [Fact]
    public async Task RepeatedBookPrefixRequiresConsecutiveNumbersOfSameUnitAndRespectsOverrides()
    {
        using var book = new TestBook();
        string[] lines = ["밤하늘001화", "오늘 2화", "다시 1장", "밤하늘002화 - 시작", "다시 2화",
            "다른 책 1장", "다른 책 3장", "밤하늘 003화", "밤하늘 4화에서", "밤하늘 1장"];
        book.Write(string.Join('\n', lines));
        string[] expected = [lines[0], lines[3], lines[7]];
        using var reader = ReadingDocument.Open(book.Input);
        Assert.Equal(expected, reader.Chapters.Select(c => c.Title));
        using var epub = TestBook.Open(await book.Convert());
        Assert.Equal(expected, TestBook.Blocks(epub).Where(e => e.Name.LocalName == "h1").Select(e => e.Value));
        var edits = new ChapterOverrides(new Dictionary<long, bool> { [1] = false, [3] = true });
        var preview = TextPreviewReader.Read(book.Input, new(), edits);
        Assert.Equal([3L, 4L, 8L], preview.Blocks.Where(b => b.IsHeading).Select(b => b.Line));
        Assert.DoesNotContain(TextPreviewReader.Read(book.Input, new(Chapters: ChapterMode.Disabled)).Blocks, b => b.IsHeading);
        var custom = new ConversionOptions(Chapters: ChapterMode.Regex) { ChapterPattern = "^오늘" };
        Assert.Equal(2, Assert.Single(TextPreviewReader.Read(book.Input, custom).Blocks, b => b.IsHeading).Line);
    }

    [Fact]
    public void RecognizesWrappedSeriesLabelsAndRestartsNumberingBySection()
    {
        using var book = new TestBook();
        book.Write("[겨울] 1화\n[겨울] 2화\n여름 [3화]\n여름 [4화]\n1부 제1장\n1부 제2장\n2부 제1장\n2부 제3장");
        var preview = TextPreviewReader.Read(book.Input, new());
        Assert.Equal(8, preview.Blocks.Count(b => b.IsHeading));
        Assert.Contains("1 → 3", Assert.Single(preview.Warnings, w => w.Contains("챕터 번호")));
    }

    [Fact]
    public async Task ReaderKeepsExplicitEpubNavigationAndIgnoresAnIsolatedReference()
    {
        using var book = new TestBook();
        book.Write("첫머리\n제1장\n제2장");
        var result = await book.Convert(new(Chapters: ChapterMode.Regex) { ChapterPattern = "^첫머리$" });
        using var reader = ReadingDocument.Open(result.OutputPath!);
        Assert.Equal("첫머리", Assert.Single(reader.Chapters).Title);
        using var other = new TestBook();
        other.Write("중간에 한 번만 보이는 표시\n1화\n다음 문단");
        var existing = await other.Convert(new(Chapters: ChapterMode.Disabled));
        using var fallback = ReadingDocument.Open(existing.OutputPath!);
        Assert.Equal("본문", Assert.Single(fallback.Chapters).Title);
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

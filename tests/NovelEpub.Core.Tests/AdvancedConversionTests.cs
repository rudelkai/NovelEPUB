using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class AdvancedConversionTests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAQAAAAGCAYAAADkOT91AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAASSURBVBhXY7CJD/iPjBloIQAADQUt8SgVSAAAAAAASUVORK5CYII=";
    private static readonly XNamespace Ncx = "http://www.daisy.org/z3986/2005/ncx/";

    [Fact]
    public void NaturalOrderingHandlesLargeNumbersAndLeadingZeros()
    {
        string[] input = ["10화.txt", "9999999999999999999999999999999화.txt", "02화.txt", "2화.txt", "1화.txt"];
        Assert.Equal(["1화.txt", "2화.txt", "02화.txt", "10화.txt", "9999999999999999999999999999999화.txt"],
            input.Order(NaturalFileOrder.Instance));
    }

    [Fact]
    public void FilenamePatternExtractsNamedMetadataFromTheWholeStem()
    {
        var pattern = new FilenameMetadataPattern(@"\[(?<author>[^\]]+)\] (?<series>.+?) (?<volume>\d+)권 - (?<title>.+)");
        var value = pattern.Match("[작가] 별의 연대기 002권 - 새벽.TXT", new(Language: "ko-KR"));
        Assert.Equal(new BookMetadata("새벽", "작가", "ko-KR", "별의 연대기", 2m), value);
        Assert.Null(pattern.Match("prefix [작가] 별의 연대기 2권 - 새벽.txt"));
        Assert.Throws<ArgumentException>(() => new FilenameMetadataPattern("(제목)"));
    }

    [Fact]
    public async Task MergedFilesUseTheirOwnEncodingsAndKeepExplicitOrderWithoutDuplicateHeading()
    {
        using var book = new TestBook();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string first = Path.Combine(book.Root, "10화.txt");
        string second = Path.Combine(book.Root, "2화.txt");
        byte[] cp949 = Encoding.GetEncoding(949).GetBytes("10화\r\n뷁\r\n\r\n");
        byte[] utf16 = [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes("둘째 파일")];
        File.WriteAllBytes(first, cp949);
        File.WriteAllBytes(second, utf16);
        var job = new MergeJob([new(first), new(second, Heading: "둘째 제목")], book.Output, "합본",
            new(BlankLines: BlankLineMode.Preserve, Chapters: ChapterMode.Disabled));
        var result = await new EpubConverter().MergeAsync(job);
        using var epub = TestBook.Open(result);
        Assert.Equal(["cp949", "utf-16be"], result.SourceEncodings.Select(item => item.Encoding.EncodingName));
        Assert.Equal(["10화", "뷁", "\u00A0", "둘째 제목", "둘째 파일"], TestBook.Text(epub));
        Assert.Equal(2, result.PartCount);
        Assert.Equal(2, result.ChapterCount);
        Assert.Equal(cp949, File.ReadAllBytes(first));
        Assert.Equal(utf16, File.ReadAllBytes(second));
    }

    [Fact]
    public async Task FailedOrCancelledMergeDoesNotPublishPartOfTheBook()
    {
        using var book = new TestBook();
        book.Write("첫 본문");
        string failing = Path.Combine(book.Root, "bad.txt");
        File.WriteAllBytes(failing, [0xEF, 0xBB, 0xBF, 0xFF]);
        var job = new MergeJob([new(book.Input), new(failing)], book.Output, "합본");
        var result = await new EpubConverter().MergeAsync(job);
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Contains("bad.txt", result.Error);
        Assert.Empty(Directory.EnumerateFiles(book.Output));
        var cancelled = await new EpubConverter().MergeAsync(job, cancellationToken: new CancellationToken(true));
        Assert.Equal(ConversionStatus.Cancelled, cancelled.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CoverSeriesAndNcxAreRegisteredAndPointToMatchingContents(bool coverPage)
    {
        using var book = new TestBook();
        book.Write("서문입니다\n1화\n본문\n2화\n마지막");
        string image = Path.Combine(book.Root, "표지.png");
        byte[] data = Convert.FromBase64String(Png);
        File.WriteAllBytes(image, data);
        var job = new ConversionJob(book.Input, book.Output, new() { IncludeNcx = true },
            new("작품", "저자", "ko", "시리즈", 2.5m), Cover: new(image, coverPage));

        var result = await new EpubConverter().ConvertAsync(job);
        using ZipArchive epub = TestBook.Open(result);
        var opf = TestBook.Read(epub.GetEntry("EPUB/content.opf")!);
        var manifest = opf.Descendants(TestBook.Opf + "item").ToDictionary(item => (string)item.Attribute("id")!);
        var cover = manifest["cover-image"];
        Assert.Equal("cover-image", (string?)cover.Attribute("properties"));
        Assert.Equal("image/png", (string?)cover.Attribute("media-type"));
        using (var resource = epub.GetEntry("EPUB/Images/cover.png")!.Open())
        {
            var bytes = new byte[data.Length];
            resource.ReadExactly(bytes);
            Assert.Equal(data, bytes);
        }
        Assert.Equal(coverPage, epub.GetEntry("EPUB/Text/cover.xhtml") is not null);
        Assert.Equal("ncx", (string?)opf.Descendants(TestBook.Opf + "spine").Single().Attribute("toc"));
        Assert.Equal("2.5", opf.Descendants(TestBook.Opf + "meta").Single(tag => (string?)tag.Attribute("property") == "group-position").Value);
        var ncx = TestBook.Read(epub.GetEntry("EPUB/toc.ncx")!);
        var nav = TestBook.Read(epub.GetEntry("EPUB/nav.xhtml")!);
        Assert.Equal(nav.Descendants(TestBook.Xhtml + "a").Select(a => (string?)a.Attribute("href")),
            ncx.Descendants(Ncx + "content").Select(a => (string?)a.Attribute("src")));
        Assert.Equal(opf.Descendants(TestBook.Dc + "identifier").Single().Value, (string?)ncx
            .Descendants(Ncx + "meta").Single(item => (string?)item.Attribute("name") == "dtb:uid").Attribute("content"));
        PackageValidator.Validate(result.OutputPath!);
    }

    [Fact]
    public async Task WrongCoverExtensionAndCorruptChunksFailBeforeOutput()
    {
        using var book = new TestBook();
        book.Write("본문");
        byte[] png = Convert.FromBase64String(Png);
        string jpg = Path.Combine(book.Root, "wrong.jpg");
        File.WriteAllBytes(jpg, png);
        var engine = new EpubConverter();
        Assert.Equal(ConversionStatus.Failed,
            (await engine.ConvertAsync(new(book.Input, book.Output, Cover: new(jpg)))).Status);
        string changed = Path.Combine(book.Root, "corrupt.png");
        png[20] ^= 1;
        File.WriteAllBytes(changed, png);
        Assert.Equal(ConversionStatus.Failed,
            (await engine.ConvertAsync(new(book.Input, book.Output, Cover: new(changed)))).Status);
        Assert.False(Directory.Exists(book.Output));
    }
}

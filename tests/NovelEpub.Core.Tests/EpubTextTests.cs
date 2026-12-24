using System.IO.Compression;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class EpubTextTests
{
    [Fact]
    public async Task RoundTripPreservesSplitParagraphsAndNeverOverwritesOriginal()
    {
        using var book = new TestBook();
        string text = "제1화\n\n" + string.Concat(Enumerable.Repeat("한글  & <소설> 😀 ", 240)) + "끝\n다음 문단";
        book.Write(text);
        var result = await book.Convert(new ConversionOptions(TargetXhtmlBytes: 500, MaxXhtmlBytes: 700));
        Assert.True(result.PartCount > 1);
        string path = await EpubTextExporter.SaveAsync(result.OutputPath!, book.Root);
        Assert.EndsWith("한글 소설 (2).txt", path);
        Assert.Equal(text + "\n", File.ReadAllText(path, TestBook.Utf8).ReplaceLineEndings("\n"));
        Assert.Equal(text, File.ReadAllText(book.Input));
    }

    [Theory]
    [InlineData("2.0")]
    [InlineData("3.0")]
    public async Task RespectsReadingOrderAndVisibleText(string version)
    {
        using var book = new TestBook();
        string input = Create(book, version, """
            <h1>첫 장</h1><p>안녕 <em>사람</em> &amp; <ruby>山<rt>산</rt></ruby><br/>둘째 줄</p>
            <script>숨김</script><p hidden="hidden">숨김</p><p>&#160;</p><p>셋째 줄</p>
            """);
        var bytes = File.ReadAllBytes(input);
        var output = await EpubTextExporter.SaveAsync(input, book.Output);
        Assert.Equal("첫 장\n안녕 사람 & 山\n둘째 줄\n\n셋째 줄\n마지막\n",
            File.ReadAllText(output, TestBook.Utf8).ReplaceLineEndings("\n"));
        Assert.Equal(bytes, File.ReadAllBytes(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("""<!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.1//EN" "http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd">""")]
    [InlineData("""<!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.0 Strict//EN" "http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd">""")]
    public async Task LegacyXhtmlUsesBuiltInEntities(string doctype)
    {
        using var book = new TestBook();
        string input = Create(book, "2.0", "<p>봄&nbsp;바람&hellip;</p>", doctype);
        var output = await EpubTextExporter.SaveAsync(input, book.Output);
        Assert.Equal("봄 바람…\n마지막\n", File.ReadAllText(output).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task ExternalFilesAreNeverRead()
    {
        using var other = new TestBook();
        other.Write("외부 파일");
        var external = Create(other, "2.0", "<p>&external;</p>",
            $"""<!DOCTYPE html [<!ENTITY external SYSTEM "{new Uri(other.Input).AbsoluteUri}">]>""");
        await Assert.ThrowsAsync<InvalidDataException>(() => EpubTextExporter.SaveAsync(external, other.Output));
        Assert.Empty(Directory.GetFiles(other.Output));
    }

    [Fact]
    public async Task BadMarkupAndCancellationDoNotLeaveAPartialFile()
    {
        using var book = new TestBook();
        string input = Create(book, "3.0", "<p>불완전");
        await Assert.ThrowsAsync<InvalidDataException>(() => EpubTextExporter.SaveAsync(input, book.Output));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EpubTextExporter.SaveAsync(input, book.Output, token: new CancellationToken(true)));
        Assert.Empty(Directory.GetFiles(book.Output));
    }

    [Theory]
    [InlineData("2.0")]
    [InlineData("3.0")]
    public void ReadSpineRunsLocalAnchorAndIgnoreActiveContent(string version)
    {
        using var b = new TestBook();
        string path = Create(b, version, """
            <h1 id="start">첫 장</h1><p style="text-align:center;text-indent:1.2em"><em>기차</em>와 <b>역</b>
            <a href="#start">처음</a><ruby>山<rt>산</rt></ruby></p><script>숨김</script>
            <p style="display:none">숨김</p><p><a href="https://example.org/">외부</a></p>
            """);
        using var d = NovelEpub.Core.Reading.ReadingDocument.Open(path);
        Assert.Equal(4, d.MainCount);
        Assert.Equal("첫 장", d.Read(0).Text);
        Assert.Equal("마지막", d.Read(3).Text);
        var p = d.Read(1);
        Assert.Equal("center", p.Style!.Align);
        Assert.Contains(p.Runs, r => r.Italic);
        Assert.Contains(p.Runs, r => r.Bold);
        Assert.Contains(p.Runs, r => r.Ruby == "산");
        var link = p.Runs.Single(r => r.Link != null).Link;
        Assert.True(d.TryResolve(link!, out var point));
        Assert.Equal(0, point.Block);
        Assert.DoesNotContain(d.Read(2).Runs, r => r.Link != null);
    }

    [Fact]
    public void NavigationAndFootnotesUseSeparateSectionsAndScopedStyles()
    {
        using var b = new TestBook();
        string file = Create(b, "3.0", "<p id='section'>본문<a href='note.xhtml#one'>각주</a></p>");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            void Replace(string path, string content)
            {
                zip.GetEntry(path)?.Delete();
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), TestBook.Utf8);
                writer.Write(content);
            }
            Replace("book.opf", """
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
                <metadata/><manifest><item id="a" href="a.xhtml" media-type="application/xhtml+xml"/>
                <item id="z" href="z.xhtml" media-type="application/xhtml+xml"/>
                <item id="note" href="note.xhtml" media-type="application/xhtml+xml"/>
                <item id="toc" properties="nav" href="toc.xhtml" media-type="application/xhtml+xml"/></manifest>
                <spine page-progression-direction="rtl"><itemref idref="z"/><itemref idref="note" linear="no"/><itemref idref="a"/></spine>
                </package>
                """);
            Replace("toc.xhtml", """
                <html xmlns:epub="http://www.idpf.org/2007/ops"><body>
                <nav epub:type="toc"><a href="z.xhtml#section">첫 번째</a><a href="a.xhtml">다음</a></nav></body></html>
                """);
            Replace("z.xhtml", """
                <html><head><style>p {text-align:center}</style></head>
                <body><p id="section">본문<a href="note.xhtml#one">각주</a></p></body></html>
                """);
            Replace("note.xhtml", "<html><body><p id='one'>참고 자료</p></body></html>");
        }
        using var doc = NovelEpub.Core.Reading.ReadingDocument.Open(file);
        Assert.True(doc.RightToLeft);
        Assert.Equal(2, doc.MainCount);
        Assert.Equal(3, doc.Count);
        Assert.Equal("첫 번째", doc.Chapters[0].Title);
        Assert.Equal(1, doc.Chapters[1].Point.Block);
        Assert.True(doc.TryResolve(doc.Read(0).Runs.Single().Link!, out var note));
        Assert.Equal(doc.MainCount, note.Block);
        Assert.Equal("참고 자료", doc.Read(note.Block).Text);
        Assert.Null(doc.Read(note.Block).Style);
        Assert.Equal(3, doc.SectionEnd(note.Block));
        Assert.Equal("center", doc.Read(0).Style!.Align);
    }

    private static string Create(TestBook book, string version, string body, string doctype = "")
    {
        string file = Path.Combine(book.Root, "테스트.epub");
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        void Entry(string path, string value)
        {
            using var writer = new StreamWriter(zip.CreateEntry(path).Open(), TestBook.Utf8);
            writer.Write(value);
        }
        Entry("mimetype", "application/epub+zip");
        Entry("META-INF/container.xml", """
            <container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles>
            <rootfile full-path="book.opf" media-type="application/oebps-package+xml"/></rootfiles></container>
            """);
        Entry("book.opf", $$"""
            <package xmlns="http://www.idpf.org/2007/opf" version="{{version}}">
            <metadata/><manifest><item id="a" href="a.xhtml" media-type="application/xhtml+xml"/>
            <item id="z" href="z.xhtml" media-type="application/xhtml+xml"/>
            <item id="toc" properties="nav" href="toc.xhtml" media-type="application/xhtml+xml"/></manifest>
            <spine><itemref idref="toc"/><itemref idref="z"/><itemref idref="a"/><itemref idref="a" linear="no"/></spine>
            </package>
            """);
        Entry("toc.xhtml", "<html><body>목차</body></html>");
        Entry("a.xhtml", "<html><body>마지막</body></html>");
        Entry("z.xhtml", $"{doctype}<html><head><title>제외</title></head><body>{body}</body></html>");
        return file;
    }
}

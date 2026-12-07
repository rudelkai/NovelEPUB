using System.IO.Compression;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class ExistingEpubEditorTests
{
    private const string BookPath = "OPS/책 폴더/book.opf";
    private const string BodyPath = "OPS/책 폴더/Text/chapter.xhtml";
    private const string OldCss = "body { font-size: 18px; }";
    private const string Body =
        """<p id="start">시작 &amp; 한글</p><p><br/></p><p> </p><p id="keep">&#160;</p><p class="custom"> </p><p>끝</p>""";

    [Fact]
    public async Task EditPreservesSourceAndAnchorsAndOverlaysOneStylesheetOnRepeatedEditing()
    {
        using var book = new TestBook();
        string original = MakeBook(book.Root);
        byte[] snapshot = File.ReadAllBytes(original);
        var editor = new ExistingEpubEditor();
        var first = await editor.EditAsync(new(original, book.Output, BlankLineMode.Collapse,
            new() { Style = StylePreset.KoreanNovel }));
        Assert.True(first.Status == ConversionStatus.Succeeded, first.Error);
        Assert.Equal(1, first.RemovedBlankParagraphs);
        Assert.Equal(1, first.UpdatedDocuments);
        Assert.Equal(snapshot, File.ReadAllBytes(original));
        Assert.EndsWith("복사본 - 정리.epub", first.OutputPath);

        using (var zip = ZipFile.OpenRead(first.OutputPath!))
        {
            var body = TestBook.Read(zip.GetEntry(BodyPath)!);
            var ps = body.Descendants(TestBook.Xhtml + "p").ToArray();
            Assert.Equal("시작 & 한글", ps[0].Value);
            Assert.Equal("blank-line", (string?)ps[1].Attribute("class"));
            Assert.Equal("\u00A0", ps[1].Value);
            Assert.Equal("keep", (string?)ps[2].Attribute("id"));
            Assert.Equal("custom", (string?)ps[3].Attribute("class"));
            Assert.Equal("끝", ps[4].Value);
            Assert.Contains(Links(zip), link => link == "../novel-epub-style.css");
            Assert.Equal(OldCss, Read(zip, "OPS/책 폴더/styles.css"));
            Assert.Equal("data stays byte-for-byte", Read(zip, "OPS/책 폴더/media.bin"));
        }

        var again = await editor.EditAsync(new(first.OutputPath!, book.Output, BlankLineMode.Remove,
            new() { Style = StylePreset.ReaderDefaults }));
        Assert.True(again.Status == ConversionStatus.Succeeded, again.Error);
        Assert.Equal(1, again.RemovedBlankParagraphs);
        using var revised = ZipFile.OpenRead(again.OutputPath!);
        Assert.Single(revised.Entries, entry => entry.Name.StartsWith("novel-epub-style", StringComparison.Ordinal));
        Assert.Single(Links(revised), link => link == "../novel-epub-style.css");
        Assert.Contains(TestBook.Read(revised.GetEntry(BodyPath)!).Descendants(TestBook.Xhtml + "p"),
            p => (string?)p.Attribute("id") == "keep");
        book.AssertNoTemp();
    }

    [Theory]
    [InlineData("META-INF/encryption.xml", "암호화")]
    [InlineData("META-INF/rights.xml", "DRM")]
    [InlineData("META-INF/signatures.xml", "서명")]
    [InlineData("../outside.txt", "ZIP 항목 경로")]
    [InlineData("OPS/책 폴더/TEXT/chapter.xhtml", "중복")]
    public async Task ProtectedBooksAndUnsafeEntryPathsAreRejected(string added, string reason)
    {
        using var book = new TestBook();
        string original = MakeBook(book.Root, extraEntry: added);
        var result = await new ExistingEpubEditor().EditAsync(new(original, book.Output, BlankLineMode.Remove));
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Contains(reason, result.Error);
        Assert.Null(result.OutputPath);
        Assert.False(Directory.Exists(book.Output));
    }

    [Theory]
    [InlineData("Text/chapter.xhtml#does-not-exist", "내부 ID")]
    [InlineData("Text/%2e%2e/styles.css", "안전하지 않은")]
    [InlineData("../../../escaping.xhtml", "컨테이너 밖")]
    public async Task UnsafeOrBrokenInternalLinksFailWithoutPublishing(string href, string reason)
    {
        using var book = new TestBook();
        string original = MakeBook(book.Root, href: href);
        var result = await new ExistingEpubEditor().EditAsync(new(original, book.Output, BlankLineMode.Collapse));
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Contains(reason, result.Error);
        book.AssertNoTemp();
    }

    [Fact]
    public async Task CfiPreservesPositionsAndEpub2KeepsItsOriginalPackageVersion()
    {
        using var book = new TestBook();
        string original = MakeBook(book.Root, href: "Text/chapter.xhtml#epubcfi(/4/2)", version: "2.0");
        var result = await new ExistingEpubEditor().EditAsync(new(original, book.Output, BlankLineMode.Remove,
            new() { Style = StylePreset.PreserveWhitespace }));
        Assert.True(result.Status == ConversionStatus.Succeeded, result.Error);
        Assert.Equal(0, result.RemovedBlankParagraphs);
        Assert.Contains(result.Warnings, item => item.Contains("CFI"));
        using var zip = ZipFile.OpenRead(result.OutputPath!);
        Assert.Equal("2.0", (string?)TestBook.Read(zip.GetEntry(BookPath)!).Root!.Attribute("version"));
        Assert.Contains(Links(zip), link => link == "../novel-epub-style.css");
        Assert.Contains("<p><br", Read(zip, BodyPath));
    }

    [Fact]
    public async Task CancellationFromCopyProgressCleansUpWithoutChangingTheSource()
    {
        using var book = new TestBook();
        string original = MakeBook(book.Root);
        using var cancellation = new CancellationTokenSource();
        byte[] snapshot = File.ReadAllBytes(original);
        var result = await new ExistingEpubEditor().EditAsync(new(original, book.Output, BlankLineMode.Remove),
            new InlineProgress(_ => cancellation.Cancel()), cancellation.Token);
        Assert.Equal(ConversionStatus.Cancelled, result.Status);
        Assert.Empty(Directory.EnumerateFiles(book.Output));
        Assert.Equal(snapshot, File.ReadAllBytes(original));
    }

    private static IEnumerable<string?> Links(ZipArchive zip) =>
        TestBook.Read(zip.GetEntry(BodyPath)!).Descendants(TestBook.Xhtml + "link").Select(link => (string?)link.Attribute("href"));

    private static string Read(ZipArchive archive, string path)
    {
        using var reader = new StreamReader(archive.GetEntry(path)!.Open());
        return reader.ReadToEnd();
    }

    private static string MakeBook(string directory, string? extraEntry = null, string href = "Text/chapter.xhtml#keep", string version = "3.0")
    {
        string path = Path.Combine(directory, "복사본.epub");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var mime = zip.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
            mime.Write("application/epub+zip"u8);
        Add("META-INF/container.xml",
            """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="OPS/책 폴더/book.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
        Add(BookPath, $"""
            <package xmlns="http://www.idpf.org/2007/opf" version="{version}" unique-identifier="book">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier id="book">book</dc:identifier><dc:title>제목</dc:title><dc:language>ko</dc:language></metadata>
              <manifest><item id="a" href="Text/chapter.xhtml" media-type="application/xhtml+xml"/>
                <item id="n" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="c" href="styles.css" media-type="text/css"/></manifest>
              <spine><itemref idref="a"/></spine>
            </package>
            """);
        Add(BodyPath, $"""
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml"><head><title>본문</title><link rel="stylesheet" href="../styles.css"/></head>
            <body>{Body}</body></html>
            """);
        Add("OPS/책 폴더/nav.xhtml", $"""
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
              <head><title>목차</title></head><body><nav epub:type="toc"><ol><li><a href="{href}">이어 읽기</a></li></ol></nav></body>
            </html>
            """);
        Add("OPS/책 폴더/styles.css", OldCss);
        Add("OPS/책 폴더/media.bin", "data stays byte-for-byte");
        if (extraEntry is not null)
            Add(extraEntry, "placeholder");
        return path;

        void Add(string entry, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), TestBook.Utf8);
            writer.Write(content);
        }
    }

    private sealed class InlineProgress(Action<int> action) : IProgress<int>
    {
        public void Report(int value) => action(value);
    }
}

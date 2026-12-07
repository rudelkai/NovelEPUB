using System.Buffers.Binary;
using System.IO.Compression;
using NovelEpub.Core.Epub;

namespace NovelEpub.Core.Tests;

public sealed class PackageTests
{
    [Fact]
    public async Task ConvertedArchiveHasRequiredHeadersAndOrderedManifestSpineAndNavigation()
    {
        using var book = new TestBook();
        book.Write("프롤로그\n가나다\n\n1화: 제목\n本文 😀 <&>");
        var result = await book.Convert();
        using var epub = TestBook.Open(result);
        using (var stream = File.OpenRead(result.OutputPath!))
        {
            Span<byte> header = stackalloc byte[58];
            stream.ReadExactly(header);
            Assert.Equal(0x04034b50u, BinaryPrimitives.ReadUInt32LittleEndian(header));
            Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(header[8..]));
            Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(header[28..]));
            Assert.Equal("mimetypeapplication/epub+zip"u8.ToArray(), header[30..].ToArray());
        }

        Assert.Equal(epub.Entries.Count, epub.Entries.Select(entry => entry.FullName).Distinct().Count());
        var container = TestBook.Read(epub.GetEntry("META-INF/container.xml")!);
        Assert.Equal("EPUB/content.opf", (string?)container.Descendants().Last().Attribute("full-path"));
        var opf = TestBook.Read(epub.GetEntry("EPUB/content.opf")!);
        Assert.Equal("3.0", (string?)opf.Root!.Attribute("version"));
        var identifier = (string?)opf.Root.Attribute("unique-identifier");
        var id = Assert.Single(opf.Descendants(TestBook.Dc + "identifier"));
        Assert.Equal(identifier, (string?)id.Attribute("id"));
        Assert.StartsWith("urn:uuid:", id.Value);
        Assert.Equal("ko", Assert.Single(opf.Descendants(TestBook.Dc + "language")).Value);

        var manifest = opf.Descendants(TestBook.Opf + "item").ToDictionary(
            item => (string)item.Attribute("id")!, item => (string)item.Attribute("href")!);
        Assert.All(manifest.Values, href => Assert.NotNull(epub.GetEntry($"EPUB/{href}")));
        Assert.Equal(TestBook.Parts(epub).Select(entry => entry.FullName),
            opf.Descendants(TestBook.Opf + "itemref").Select(entry => $"EPUB/{manifest[(string)entry.Attribute("idref")!]}"));
        var nav = TestBook.Read(epub.GetEntry("EPUB/nav.xhtml")!);
        Assert.Equal("toc", (string?)Assert.Single(nav.Descendants(TestBook.Xhtml + "nav")).Attribute(TestBook.Ops + "type"));
        PackageValidator.Validate(result.OutputPath!);
    }

    [Theory]
    [InlineData("missing-css", "Styles/book.css")]
    [InlineData("bad-fragment", "제목 ID")]
    [InlineData("duplicate-entry", "중복")]
    public async Task ValidatorRejectsBrokenGeneratedReferences(string mutation, string expectedMessage)
    {
        using var book = new TestBook();
        book.Write("1화\n가나다");
        using var epub = TestBook.Open(await book.Convert());
        string changed = Path.Combine(book.Root, "tampered.epub");
        using (var target = ZipFile.Open(changed, ZipArchiveMode.Create))
        {
            foreach (var entry in epub.Entries)
            {
                if (mutation == "missing-css" && entry.FullName == "EPUB/Styles/book.css")
                    continue;
                var level = entry.FullName == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                using var to = target.CreateEntry(entry.FullName, level).Open();
                if (mutation == "bad-fragment" && entry.FullName == "EPUB/nav.xhtml")
                {
                    var nav = TestBook.Read(entry);
                    nav.Descendants(TestBook.Xhtml + "a").Single().SetAttributeValue("href",
                        "Text/part-000001.xhtml#chapter-9999");
                    nav.Save(to);
                }
                else
                {
                    using var from = entry.Open();
                    from.CopyTo(to);
                }
            }
            if (mutation == "duplicate-entry")
                target.CreateEntry("EPUB/nav.xhtml");
        }

        var error = Assert.Throws<InvalidDataException>(() => PackageValidator.Validate(changed));
        Assert.Contains(expectedMessage, error.Message);
    }
}

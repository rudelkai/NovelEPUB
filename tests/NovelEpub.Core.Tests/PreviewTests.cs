using NovelEpub.Core.Epub;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class PreviewTests
{
    [Fact]
    public async Task PreviewAndConversionShareBlankLineAndExplicitChapterRules()
    {
        using var book = new TestBook();
        book.Write("1화\r\n\r다르게 붙인 제목\n본문");
        var job = new ConversionJob(book.Input, book.Output, Chapters: new ChapterOverrides(
            new Dictionary<long, bool> { [1] = false, [3] = true }));
        var preview = TextPreviewReader.Read(job.InputPath, new(), job.Chapters);
        Assert.False(preview.Truncated);
        Assert.Null(preview.Error);
        Assert.Equal(3, Assert.Single(preview.Blocks, block => block.IsHeading).Line);
        Assert.Single(preview.Blocks, block => block.IsBlank);
        using var epub = TestBook.Open(await new EpubConverter().ConvertAsync(job));
        Assert.Equal(preview.Blocks.Select(block => block.IsBlank ? "\u00A0" : block.Text), TestBook.Text(epub));
        Assert.Equal("다르게 붙인 제목", Assert.Single(TestBook.Blocks(epub), block => block.Name.LocalName == "h1").Value);
    }

    [Fact]
    public void PreviewCapsLinesAndCharactersAndDoesNotClassifyACutLineAsAHeading()
    {
        using var book = new TestBook();
        book.Write(string.Concat(Enumerable.Repeat("본문\r\n", 161)));
        var lines = TextPreviewReader.Read(book.Input, new());
        Assert.True(lines.Truncated);
        Assert.Equal(TextPreviewReader.LineLimit, lines.Blocks.Count);

        string starting = new string(' ', TextPreviewReader.CharacterLimit - 6) + "1화:가나다😀";
        book.Write(starting + new string('z', 160_000));
        var text = TextPreviewReader.Read(book.Input, new());
        Assert.True(text.Truncated);
        Assert.InRange(text.Source.Length, 1, TextPreviewReader.CharacterLimit);
        Assert.False(Assert.Single(text.Blocks).IsHeading);
    }

    [Fact]
    public void PrefixDetectionDoesNotRejectUtf8WhenItsProbeEndsInsideACharacter()
    {
        using var book = new TestBook();
        book.Write("첫 문단\n");
        var prefix = "첫 문단\n";
        book.Write(prefix + new string('x', 128 * 1024 - TestBook.Utf8.GetByteCount(prefix) - 1) + "😀");
        var preview = TextPreviewReader.Read(book.Input, new());
        Assert.Equal("utf-8", preview.Encoding.EncodingName);
        Assert.True(preview.Truncated);
        Assert.Null(preview.Error);
    }

    [Theory]
    [InlineData("@import 'https://example.test/a.css';")]
    [InlineData("body { background: u/**/rl(https://example.test/a.jpg) }")]
    [InlineData("body { background: image-set('remote.jpg' 1x) }")]
    [InlineData("body { background: \\75rl(https://example.test/a.jpg) }")]
    public async Task ExternalResourceSyntaxIsRejectedBeforePublishing(string css)
    {
        using var book = new TestBook();
        book.Write("본문");
        var result = await book.Convert(new() { Style = StylePreset.Custom, CustomCss = css });
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Null(result.OutputPath);
        book.AssertNoTemp();
    }

    [Fact]
    public async Task OfflineCustomCssIsWrittenIntoTheEpub()
    {
        using var book = new TestBook();
        book.Write("본문");
        const string css = "body { line-height: 1.4; color: rgb(0, 0, 0); }";
        using var epub = TestBook.Open(await book.Convert(new() { Style = StylePreset.Custom, CustomCss = css }));
        using var reader = new StreamReader(epub.GetEntry("EPUB/Styles/book.css")!.Open());
        Assert.Contains(css, reader.ReadToEnd());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" \t\n")]
    public async Task CustomPresetUsesTheEditorDefaultsWhenCssIsMissing(string? customCss)
    {
        using var book = new TestBook();
        book.Write("본문\n\n다음 줄");
        using var epub = TestBook.Open(await book.Convert(new() { Style = StylePreset.Custom, CustomCss = customCss }));
        using var reader = new StreamReader(epub.GetEntry("EPUB/Styles/book.css")!.Open());
        Assert.Contains("body { line-height: 1.35; }\np { text-indent: 0.5em; }", reader.ReadToEnd());
    }

    [Fact]
    public async Task ExplicitReadingStyleChangesIndentAndLineHeightInEpubCss()
    {
        using var book = new TestBook();
        book.Write("본문\n\n다음 줄");
        using var epub = TestBook.Open(await book.Convert(new()
        {
            Style = StylePreset.ReaderDefaults, ParagraphIndentEm = 1.5m, LineHeight = 1.4m
        }));
        using var reader = new StreamReader(epub.GetEntry("EPUB/Styles/book.css")!.Open());
        string css = reader.ReadToEnd();
        Assert.Contains("text-indent: 1.5em", css);
        Assert.Contains("line-height: 1.4", css);
        Assert.Contains("p.blank-line { margin: 0; padding: 0; text-indent: 0", css);
    }
}

using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class ParsingTests
{
    [Theory]
    [InlineData("A\nB", BlankLineMode.Preserve, "A|B")]
    [InlineData("A\n\nB", BlankLineMode.Preserve, "A| |B")]
    [InlineData("A\n\n\nB", BlankLineMode.Preserve, "A| | |B")]
    [InlineData("A\n\n\nB", BlankLineMode.Collapse, "A| |B")]
    [InlineData("A\n\n\nB", BlankLineMode.Remove, "A|B")]
    [InlineData("A\n", BlankLineMode.Preserve, "A")]
    [InlineData("A\n\n", BlankLineMode.Preserve, "A| ")]
    [InlineData("\r\n\rA\r\n\t \rB\n \t\n", BlankLineMode.Preserve, " | |A| |B| ")]
    [InlineData("\n　\nA\r\r\tB", BlankLineMode.Collapse, " |A| |\tB")]
    public async Task PhysicalNewlinesAndWhitespaceUseSelectedPolicy(string source, BlankLineMode mode, string expected)
    {
        using var book = new TestBook();
        book.Write(source);
        using var zip = TestBook.Open(await book.Convert(new(BlankLines: mode)));
        Assert.Equal(expected.Split('|'), TestBook.Text(zip));
        Assert.All(TestBook.Blocks(zip).Where(p => (string?)p.Attribute("class") == "blank-line"), p =>
        {
            Assert.Equal("\u00A0", p.Value);
            Assert.Empty(p.Elements());
        });
    }

    [Theory]
    [InlineData(true, false, "A| | ")]
    [InlineData(false, true, " | |A")]
    [InlineData(true, true, "A")]
    public async Task LeadingAndTrailingBlankRunsCanBeTrimmedIndependently(bool leading, bool trailing, string expected)
    {
        using var book = new TestBook();
        book.Write("\n\nA\n\n\n");
        using var epub = TestBook.Open(await book.Convert(new(BlankLines: BlankLineMode.Preserve)
        {
            TrimLeadingBlankLines = leading, TrimTrailingBlankLines = trailing
        }));
        Assert.Equal(expected.Split('|'), TestBook.Text(epub));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n   \n\t\r")]
    public async Task EmptyOrWhitespaceOnlyBookFails(string input)
    {
        using var book = new TestBook();
        book.Write(input);
        var result = await book.Convert();
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Contains("본문이 없습니다", result.Error);
        Assert.Null(result.OutputPath);
        book.AssertNoTemp();
    }

    [Fact]
    public async Task XmlEscapingPreservesTheSourceCharactersAndHorizontalWhitespace()
    {
        using var book = new TestBook();
        string[] original = ["  <&> \"따옴표\" '漢字'  ", "\te\u0301　😀 \u00A0", "\u200B"];
        book.Write(string.Join('\n', original));
        var result = await book.Convert(new() { Style = StylePreset.PreserveWhitespace }, new("제목 <&>", "저자 \"&\""));
        using var epub = TestBook.Open(result);
        Assert.Equal(original, TestBook.Text(epub));
        var metadata = TestBook.Read(epub.GetEntry("EPUB/content.opf")!).Root!.Element(TestBook.Opf + "metadata")!;
        Assert.Equal("제목 <&>", metadata.Element(TestBook.Dc + "title")!.Value);
        Assert.Equal("저자 \"&\"", metadata.Element(TestBook.Dc + "creator")!.Value);
        using var css = new StreamReader(epub.GetEntry("EPUB/Styles/book.css")!.Open());
        Assert.Contains("pre-wrap", css.ReadToEnd());
    }

    [Theory]
    [InlineData('\u0001', "U+0001")]
    [InlineData('\u0000', "U+0000")]
    public async Task IllegalXmlCharacterIdentifiesItsLineAndColumn(char invalid, string label)
    {
        using var book = new TestBook();
        book.Write($"첫줄\r\n가나{invalid}다");
        var result = await book.Convert();
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Contains("2번째 줄 3번째 문자", result.Error);
        Assert.Contains(label, result.Error);
        book.AssertNoTemp();
    }
}

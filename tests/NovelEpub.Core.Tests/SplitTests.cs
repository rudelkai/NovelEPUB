using System.Globalization;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class SplitTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(100)]
    public async Task LargeInputsKeepEveryParagraphInOrderedPartsWithinTheByteLimit(int mebibytes)
    {
        using var book = new TestBook();
        string paragraph = string.Concat(Enumerable.Repeat("한글<&> 😀  원문 ", 48));
        byte[] line = TestBook.Utf8.GetBytes(paragraph + "\n");
        int count = (mebibytes * 1024 * 1024 + line.Length - 1) / line.Length;
        using (var input = File.Create(book.Input))
        {
            for (int lineNumber = 0; lineNumber < count; lineNumber++)
                input.Write(line);
            input.Write("끝"u8);
        }

        var result = await book.Convert();
        using var epub = TestBook.Open(result);
        var parts = TestBook.Parts(epub);
        Assert.True(parts.Length > 1);
        Assert.Equal(result.PartCount, parts.Length);
        int paragraphs = 0;
        foreach (var entry in parts)
        {
            Assert.InRange(entry.Length, 1, 256 * 1024);
            var blocks = TestBook.Read(entry).Root!.Element(TestBook.Xhtml + "body")!.Elements().ToArray();
            Assert.NotEmpty(blocks);
            foreach (var block in blocks)
            {
                Assert.Equal(paragraphs == count ? "끝" : paragraph, block.Value);
                paragraphs++;
            }
        }
        Assert.Equal(count + 1, paragraphs);
    }

    [Fact]
    public async Task SizeIncludesEscapingAndContinuationNeverSplitsGraphemes()
    {
        using var book = new TestBook();
        const int limit = 700;
        string paragraph = string.Concat(Enumerable.Repeat("하\u0301👩‍👩‍👧‍👦<&>", 250));
        book.Write(paragraph + "\n다음 문단");
        var options = new ConversionOptions(TargetXhtmlBytes: 500, MaxXhtmlBytes: limit);
        var result = await book.Convert(options);
        using var epub = TestBook.Open(result);
        Assert.Contains(result.Warnings, warning => warning.Contains("문단으로 분할"));
        Assert.All(TestBook.Parts(epub), part => Assert.InRange(part.Length, 1, limit));
        var blocks = TestBook.Blocks(epub);
        Assert.Equal("다음 문단", blocks[^1].Value);
        var fragments = blocks[..^1];
        Assert.True(fragments.Length > 1);
        Assert.Null(fragments[0].Attribute("class"));
        Assert.All(fragments[1..], p => Assert.Equal("continuation", (string?)p.Attribute("class")));
        Assert.Equal(paragraph, string.Concat(fragments.Select(p => p.Value)));
        var boundaries = StringInfo.ParseCombiningCharacters(paragraph).ToHashSet();
        int offset = 0;
        foreach (var block in fragments)
        {
            Assert.Contains(offset, boundaries);
            offset += block.Value.Length;
        }
    }

    [Theory]
    [InlineData("앞 문장. ", "앞 문장.")]
    [InlineData("앞 문단 ", "앞 문단 ")]
    public async Task LongLinesPreferSentenceAndWhitespaceBoundaries(string beginning, string expectedFirst)
    {
        using var book = new TestBook();
        string paragraph = beginning + new string('x', 1800);
        book.Write(paragraph);
        using var epub = TestBook.Open(await book.Convert(new(TargetXhtmlBytes: 550, MaxXhtmlBytes: 700)));
        var blocks = TestBook.Blocks(epub);
        Assert.Equal(expectedFirst, blocks[0].Value);
        Assert.Equal(paragraph, string.Concat(blocks.Select(block => block.Value)));
    }

    [Theory]
    [InlineData(BlankLineMode.Preserve, 3)]
    [InlineData(BlankLineMode.Collapse, 1)]
    [InlineData(BlankLineMode.Remove, 0)]
    public async Task PartBoundariesKeepBlankRunAndKeepHeadingWithFirstParagraphWhenPossible(BlankLineMode mode, int blanks)
    {
        using var book = new TestBook();
        string longLine = new('가', 115);
        string body = new('나', 110);
        book.Write($"{longLine}\n\n\t\n\n1화\n{body}\n{longLine}");
        var result = await book.Convert(new(BlankLines: mode, TargetXhtmlBytes: 625, MaxXhtmlBytes: 1000));
        using var epub = TestBook.Open(result);
        var parts = TestBook.Parts(epub).Select(entry =>
            TestBook.Read(entry).Root!.Element(TestBook.Xhtml + "body")!.Elements().ToArray()).ToArray();
        Assert.True(parts.Length > 1);
        Assert.All(parts, part => Assert.Contains(part, p => p.Value != "\u00A0"));
        Assert.Equal(new[] { longLine }.Concat(Enumerable.Repeat("\u00A0", blanks)).Concat(["1화", body, longLine]),
            TestBook.Text(epub));
        var heading = Assert.Single(parts, part => part.Any(p => p.Name.LocalName == "h1"));
        Assert.Contains(heading, h => h.Value == body);
    }

    [Fact]
    public async Task PathologicalSingleLineAndOversizedGraphemeFailExplicitly()
    {
        using var book = new TestBook();
        book.Write(new string('z', 2 * 1024 * 1024 + 1));
        var longLine = await book.Convert();
        Assert.Equal(ConversionStatus.Failed, longLine.Status);
        Assert.Contains("최대 길이", longLine.Error);
        book.Write("가" + new string('\u0301', 600));
        var oversized = await book.Convert(new(TargetXhtmlBytes: 500, MaxXhtmlBytes: 700));
        Assert.Equal(ConversionStatus.Failed, oversized.Status);
        Assert.Contains("한 글자 묶음", oversized.Error);
        book.AssertNoTemp();
    }
}

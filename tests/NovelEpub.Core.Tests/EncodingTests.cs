using System.Text;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class EncodingTests
{
    static EncodingTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Theory]
    [InlineData("utf-8", 65001)]
    [InlineData("utf-16le", 1200)]
    [InlineData("utf-16be", 1201)]
    [InlineData("utf-32le", 12000)]
    [InlineData("utf-32be", 12001)]
    public async Task BomPrecedesHeuristicsAndOnlyLeadingSignatureIsConsumed(string name, int codePage)
    {
        using var book = new TestBook();
        const string source = "\uFEFF한글 😀";
        var encoding = Encoding.GetEncoding(codePage);
        File.WriteAllBytes(book.Input, [.. encoding.GetPreamble(), .. encoding.GetBytes(source)]);

        var detection = EncodingDetector.Detect(book.Input);
        Assert.Equal(name, detection.EncodingName);
        Assert.Equal(EncodingConfidence.ByteOrderMark, detection.Confidence);
        Assert.True(detection.HasBom);
        using var epub = TestBook.Open(await book.Convert());
        Assert.Equal([source], TestBook.Text(epub));
    }

    [Fact]
    public async Task AsciiAndUtf8WithoutBomAreDetectedAcrossDecoderAndLineBuffers()
    {
        using var book = new TestBook();
        book.Write("ASCII");
        Assert.Equal(EncodingConfidence.Utf8Compatible, EncodingDetector.Detect(book.Input).Confidence);

        string first = new string('x', 8191);
        string second = new string('a', 8190) + "가𠀋";
        book.Write($"{first}\r\n{second}\r마지막");
        var result = await book.Convert();
        Assert.Equal("utf-8", result.Encoding?.EncodingName);
        Assert.False(result.Encoding?.HasBom);
        using var epub = TestBook.Open(result);
        Assert.Equal([first, second, "마지막"], TestBook.Text(epub));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cp949ExtensionDecodesButCommonAreaRemainsAnEstimate(bool common)
    {
        using var book = new TestBook();
        string expected = new string('x', 16383) + (common ? "한글 漢字" : "뷁");
        File.WriteAllBytes(book.Input, Encoding.GetEncoding(949).GetBytes(expected));
        var automatic = await book.Convert();
        using var epub = TestBook.Open(automatic);
        Assert.Equal(EncodingConfidence.LegacyGuess, automatic.Encoding?.Confidence);
        Assert.Equal("cp949", automatic.Encoding?.EncodingName);
        Assert.NotEmpty(automatic.Warnings);
        Assert.Equal([expected], TestBook.Text(epub));
        Assert.Equal(common, automatic.Encoding!.Candidates.Contains("euc-kr"));

        var manual = await book.Convert(new(EncodingName: "euc-kr"));
        if (common)
        {
            using var euc = TestBook.Open(manual);
            Assert.Equal(EncodingConfidence.Manual, manual.Encoding?.Confidence);
            Assert.Equal([expected], TestBook.Text(euc));
        }
        else
        {
            Assert.Equal(ConversionStatus.Failed, manual.Status);
            Assert.Contains("EUC-KR", manual.Error);
        }
    }

    [Theory]
    [InlineData("utf-16le", false)]
    [InlineData("utf-16be", true)]
    public async Task Utf16WithoutBomNeedsExplicitSelection(string name, bool bigEndian)
    {
        using var book = new TestBook();
        const string source = "ASCII와 한글";
        File.WriteAllBytes(book.Input, new UnicodeEncoding(bigEndian, false).GetBytes(source));

        var result = await book.Convert();
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Equal(EncodingConfidence.RequiresSelection, result.Encoding?.Confidence);
        Assert.Equal(name, result.Encoding!.Candidates[0]);
        using var epub = TestBook.Open(await book.Convert(new(EncodingName: name)));
        Assert.Equal([source], TestBook.Text(epub));
    }

    [Fact]
    public async Task BadBytesAndMismatchedBomFailWithoutReplacingBytesOrLeavingOutput()
    {
        using var book = new TestBook();
        byte[] incomplete = [.. TestBook.Utf8.GetBytes("정상\n"), 0xF0, 0x90];
        File.WriteAllBytes(book.Input, incomplete);
        var bad = await book.Convert(new(EncodingName: "utf-8"));
        Assert.Equal(ConversionStatus.Failed, bad.Status);
        Assert.Contains("바이트", bad.Error);
        Assert.Equal(incomplete, File.ReadAllBytes(book.Input));
        book.AssertNoTemp();

        File.WriteAllBytes(book.Input, [0x81]);
        Assert.Equal(EncodingConfidence.RequiresSelection, EncodingDetector.Detect(book.Input).Confidence);

        File.WriteAllBytes(book.Input, [0x11, 0, 0x03, 0x02, 0x04]);
        Assert.Empty(EncodingDetector.Detect(book.Input).Candidates);

        File.WriteAllBytes(book.Input, [0xEF, 0xBB, 0xBF, 0x31]);
        var mismatch = await book.Convert(new(EncodingName: "cp949"));
        Assert.Equal(ConversionStatus.Failed, mismatch.Status);
        Assert.Contains("BOM", mismatch.Error);
        book.AssertNoTemp();
    }
}

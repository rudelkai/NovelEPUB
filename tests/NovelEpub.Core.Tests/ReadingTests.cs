using NovelEpub.Core.Models;
using NovelEpub.Core.Reading;

namespace NovelEpub.Core.Tests;

public sealed class ReadingTests
{
    [Fact]
    public async Task WholeBookAndSplitEpubPreserveAllContentAndLocations()
    {
        using var b = new TestBook();
        string text = "제1화\n\n" + string.Concat(Enumerable.Repeat("새벽 열차 🚃 & <달> ", 550)) + "끝\n" +
            string.Join("\n", Enumerable.Range(1, 400).Select(i => $"그 다음 {i}번째 문단입니다."));
        b.Write(text);
        var result = await b.Convert(new ConversionOptions(TargetXhtmlBytes: 700, MaxXhtmlBytes: 950));
        Assert.True(result.PartCount > 2);
        foreach (string path in new[] { b.Input, result.OutputPath! })
        {
            using var doc = ReadingDocument.Open(path);
            Assert.True(doc.Count > 400);
            var builder = new System.Text.StringBuilder();
            for (int i = 0; i < doc.Count; i++)
            {
                var block = doc.Read(i);
                if (!block.Continued && i > 0) builder.Append('\n');
                builder.Append(block.Text);
                Assert.Equal(new TextPoint(i), doc.Restore(doc.Locate(new(i))));
            }
            Assert.Equal(text, builder.ToString());
            Assert.NotEmpty(doc.Chapters);
        }
    }

    [Fact]
    public void NeverAcceptsChangedFileOrWrongEncoding()
    {
        using var b = new TestBook();
        b.Write("열차가 도착했어요.");
        Assert.Throws<InvalidDataException>(() => ReadingDocument.Open(b.Input, new string('0', 64)));
        Assert.Throws<OperationCanceledException>(() => ReadingDocument.Open(b.Input, token: new CancellationToken(true)));
        using var source = ReadingDocument.Open(b.Input);
        Assert.Equal(default, source.Restore(source.Locate(new(0, 2)) with { Encoding = "cp949" }));
    }
}

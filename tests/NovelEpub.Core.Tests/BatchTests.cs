using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class BatchTests
{
    [Fact]
    public async Task ConcurrentJobsReserveDistinctNamesWithoutModifyingInputOrExistingOutput()
    {
        using var book = new TestBook();
        book.Write("한글 소설\n原文");
        Directory.CreateDirectory(book.Output);
        var original = File.ReadAllBytes(book.Input);
        string existing = Path.Combine(book.Output, "한글 소설.epub");
        string directoryCollision = Path.Combine(book.Output, "한글 소설 (2).epub");
        File.WriteAllText(existing, "기존 파일");
        Directory.CreateDirectory(directoryCollision);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => book.Convert()));
        Assert.All(results, result => Assert.True(result.Status == ConversionStatus.Succeeded, result.Error));
        var filenames = results.Select(result => Path.GetFileName(result.OutputPath)!).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "한글 소설 (3).epub", "한글 소설 (4).epub", "한글 소설 (5).epub", "한글 소설 (6).epub" }, filenames);
        Assert.Equal("기존 파일", File.ReadAllText(existing));
        Assert.Equal(original, File.ReadAllBytes(book.Input));
        book.AssertNoTemp();
        foreach (var result in results)
            PackageValidator.Validate(result.OutputPath!);
    }

    [Fact]
    public async Task ExplicitOverwriteCommitsOnlyAfterValidationAndCancellationLeavesExistingBook()
    {
        using var book = new TestBook();
        book.Write("검증할 원문");
        Directory.CreateDirectory(book.Output);
        string existing = Path.Combine(book.Output, "한글 소설.epub");
        File.WriteAllText(existing, "기존");

        using var cancel = new CancellationTokenSource();
        var progress = new InlineProgress(update =>
        {
            if (update.Stage == ConversionStage.Validating)
                cancel.Cancel();
        });
        var cancelled = await book.Convert(new() { Overwrite = true }, progress: progress, token: cancel.Token);
        Assert.Equal(ConversionStatus.Cancelled, cancelled.Status);
        Assert.Equal("기존", File.ReadAllText(existing));
        book.AssertNoTemp();

        var overwritten = await book.Convert(new() { Overwrite = true });
        using var epub = TestBook.Open(overwritten);
        Assert.Equal(existing, overwritten.OutputPath);
        Assert.Equal(["검증할 원문"], TestBook.Text(epub));
        Assert.Equal("검증할 원문", File.ReadAllText(book.Input));
    }

    [Fact]
    public async Task InvalidDestinationAndFailedInputDoNotPreventNextJob()
    {
        using var book = new TestBook();
        book.Write("본문");
        string fileAsFolder = Path.Combine(book.Root, "blocked");
        File.WriteAllText(fileAsFolder, "출력 폴더와 이름이 겹치는 파일");
        var converter = new EpubConverter();
        var failed = await converter.ConvertAsync(new(book.Input, fileAsFolder));
        Assert.Equal(ConversionStatus.Failed, failed.Status);
        Assert.Null(failed.OutputPath);
        Assert.NotNull(failed.Error);

        using (File.Open(book.Input, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var locked = await converter.ConvertAsync(new(book.Input, book.Output));
            Assert.Equal(ConversionStatus.Failed, locked.Status);
            Assert.NotNull(locked.Error);
        }

        var stages = new List<ConversionStage>();
        var next = await converter.ConvertAsync(new(book.Input, book.Output),
            new InlineProgress(update =>
            {
                if (stages.Count == 0 || stages[^1] != update.Stage)
                    stages.Add(update.Stage);
            }));
        using var epub = TestBook.Open(next);
        Assert.Equal(["본문"], TestBook.Text(epub));
        Assert.Equal(Enum.GetValues<ConversionStage>(), stages);
        book.AssertNoTemp();
    }

    [Fact]
    public async Task InputOnlyAcceptsTxtAndAlreadyCancelledJobDoesNotWriteAnything()
    {
        using var book = new TestBook();
        book.Write("원문");
        var converter = new EpubConverter();
        var invalid = await converter.ConvertAsync(new(Path.ChangeExtension(book.Input, ".epub"), book.Output));
        Assert.Equal(ConversionStatus.Failed, invalid.Status);
        Assert.Contains("TXT", invalid.Error);
        var cancelled = await book.Convert(token: new CancellationToken(canceled: true));
        Assert.Equal(ConversionStatus.Cancelled, cancelled.Status);
        Assert.False(Directory.Exists(book.Output));
    }

    private sealed class InlineProgress(Action<ConversionProgress> report) : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value) => report(value);
    }
}

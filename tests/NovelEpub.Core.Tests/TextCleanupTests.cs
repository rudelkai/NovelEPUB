using System.Text;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Tests;

public sealed class TextCleanupTests
{
    [Fact]
    public async Task CleanupIsOptInAndPreservesApostrophesUnitsAndChapterText()
    {
        using var book = new TestBook();
        const string heading = "1화: 「원문」";
        const string original = "　\t 「비가 와요.」 \"얼른 들어가요.\" '용기'를 시험했다. Don't. 12\".";
        book.Write(heading + "\n" + original);

        using (var preserved = TestBook.Open(await book.Convert()))
            Assert.Equal([heading, original], TestBook.Text(preserved));

        var rules = TextCleanupRules.NormalizeQuotes | TextCleanupRules.TrimLeadingSpaces;
        using var cleaned = TestBook.Open(await book.Convert(new() { Cleanup = rules }));
        Assert.Equal([heading, "“비가 와요.” “얼른 들어가요.” ‘용기’를 시험했다. Don't. 12\"."], TestBook.Text(cleaned));
    }

    [Fact]
    public async Task LowOpeningQuotesTurnIntoPairedOpeningAndClosingQuotes()
    {
        using var book = new TestBook();
        book.Write("„Guten Tag!“ ‚Ja!‘ 「대사 속 『인용』」");
        using var epub = TestBook.Open(await book.Convert(new() { Cleanup = TextCleanupRules.NormalizeQuotes }));
        Assert.Equal(["“Guten Tag!” ‘Ja!’ “대사 속 ‘인용’”"], TestBook.Text(epub));
    }

    [Fact]
    public async Task JoiningNeverCrossesBlankLinesHeadingsSceneBreaksOrIndentation()
    {
        using var book = new TestBook();
        book.Write("""
            어두운 숲을 지나 낡은 성벽을
            따라서 마을로 내려갔다.
            공백 앞에 끊긴 것처럼 보이는 문장

            경계를 넘어가지 않는다.
            장면 전환 앞에서 멈춘 문장
            * * *
            첫 회차가 나오기 전의 문장
            제1화 - 시작
            고요한 해변을 내려다보던 사람
             새 문단처럼 들여쓴 줄.
            """);

        var options = new ConversionOptions(BlankLines: BlankLineMode.Remove, Chapters: ChapterMode.Disabled)
        {
            Cleanup = TextCleanupRules.JoinWrappedLines | TextCleanupRules.TrimLeadingSpaces
        };
        using var zip = TestBook.Open(await book.Convert(options));
        Assert.Equal([
            "어두운 숲을 지나 낡은 성벽을 따라서 마을로 내려갔다.",
            "공백 앞에 끊긴 것처럼 보이는 문장", "경계를 넘어가지 않는다.",
            "장면 전환 앞에서 멈춘 문장", "* * *", "첫 회차가 나오기 전의 문장",
            "제1화 - 시작", "고요한 해변을 내려다보던 사람", "새 문단처럼 들여쓴 줄."
        ], TestBook.Text(zip));
    }

    [Fact]
    public async Task DialogueSplitsAdjacentSpeakersButKeepsInlineQuotesAndAttribution()
    {
        using var book = new TestBook();
        book.Write("""
            "안녕." "오랜만이야." 둘은 웃었다.
            그는 "오래된 약속"이라는 말을 조용히 되뇌었다.
            "내일 보자."라고 그녀가 말했다.
            「먼저 가.」그는 문을 닫았다.「그래.」
            """);
        using var epub = TestBook.Open(await book.Convert(new() { Cleanup = TextCleanupRules.SplitDialogue }));
        Assert.Equal([
            "\"안녕.\"", "\"오랜만이야.\"", "둘은 웃었다.",
            "그는 \"오래된 약속\"이라는 말을 조용히 되뇌었다.", "\"내일 보자.\"라고 그녀가 말했다.",
            "「먼저 가.」", "그는 문을 닫았다.", "「그래.」"
        ], TestBook.Text(epub));
    }

    [Fact]
    public async Task ParagraphSpacingAddsOneBlankAndDoesNotOverrideChapterEdges()
    {
        using var book = new TestBook();
        book.Write("제1화\n본문 하나\n본문 둘\n\n\n본문 셋\n제2화\n본문 넷");
        var options = new ConversionOptions(BlankLines: BlankLineMode.Preserve)
        {
            Cleanup = TextCleanupRules.NormalizeParagraphSpacing
        };
        using var epub = TestBook.Open(await book.Convert(options));
        Assert.Equal(["제1화", "본문 하나", "\u00A0", "본문 둘", "\u00A0", "본문 셋", "제2화", "본문 넷"], TestBook.Text(epub));
    }

    [Fact]
    public async Task LongParagraphSplitsAtSentencesWithoutCuttingQuotedSpeechOrDecimals()
    {
        using var book = new TestBook();
        const string source =
            "곧 출발할 시간이다. 길 위에는 눈이 3.14센티미터 쌓여 있었다. “아무도 없어. 여긴 정말 조용해. 가지 말고 조금만 더 기다려.” 그는 숨을 고르고 다시 앞으로 걸음을 옮겼다.";
        string longSentence = new('가', 300);
        book.Write(source + "\n" + longSentence);
        var options = new ConversionOptions { Cleanup = TextCleanupRules.SplitLongParagraphs, ParagraphLength = 40 };
        using var epub = TestBook.Open(await book.Convert(options));
        var paragraphs = TestBook.Text(epub);
        Assert.True(paragraphs.Length > 2);
        Assert.Equal(source, string.Join(' ', paragraphs[..^1]));
        Assert.Contains(paragraphs, line => line.Contains("“아무도 없어. 여긴 정말 조용해. 가지 말고 조금만 더 기다려.”"));
        Assert.Contains(paragraphs, line => line.Contains("3.14센티미터"));
        Assert.Equal(longSentence, paragraphs[^1]);
    }

    [Fact]
    public async Task PreviewEpubAndNumberedTxtCopyUseTheSameCleanup()
    {
        using var book = new TestBook();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string input = "제1화\r\n\t 「어서 와.」 「기다렸어.」\r\n그녀가 앉았다.";
        File.WriteAllBytes(book.Input, Encoding.GetEncoding(949).GetBytes(input));
        byte[] original = File.ReadAllBytes(book.Input);
        var options = new ConversionOptions { Cleanup = TextCleanupRules.All, ParagraphLength = 80 };
        var preview = TextPreviewReader.Read(book.Input, options);
        Assert.Null(preview.Error);
        Assert.Equal(input, preview.Source);
        Assert.Equal("cp949", preview.Encoding.EncodingName);
        string[] expected = ["제1화", "“어서 와.”", "\u00A0", "“기다렸어.”", "\u00A0", "그녀가 앉았다."];
        Assert.Equal(expected, preview.Blocks.Select(item => item.IsBlank ? "\u00A0" : item.Text));
        using var epub = TestBook.Open(await book.Convert(options));
        Assert.Equal(expected, TestBook.Text(epub));

        var job = new TextCleanupJob(book.Input, book.Output, options with { Overwrite = true });
        var first = await TextCleanupExporter.SaveAsync(job);
        Assert.True(first.Status == ConversionStatus.Succeeded, first.Error);
        var second = await TextCleanupExporter.SaveAsync(job);
        Assert.True(second.Status == ConversionStatus.Succeeded, second.Error);
        Assert.EndsWith(" - 정리 (2).txt", second.OutputPath);
        Assert.Equal(expected.Select(item => item == "\u00A0" ? "" : item), File.ReadAllLines(second.OutputPath!));
        Assert.Equal(original, File.ReadAllBytes(book.Input));
        book.AssertNoTemp();
    }

    [Fact]
    public async Task FullComparisonShowsChangesPastBothPreviewLimitsAndMatchesSavedTxt()
    {
        using var book = new TestBook();
        string[] source = [.. Enumerable.Repeat(new string('한', 220) + ".", 190), """  "인용문." """,
            "어두운 숲을 지나 낡은 성벽을", "따라 마을로 내려갔다.", "* * *", "", "",
            "\"안녕.\" \"잘 있었어?\"", "마지막 문장."];
        book.Write(string.Join("\r\n", source));
        var options = new ConversionOptions(BlankLines: BlankLineMode.Collapse)
        {
            Cleanup = TextCleanupRules.NormalizeQuotes | TextCleanupRules.TrimLeadingSpaces |
                      TextCleanupRules.JoinWrappedLines | TextCleanupRules.SplitDialogue
        };

        var result = TextCleanupComparison.Read(book.Input, options);
        var saved = await TextCleanupExporter.SaveAsync(new(book.Input, book.Output, options));
        Assert.True(saved.Status == ConversionStatus.Succeeded, saved.Error);
        Assert.Equal(source, result.Rows.Select(row => row.Original).OfType<string>());
        Assert.Equal(File.ReadAllLines(saved.OutputPath!), result.Rows.Select(row => row.Result).OfType<string>());
        Assert.Equal(190, result.ChangeStarts[0]);
        Assert.Contains(result.Rows, row => row.Original == "따라 마을로 내려갔다." && row.Result is null);
        Assert.Contains(result.Rows, row => row.Original is null && row.Result == "“잘 있었어?”");
        Assert.False(result.Rows[^1].Changed);
    }

    [Fact]
    public void FullComparisonAlignsInsertedBlanksAndReportsIdenticalText()
    {
        using var book = new TestBook();
        book.Write("첫 문단.\n다음 문단.");
        Assert.Empty(TextCleanupComparison.Read(book.Input, new()).ChangeStarts);

        var spaced = TextCleanupComparison.Read(book.Input, new() { Cleanup = TextCleanupRules.NormalizeParagraphSpacing });
        Assert.Equal([1], spaced.ChangeStarts);
        Assert.Equal(new CleanupComparisonRow(null, ""), spaced.Rows[1]);
        Assert.Equal(new CleanupComparisonRow("다음 문단.", "다음 문단."), spaced.Rows[2]);
    }

    [Fact]
    public async Task MergedFilesStaySeparateEvenWhenJoiningAndCancellingTxtLeavesNoCopy()
    {
        using var book = new TestBook();
        book.Write("아직 문장의 끝까지 가지 못한 첫 파일");
        string second = Path.Combine(book.Root, "둘째.txt");
        File.WriteAllText(second, "여기는 다음 파일이다.");
        var options = new ConversionOptions { Cleanup = TextCleanupRules.JoinWrappedLines };
        var merged = await new EpubConverter().MergeAsync(new([new(book.Input), new(second)], book.Output, "합본", options,
            IncludeFileHeadings: false));
        using var epub = TestBook.Open(merged);
        Assert.Equal(["아직 문장의 끝까지 가지 못한 첫 파일", "여기는 다음 파일이다."], TestBook.Text(epub));
        Assert.Equal(2, merged.PartCount);

        using var stop = new CancellationTokenSource();
        var cancelled = await TextCleanupExporter.SaveAsync(new(book.Input, book.Output, options),
            new InlineProgress(value => { if (value.Stage == ConversionStage.Converting) stop.Cancel(); }), stop.Token);
        Assert.Equal(ConversionStatus.Cancelled, cancelled.Status);
        Assert.Empty(Directory.EnumerateFiles(book.Output, "*.txt"));
        book.AssertNoTemp();
    }

    private sealed class InlineProgress(Action<ConversionProgress> callback) : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value) => callback(value);
    }
}

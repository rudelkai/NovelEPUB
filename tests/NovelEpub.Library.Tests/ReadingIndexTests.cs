using NovelEpub.Core.Models;
using NovelEpub.Core.Reading;

namespace NovelEpub.Library.Tests;

public sealed partial class LibraryTest
{
    private static string ReaderText => "제1장 기차\n" + string.Join('\n', Enumerable.Range(1, 1024)
        .Select(i => $"{i}번째 자리에서 바라본 풍경. 한글과 English, 漢字."));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadingIndexReopensAtSavedPointAndPreservesPagesAndChapters(bool epub)
    {
        string path = Write("풍경.txt", ReaderText);
        string id;
        ReadingPlace saved;
        ChapterLink[] toc;
        int count;
        TextPoint[] pages = [new(0), new(150, 3), new(640), new(800, 2)];
        string[] expected;
        using (var library = Open())
        {
            id = (await library.ImportTextAsync(path)).BookId;
            if (epub) await library.ConvertAsync(id, Defaults);
            var book = library.GetBook(id);
            var edition = library.FindReaderCandidate(book, Defaults);
            Assert.Equal(epub, edition != null);
            using var doc = library.OpenReader(book, edition, book.Source!.Locations[0], Defaults, "auto", null);
            Assert.True(doc.HasPersistentIndex);
            Assert.False(doc.ReusedIndex);
            count = doc.Count;
            toc = doc.Chapters.ToArray();
            expected = Enumerable.Range(0, count).Select(i => doc.Read(i).Text).ToArray();
            saved = doc.Locate(new(895, 3));
            library.SavePosition(id, epub ? "EPUB" : "TXT", edition?.Sha256 ?? book.Source.Sha256, saved);
            doc.SavePages("두 쪽", pages, default);
        }
        using var reopened = Open();
        var details = reopened.GetBook(id);
        var place = reopened.ReadPosition(id)!.Place;
        using (var doc = reopened.OpenReader(details, reopened.FindReaderCandidate(details, Defaults),
            details.Source!.Locations[0], Defaults, place.Encoding ?? "auto", place))
        {
            Assert.True(doc.ReusedIndex);
            Assert.Equal(saved.Position, doc.Restore(place));
            Assert.Equal(saved, doc.Locate(saved.Position));
            Assert.Equal(toc, doc.Chapters);
            Assert.Equal(count, doc.Count);
            Assert.Equal(pages, doc.LoadPages("두 쪽", default));
            Assert.Null(doc.LoadPages("새 글꼴", default));
            var verify = doc.VerifySourceAsync(default);
            Assert.Equal(expected, Enumerable.Range(0, count).Reverse().Select(i => doc.Read(i).Text).Reverse());
            Assert.True(await verify);
            Assert.True(await doc.VerifySourceAsync(default));
        }
        var folder = Path.Combine(reopened.Root, ".reader-cache", id);
        string other = Path.Combine(folder, "보존.txt");
        File.WriteAllText(other, "다른 파일");
        await reopened.DeleteBooksAsync([id], false);
        Assert.Equal([other], Directory.GetFiles(folder));
        Assert.Equal(ReaderText, File.ReadAllText(path));
    }

    [Fact]
    public async Task ReaderInfersMissingEpubChaptersOnceWithoutEditingTheBook()
    {
        using var library = Open();
        var profile = new LibraryProfile(new ConversionOptions(Chapters: ChapterMode.Disabled));
        string path = Write("구름.txt", "서문\n구름 001화\n본문\n구름 2화가 끝났다.\n구름 002화\n다음 문단");
        string id = (await library.ImportTextAsync(path)).BookId;
        await library.ConvertAsync(id, profile);
        var book = library.GetBook(id);
        var edition = library.FindReaderCandidate(book, profile)!;
        Assert.NotNull(edition);
        ReadingDocument Read() => library.OpenReader(book, edition, book.Source!.Locations[0], profile, "auto", null);
        foreach (bool reuse in new[] { false, true })
        {
            using var doc = Read();
            Assert.Equal(reuse, doc.ReusedIndex);
            Assert.Equal(["구름 001화", "구름 002화"], doc.Chapters.Select(c => c.Title));
            Assert.Equal([1, 4], doc.Chapters.Select(c => c.Point.Block));
            Assert.False(doc.Read(1).Heading);
            Assert.True(await doc.VerifySourceAsync(default));
        }
    }

    [Fact]
    public async Task ReadingIndexInvalidatesOnTimestampAndParsingChanges()
    {
        using var library = Open();
        string path = Write("시각.txt", ReaderText);
        var book = library.GetBook((await library.ImportTextAsync(path)).BookId);
        var source = book.Source!;
        ReadingDocument Read(LibraryProfile profile) => library.OpenReader(book, null, source.Locations[0], profile, "auto", null);
        using (var first = Read(Defaults)) first.SavePages("A", [new(0)], default);
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(-1));
        using (var changed = Read(Defaults))
        {
            Assert.False(changed.ReusedIndex);
            Assert.Null(changed.LoadPages("A", default));
        }
        var edited = Defaults with { ChapterEdits = new() { [4] = true }, ChapterSourceSha256 = source.Sha256 };
        using (var changed = Read(edited))
        {
            Assert.False(changed.ReusedIndex);
            Assert.True(changed.Read(3).Heading);
        }
        using (var warm = Read(edited)) Assert.True(warm.ReusedIndex);
        File.AppendAllText(path, "\n추가");
        Assert.Throws<ReadingFileChangedException>(() => Read(edited));
        Assert.Equal(Availability.Changed, library.GetBook(book.Id).Source!.Locations[0].Availability);
    }

    [Fact]
    public async Task ReadingIndexSameLengthAndTimeStillChecksFullHashInBackground()
    {
        using var library = Open();
        string path = Write("검증.txt", ReaderText);
        var book = library.GetBook((await library.ImportTextAsync(path)).BookId);
        ReadingDocument Read() => library.OpenReader(book, null, book.Source!.Locations[0], Defaults, "auto", null);
        using (var first = Read()) first.SavePages("A", [new(0)], default);
        var stamp = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, ReaderText.Replace("기차", "마차"));
        File.SetLastWriteTimeUtc(path, stamp);
        using (var warm = Read())
        {
            Assert.True(warm.ReusedIndex);
            Assert.False(await warm.VerifySourceAsync(default));
        }
        Assert.Empty(Directory.GetFiles(Path.Combine(library.Root, ".reader-cache", book.Id)));
        Assert.Throws<ReadingFileChangedException>(() => Read());
    }

    [Fact]
    public async Task ReadingIndexDamagedHeaderLandingAndPageMapRebuildIndependently()
    {
        using var library = Open();
        var book = library.GetBook((await library.ImportTextAsync(Write("손상.txt", ReaderText))).BookId);
        ReadingDocument Read() => library.OpenReader(book, null, book.Source!.Locations[0], Defaults, "auto", null);
        using (var first = Read()) first.SavePages("A", [new(0)], default);
        string index = Assert.Single(Directory.GetFiles(library.Root, "*.nri", SearchOption.AllDirectories));
        File.WriteAllBytes(index + ".pages", [1, 2]);
        using (var warm = Read())
        {
            Assert.True(warm.ReusedIndex);
            Assert.Null(warm.LoadPages("A", default));
        }
        File.WriteAllBytes(index, [0, 1]);
        using (var rebuilt = Read()) Assert.False(rebuilt.ReusedIndex);
        using (var file = File.OpenWrite(index)) file.Write(new byte[128]);
        using (var second = Read())
        {
            Assert.False(second.ReusedIndex);
            Assert.Contains("기차", second.Read(0).Text);
        }
        using (var third = Read()) Assert.True(third.ReusedIndex);
    }

    [Fact]
    public async Task ReadingIndexReadsDistantChunksOnlyWhenRequested()
    {
        using var library = Open();
        var book = library.GetBook((await library.ImportTextAsync(Write("구간.txt", ReaderText))).BookId);
        ReadingDocument Read(ReadingPlace? saved) =>
            library.OpenReader(book, null, book.Source!.Locations[0], Defaults, "auto", saved);
        ReadingPlace end;
        using (var first = Read(null)) end = first.Locate(new(900));
        string index = Assert.Single(Directory.GetFiles(library.Root, "*.nri", SearchOption.AllDirectories));
        // Simulate damage far from the restored position. Seeking to the end must not decompress the start.
        using (var file = File.OpenWrite(index)) file.Write(new byte[128]);
        using (var warm = Read(end))
        {
            Assert.True(warm.ReusedIndex);
            Assert.Contains("900번째", warm.Read(warm.Restore(end).Block).Text);
            Assert.True(await warm.VerifySourceAsync(default));
            Assert.Throws<InvalidDataException>(() => warm.Read(0));
            Assert.False(File.Exists(index));
        }
        using var rebuilt = Read(end);
        Assert.False(rebuilt.ReusedIndex);
        Assert.Contains("기차", rebuilt.Read(0).Text);
    }

    [Fact]
    public async Task ReadingIndexUnwritableCacheFallsBackAndCancellationDoesNotPublish()
    {
        using var library = Open();
        var book = library.GetBook((await library.ImportTextAsync(Write("읽기.txt", ReaderText))).BookId);
        var folder = Path.Combine(library.Root, ".reader-cache");
        ReadingDocument Read(CancellationToken token) =>
            library.OpenReader(book, null, book.Source!.Locations[0], Defaults, "auto", null, token);
        Assert.Throws<OperationCanceledException>(() => Read(new(true)));
        Assert.False(Directory.Exists(folder));
        File.WriteAllText(folder, "기존 파일");
        using var fallback = Read(default);
        Assert.False(fallback.HasPersistentIndex);
        Assert.Contains("기차", fallback.Read(0).Text);
        Assert.Equal("기존 파일", File.ReadAllText(folder));
    }
}

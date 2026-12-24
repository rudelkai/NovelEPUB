using NovelEpub.Core.Models;

namespace NovelEpub.Library.Tests;

public sealed partial class LibraryTest : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "novel-library-test-" + Guid.NewGuid().ToString("N"));
    private static readonly LibraryProfile Defaults = new(new ConversionOptions());
    private BookLibrary Open() => new(Path.Combine(directory, "책 보관함"));

    private string Write(string name, string contents)
    {
        string path = Path.Combine(directory, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }

    [Fact]
    public async Task DeduplicatesBytesAndPreservesMetadataAndDifferentRevisions()
    {
        string source = Write("가나다.txt", "첫 이야기\r\n두 번째 줄\r\n");
        string copy = Write("이동/이름.txt", File.ReadAllText(source));
        string other = Write("다른/가나다.txt", "첫 이야기\n두 번째 줄\n");
        string variantEncoding = Write("인코딩.txt", "");
        File.WriteAllText(variantEncoding, File.ReadAllText(source), System.Text.Encoding.Unicode);
        string id;
        using (var library = Open())
        {
            id = (await library.ImportTextAsync(source)).BookId;
            library.Edit(id, new("제목 100%_", "저자"), "소개", ["무협", "무협"]);
            Assert.Equal(id, (await library.ImportTextAsync(source)).BookId);
            Assert.Equal(id, (await library.ImportTextAsync(copy)).BookId);
            Assert.NotEqual(id, (await library.ImportTextAsync(other, allowSeparate: true)).BookId);
            Assert.NotEqual(id, (await library.ImportTextAsync(variantEncoding)).BookId);
            Assert.Equal(3, library.Search(Defaults).Count);
            Assert.Single(library.Search(Defaults, "%_").Rows);
        }
        using var reopened = Open();
        var book = reopened.GetBook(id);
        Assert.Equal("제목 100%_", book.Metadata.Title);
        Assert.Single(book.Tags);
        Assert.Equal(2, book.Source!.Locations.Count);
        Assert.Equal(1, reopened.Search(Defaults, "무협").Count);
        Assert.Throws<IOException>(() => Open());
    }

    [Fact]
    public async Task ForceVerificationDetectsEqualStampAndManagedCopySurvivesExternalEdit()
    {
        string path = Write("소설.txt", "AAAA");
        using var library = Open();
        var first = await library.ImportTextAsync(path);
        var stamp = File.GetLastWriteTimeUtc(path);
        Write("소설.txt", "BBBB");
        File.SetLastWriteTimeUtc(path, stamp);
        await library.ReconcileAsync(verifyBytes: true);
        Assert.Equal(BookStatus.SourceChanged, library.Search(Defaults).Rows.Single().Status);
        Assert.Equal(ImportOutcome.ChangedCandidate, (await library.ImportTextAsync(path)).Outcome);
        Assert.Equal(ImportOutcome.Revision, (await library.ImportTextAsync(path, SourceStorage.ManagedCopy,
            replaceBook: first.BookId)).Outcome);
        string managed = library.Resolve(library.GetBook(first.BookId).Source!.Locations.Single());
        Write("소설.txt", "CCCC");
        await library.ReconcileAsync(verifyBytes: true);
        Assert.Equal(BookStatus.Unconverted, library.Search(Defaults).Rows.Single().Status);
        Assert.Equal("BBBB", File.ReadAllText(managed));
        Assert.Equal("CCCC", File.ReadAllText(path));
    }

    [Fact]
    public async Task MissingReferenceCanBeRelinkedByHashOnly()
    {
        string path = Write("소설.txt", "본문");
        string other = Write("다른.txt", "다른 본문");
        using var library = Open();
        string book = (await library.ImportTextAsync(path)).BookId;
        string moved = Path.Combine(directory, "옮김.txt");
        File.Move(path, moved);
        await library.ReconcileAsync();
        Assert.Equal(BookStatus.SourceMissing, library.Search(Defaults).Rows.Single().Status);
        await Assert.ThrowsAsync<InvalidDataException>(() => library.RelinkTextAsync(book, other));
        await library.RelinkTextAsync(book, moved);
        Assert.Equal(BookStatus.Unconverted, library.Search(Defaults).Rows.Single().Status);
    }

    [Fact]
    public void FingerprintsUseEffectiveCssAndMetadata()
    {
        var metadata = new BookMetadata("제목", Series: "시리즈", Volume: 1m);
        var profile = new LibraryProfile(new ConversionOptions { Style = StylePreset.ReaderDefaults });
        var first = ConversionFingerprint.Create("source", profile, metadata);
        var same = ConversionFingerprint.Create("source", profile with
        {
            Options = profile.Options with { Style = StylePreset.Custom, CustomCss = "\n", Overwrite = true,
                ParagraphIndentEm = null, LineHeight = null }
        }, metadata);
        Assert.NotEqual(first.Key, same.Key); // Blank custom CSS resolves to the e-ink defaults.
        Assert.Equal(first.Key, ConversionFingerprint.Create("source", profile with
        {
            Options = profile.Options with { Overwrite = true, CustomCss = "unused" }
        }, metadata with { Volume = 1.00m }).Key);
        var named = new LibraryProfile(new ConversionOptions { Style = StylePreset.KoreanNovel });
        var explicitValues = new LibraryProfile(new ConversionOptions
            { Style = StylePreset.ReaderDefaults, LineHeight = 1.25m, ParagraphIndentEm = .5m });
        Assert.Equal(ConversionFingerprint.Create("source", named, metadata).Key,
            ConversionFingerprint.Create("source", explicitValues, metadata).Key);
        Assert.NotEqual(first.Key, ConversionFingerprint.Create("source", profile, metadata with { Title = "새 제목" }).Key);
        Assert.NotEqual(first.Key, ConversionFingerprint.Create("source", profile, metadata, engineVersion: 1).Key);
        Assert.NotEqual(first.Key, ConversionFingerprint.Create("source", profile, metadata, engineVersion: 2).Key);
        foreach (var mode in new[] { ChapterMode.Disabled, ChapterMode.Regex })
        {
            var unchanged = profile with { Options = profile.Options with { Chapters = mode, ChapterPattern = "^#" } };
            Assert.Equal(ConversionFingerprint.Create("source", unchanged, metadata, engineVersion: 1).Key,
                ConversionFingerprint.Create("source", unchanged, metadata).Key);
        }
    }
}

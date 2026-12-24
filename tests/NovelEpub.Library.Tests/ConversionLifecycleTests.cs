using Microsoft.Data.Sqlite;
using NovelEpub.Core.Models;

namespace NovelEpub.Library.Tests;

public sealed partial class LibraryTest
{
    [Fact]
    public async Task ManualChapterChoicesAreStableAndScopedToTheInputRevision()
    {
        string input = Write("목차.txt", "처음\n목차에 넣을 줄\n다른 본문");
        using var library = Open();
        string book = (await library.ImportTextAsync(input)).BookId;
        var original = library.GetBook(book);
        var profile = Defaults with
        {
            ChapterEdits = new() { [3] = false, [2] = true }, ChapterSourceSha256 = original.Source!.Sha256
        };
        await library.SetProfileAsync(book, profile);
        var saved = library.GetBook(book).Override!;
        Assert.NotNull(saved.ChaptersFor(original.Source.Sha256));
        Assert.Null(saved.ChaptersFor("other source"));
        Assert.Equal(ConversionFingerprint.Create(original.Source.Sha256, profile, original.Metadata).Key,
            ConversionFingerprint.Create(original.Source.Sha256, profile with
            {
                ChapterEdits = new() { [2] = true, [3] = false }
            }, original.Metadata).Key);
        var result = await library.ConvertAsync(book, Defaults);
        Assert.Equal("succeeded", result.State);
        var edition = Assert.Single(library.GetBook(book).Editions);
        using var zip = System.IO.Compression.ZipFile.OpenRead(library.Resolve(edition));
        using var toc = new StreamReader(zip.Entries.Single(entry => entry.Name == "nav.xhtml").Open());
        Assert.Contains("목차에 넣을 줄", await toc.ReadToEndAsync());
    }

    [Fact]
    public async Task ConversionTracksExactSettingsRetainsEditionsAndVerifiesBeforeSkipping()
    {
        string txt = Write("소설.txt", "제1화\n본문입니다.\n다음 문장입니다.");
        using var library = Open();
        string book = (await library.ImportTextAsync(txt)).BookId;
        var first = await library.ConvertAsync(book, Defaults);
        Assert.True(first.State == "succeeded", first.Message);
        var firstEdition = Assert.Single(library.GetBook(book).Editions);
        string firstPath = library.Resolve(firstEdition);
        Assert.True(File.Exists(firstPath));
        Assert.Equal(BookStatus.Complete, library.Search(Defaults).Rows.Single().Status);
        var tagsOnly = library.GetBook(book).Metadata;
        library.Edit(book, tagsOnly, "책 소개", ["분류"]);
        Assert.Equal("skipped", (await library.ConvertAsync(book, Defaults)).State);
        var different = new LibraryProfile(new ConversionOptions { Style = StylePreset.Custom, CustomCss = "p { color: black; }" });
        Assert.Equal(BookStatus.SettingsChanged, library.Search(different).Rows.Single().Status);
        var bad = new LibraryProfile(new ConversionOptions { TargetXhtmlBytes = 0 });
        Assert.Equal("failed", (await library.ConvertAsync(book, bad)).State);
        Assert.True(File.Exists(firstPath));
        var row = Assert.Single(library.Search(Defaults).Rows);
        Assert.Equal(BookStatus.Complete, row.Status);
        Assert.True(row.RecentFailure);
        var forced = await library.ConvertAsync(book, Defaults, force: true);
        Assert.Equal("succeeded", forced.State);
        Assert.Equal(2, library.GetBook(book).Editions.Count);
        Assert.NotEqual(first.EditionId, forced.EditionId);
        File.Delete(firstPath);
        var second = library.GetBook(book).Editions.First();
        Assert.Equal(forced.EditionId, second.Id);
        File.WriteAllText(library.Resolve(second), "손상");
        await library.ReconcileAsync(verifyBytes: true);
        Assert.Equal(BookStatus.EpubMissing, library.Search(Defaults).Rows.Single().Status);
        Assert.Equal("succeeded", (await library.ConvertAsync(book, Defaults)).State);
        Assert.Equal("제1화\n본문입니다.\n다음 문장입니다.", File.ReadAllText(txt));
    }

    [Theory]
    [InlineData("running", false)]
    [InlineData("staged", false)]
    [InlineData("moved", false)]
    [InlineData("collision", false)]
    [InlineData("moved", true)]
    public async Task RecoveryReplaysOnlyVerifiedFiles(string phase, bool relocate)
    {
        string text = Write("복구.txt", "첫 이야기.\n두 번째 줄.");
        string job = BookLibrary.Id();
        string book;
        string final;
        string? relocated = relocate ? Path.Combine(directory, "복구 전 복사본") : null;
        using (var library = Open())
        {
            book = (await library.ImportTextAsync(text)).BookId;
            var original = await library.ConvertAsync(book, Defaults);
            Assert.True(original.State == "succeeded", original.Message);
            var edition = Assert.Single(library.GetBook(book).Editions);
            string staged = Path.Combine(BookLibrary.Stage(job), "output", "source.epub");
            string relative = Path.Combine("Books", "복구", "복구 (2).epub");
            final = library.ManagedPath(relative);
            string candidate = library.ManagedPath(staged);
            Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
            File.Copy(library.Resolve(edition), candidate);
            if (phase == "moved")
                File.Move(candidate, final);
            if (phase == "collision")
                File.WriteAllText(final, "이 파일은 덮어쓰지 않습니다.");
            using var db = new SqliteConnection($"Data Source={library.DatabasePath};Pooling=False");
            db.Open();
            db.Execute(null, """
                INSERT INTO conversion_jobs(id,book_id,source_id,conversion_key,settings_hash,requested_options_json,
                    engine_compat_version,state,started_utc,staging_path,final_path,expected_output_sha256)
                SELECT $id,book_id,source_id,conversion_key,settings_hash,options_json,engine_compat_version,
                    $state,$now,$staging,$final,output_sha256 FROM editions WHERE id=$edition
                """, ("id", job), ("state", phase == "running" ? phase : "commit_pending"), ("now", BookLibrary.Now()),
                ("staging", staged), ("final", relative), ("edition", edition.Id));
            if (relocated is not null)
                await library.CopyToAsync(relocated);
        }
        using var reopened = relocated is null ? Open() : new BookLibrary(relocated);
        Assert.NotEmpty(await reopened.RecoverAsync());
        Assert.Empty(await reopened.RecoverAsync());
        var record = reopened.History(book).Single(h => h.Id == job);
        Assert.Equal(phase switch { "running" => "interrupted", "collision" => "failed", _ => "succeeded" }, record.State);
        Assert.Equal(phase is "staged" or "moved" ? 2 : 1, reopened.GetBook(book).Editions.Count);
        if (phase == "collision")
            Assert.Equal("이 파일은 덮어쓰지 않습니다.", File.ReadAllText(final));
    }

    [Fact]
    public async Task ConcurrentRequestsSkipAndCancellationKeepsPreviousResult()
    {
        string text = Write("책.txt", string.Join("\n", Enumerable.Repeat("소설의 한 문단입니다.", 2000)));
        using var library = Open();
        var book = (await library.ImportTextAsync(text)).BookId;
        var results = await Task.WhenAll(library.ConvertAsync(book, Defaults), library.ConvertAsync(book, Defaults));
        Assert.Equal(new[] { "skipped", "succeeded" }, results.Select(result => result.State).Order());
        using var cancel = new CancellationTokenSource();
        var result = await library.ConvertAsync(book, Defaults, force: true,
            progress: new InlineProgress(update => { if (update.State == "running") cancel.Cancel(); }),
            token: cancel.Token);
        Assert.Equal("cancelled", result.State);
        Assert.Single(library.GetBook(book).Editions);
        Assert.Equal(BookStatus.Complete, library.Search(Defaults).Rows.Single().Status);
    }

    private sealed class InlineProgress(Action<LibraryProgress> report) : IProgress<LibraryProgress>
    {
        public void Report(LibraryProgress value) => report(value);
    }
}

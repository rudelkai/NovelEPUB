using Microsoft.Data.Sqlite;

namespace NovelEpub.Library.Tests;

public sealed partial class LibraryTest
{
    [Fact]
    public async Task UpgradeFromVersionThreeDoesNotChangeArchivedBooksOrManagedPaths()
    {
        string book, path, catalog;
        using (var library = Open())
        {
            book = (await library.ImportTextAsync(Write("이전.txt", "기존 보관함"), SourceStorage.ManagedCopy)).BookId;
            library.Archive(book, true);
            path = library.Resolve(library.GetBook(book).Source!.Locations.Single());
            catalog = library.DatabasePath;
        }
        using (var db = new SqliteConnection($"Data Source={catalog};Pooling=False"))
        {
            db.Open();
            db.Execute(null, "DROP TABLE pending_deletions; PRAGMA user_version=3");
        }
        using var reopened = Open();
        Assert.Single(Directory.GetFiles(reopened.Root, "*.v3.*.bak"));
        Assert.Empty(await reopened.RecoverAsync());
        Assert.Equal(book, reopened.Search(Defaults, filter: BookFilter.Archived).Rows.Single().Id);
        Assert.Equal(path, reopened.Resolve(reopened.GetBook(book).Source!.Locations.Single()));
        Assert.Equal("기존 보관함", File.ReadAllText(path));
        await reopened.DeleteBooksAsync([book], true);
        Assert.Empty(reopened.Search(Defaults, filter: BookFilter.Archived).Rows);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermanentDeletionRemovesRecordsAndOnlyRequestedManagedFiles(bool files)
    {
        using var library = Open();
        string original = Write("책.txt", "초판");
        string revision = Write("다음/책.txt", "개정판");
        string cover = Write("표지.png", "표지");
        string imported = SampleEpub("기존.epub", "3.0");
        string other = Write("참조.txt", "외부");
        string id = (await library.ImportTextAsync(original, SourceStorage.ManagedCopy)).BookId;
        string initial = library.Resolve(library.GetBook(id).Source!.Locations.Single());
        await library.ImportTextAsync(revision, SourceStorage.ManagedCopy, replaceBook: id);
        await library.ImportEpubAsync(imported, id);
        Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults)).State);
        Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults, force: true)).State);
        await library.SetProfileAsync(id, Defaults with { CoverPath = cover });
        library.Edit(id, new("책"), "소개", ["공유", "단독"]);
        var book = library.GetBook(id);
        string second = (await library.ImportTextAsync(other)).BookId;
        library.Archive(second, true);
        string third = (await library.ImportTextAsync(Write("남김.txt", "남겨야 함"))).BookId;
        library.Edit(third, new("남김"), "", ["공유"]);
        string note = Write("책 보관함/Books/책/개인 메모.txt", "수동 추가");
        var managed = book.Editions.Select(library.Resolve).Append(initial)
            .Append(library.Resolve(book.Source!.Locations.Single())).Append(library.ManagedPath(book.Override!.CoverPath!)).ToArray();
        Assert.Equal(6, managed.Length);
        Assert.All(managed, path => Assert.True(File.Exists(path)));

        await library.DeleteBooksAsync([id, second, id], files);
        Assert.Equal(third, Assert.Single(library.Search(Defaults).Rows).Id);
        Assert.Empty(library.Search(Defaults, filter: BookFilter.Archived).Rows);
        Assert.Equal(["공유"], library.Facets(Defaults).Tags);
        Assert.Empty(library.History(id));
        Assert.All(managed, path => Assert.Equal(!files, File.Exists(path)));
        Assert.All(new[] { original, revision, cover, imported, other, note }, path => Assert.True(File.Exists(path)));
        using var db = new SqliteConnection($"Data Source={library.DatabasePath};Pooling=False");
        db.Open();
        Assert.Null(db.Scalar(null, "PRAGMA foreign_key_check"));
        foreach (string table in new[] { "edition_origins", "editions", "conversion_jobs", "pending_deletions", "book_folders" })
            Assert.Null(db.Scalar(null, $"SELECT 1 FROM {table} LIMIT 1"));
        Assert.Equal(ImportOutcome.Added, (await library.ImportTextAsync(original, SourceStorage.ManagedCopy)).Outcome);
        Assert.Equal(ImportOutcome.Added, (await library.ImportEpubAsync(imported)).Outcome);
        Assert.All(managed, path => Assert.Equal(!files, File.Exists(path)));
    }

    [Fact]
    public async Task ChangedOrExternallyReferencedCopiesBlockDeletionOfWholeBatch()
    {
        using var library = Open();
        string a = (await library.ImportTextAsync(Write("처음.txt", "첫 번째"), SourceStorage.ManagedCopy)).BookId;
        string b = (await library.ImportTextAsync(Write("다음.txt", "두 번째"), SourceStorage.ManagedCopy)).BookId;
        string first = library.Resolve(library.GetBook(a).Source!.Locations.Single());
        string second = library.Resolve(library.GetBook(b).Source!.Locations.Single());
        File.WriteAllText(second, "수정");
        await Assert.ThrowsAsync<InvalidDataException>(() => library.DeleteBooksAsync([a, b], true));
        Assert.True(File.Exists(first));
        Assert.Equal("수정", File.ReadAllText(second));
        Assert.Equal(2, library.Search(Defaults).Count);
        File.WriteAllText(second, "두 번째");
        await library.RelinkTextAsync(b, second);
        await Assert.ThrowsAsync<InvalidDataException>(() => library.DeleteBooksAsync([a, b], true));
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        await library.DeleteBooksAsync([a, b], false);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.Empty(library.Search(Defaults).Rows);
    }

    [Fact]
    public async Task FailureDuringDatabaseDeleteRestoresMovedFilesAndAllRecords()
    {
        using var library = Open();
        string id = (await library.ImportTextAsync(Write("실패.txt", "본문"), SourceStorage.ManagedCopy)).BookId;
        Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults)).State);
        var original = library.GetBook(id);
        using var db = new SqliteConnection($"Data Source={library.DatabasePath};Pooling=False");
        db.Open();
        db.Execute(null, "CREATE TRIGGER refuse_delete BEFORE DELETE ON books BEGIN SELECT RAISE(ABORT,'failure'); END");
        await Assert.ThrowsAsync<SqliteException>(() => library.DeleteBooksAsync([id], true));
        Assert.True(File.Exists(library.Resolve(original.Editions.Single())));
        Assert.True(File.Exists(library.Resolve(original.Source!.Locations.Single())));
        Assert.Equal(BookStatus.Complete, library.Search(Defaults).Rows.Single().Status);
        Assert.Single(library.History(id));
        Assert.Null(db.Scalar(null, "SELECT 1 FROM pending_deletions"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedDeletionUsesDatabaseCommitToDecideRecovery(bool committed)
    {
        string original, stage;
        using (var library = Open())
        {
            string id = (await library.ImportTextAsync(Write("복구.txt", "보존"), SourceStorage.ManagedCopy)).BookId;
            var location = library.GetBook(id).Source!.Locations.Single();
            original = library.Resolve(location);
            string key = BookLibrary.Id();
            stage = library.ManagedPath(Path.Combine(".deleting", key + ".tmp"));
            Directory.CreateDirectory(Path.GetDirectoryName(stage)!);
            string hash = library.GetBook(id).Source!.Sha256;
            if (committed)
                await library.DeleteBooksAsync([id], false);
            using var db = new SqliteConnection($"Data Source={library.DatabasePath};Pooling=False");
            db.Open();
            db.Execute(null, "INSERT INTO pending_deletions VALUES($key,$book,$path,$hash)",
                ("key", key), ("book", committed ? null : id), ("path", location.Path), ("hash", hash));
            File.Move(original, stage);
        }
        using var reopened = Open();
        Assert.Single(await reopened.RecoverAsync());
        Assert.Equal(!committed, File.Exists(original));
        Assert.False(File.Exists(stage));
        Assert.Empty(await reopened.RecoverAsync());
    }
}

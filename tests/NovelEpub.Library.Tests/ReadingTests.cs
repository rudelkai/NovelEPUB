using NovelEpub.Core.Reading;

namespace NovelEpub.Library.Tests;

public sealed partial class LibraryTest
{
    [Fact]
    public async Task UpgradeFromV4BacksUpAndPreservesReaderStateThroughRestore()
    {
        string id, catalog, sha;
        using (var first = Open())
        {
            id = (await first.ImportTextAsync(Write("복원.txt", "제1장\n읽던 페이지"), SourceStorage.ManagedCopy)).BookId;
            catalog = first.DatabasePath;
            sha = first.GetBook(id).Source!.Sha256;
        }
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={catalog};Pooling=False"))
        {
            db.Open();
            db.Execute(null, "DROP TABLE reading_positions; DROP TABLE reader_book_settings; PRAGMA user_version=4");
        }
        using var library = Open();
        string backup = Assert.Single(Directory.GetFiles(library.Root, "*.v4.*.bak"));
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backup};Pooling=False;Mode=ReadOnly"))
        {
            db.Open();
            Assert.Equal(4L, db.Scalar(null, "PRAGMA user_version"));
            Assert.Equal(id, db.Scalar(null, "SELECT id FROM books"));
        }
        var place = new ReadingPlace(new(1, 2), 2, null, -1, "utf-8", Character: 2);
        library.SavePosition(id, "TXT", sha, place);
        library.SaveReaderSettings(id, "{\"Size\":17}");
        string parent = Directory.CreateDirectory(Path.Combine(directory, "백업")).FullName;
        var snapshot = await library.BackupAsync(parent, Path.Combine(directory, "settings.json"), true, false);
        var restored = await BookLibrary.RestoreBackupAsync(snapshot, Path.Combine(directory, "복구"));
        using var restoredLibrary = new BookLibrary(Path.Combine(restored, "Library"));
        Assert.Equal(place, restoredLibrary.ReadPosition(id)!.Place);
        Assert.Equal(library.ReaderSettings(id), restoredLibrary.ReaderSettings(id));
        Assert.Equal(sha, restoredLibrary.GetBook(id).Source!.Sha256);
    }

    [Fact]
    public async Task PositionsAreIndependentOfConversionAndSurviveArchiveButNotDeletion()
    {
        using var library = Open();
        string id = (await library.ImportTextAsync(Write("기차.txt", "첫 장\n새벽 열차"))).BookId;
        await library.ConvertAsync(id, Defaults);
        var b = library.GetBook(id);
        var txt = new ReadingPlace(new(1, 2), 2, null, -1, "utf-8");
        var epub = new ReadingPlace(new(1, 3), 2, "part.xhtml", 0, null);
        library.SavePosition(id, "TXT", b.Source!.Sha256, txt);
        library.SavePosition(id, "EPUB", b.Editions[0].Sha256, epub);
        library.SaveReaderSettings(id, "{\"Size\":19}");
        Assert.Equal(BookStatus.Complete, library.Search(Defaults).Rows.Single().Status);
        Assert.Null(library.GetBook(id).Override);
        library.Archive(id, true);
        Assert.Equal(epub, library.ReadPosition(id)!.Place);
        Assert.Equal(txt, library.ReadPosition(id, "TXT", b.Source.Sha256)!.Place);
        Assert.Null(library.ReadPosition(id, "TXT", "different"));
        await library.DeleteBooksAsync([id], false);
        Assert.Null(library.ReaderSettings(id));
        Assert.Null(library.ReadPosition(id));
    }
}

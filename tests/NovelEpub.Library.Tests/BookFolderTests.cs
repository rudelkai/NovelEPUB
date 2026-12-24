using Microsoft.Data.Sqlite;
using NovelEpub.Core.Models;

namespace NovelEpub.Library.Tests;

public sealed partial class LibraryTest
{
    [Fact]
    public async Task BatchArchiveIsReversibleAndKeepsOriginalFilesAndHistory()
    {
        string txt = Write("도서.txt", "내용");
        using var library = Open();
        string first = (await library.ImportTextAsync(txt, SourceStorage.ManagedCopy)).BookId;
        string second = (await library.ImportTextAsync(Write("다른 도서.txt", "다른 내용"))).BookId;
        Assert.Equal("succeeded", (await library.ConvertAsync(first, Defaults)).State);
        var before = library.GetBook(first);
        library.SetArchived([first, second], true);
        Assert.Empty(library.Search(Defaults).Rows);
        Assert.Equal(2, library.Search(Defaults, filter: BookFilter.Archived).Count);
        Assert.Equal(first, (await library.ImportTextAsync(txt)).BookId);
        library.SetArchived([first, second], false);
        Assert.Equal(2, library.Search(Defaults).Count);
        Assert.Equal(BookStatus.Complete, library.Search(Defaults).Rows.Single(row => row.Id == first).Status);
        Assert.True(File.Exists(library.Resolve(before.Editions.Single())));
        Assert.True(File.Exists(library.Resolve(before.Source!.Locations.Single())));
        Assert.Equal("내용", File.ReadAllText(txt));
        Assert.Single(library.History(first));
    }

    [Fact]
    public async Task AlteredEditionIsNotMovedAndOtherFilesStillFollowTheTitle()
    {
        using var library = Open();
        string input = Write("외부/여름.txt", "원본은 그대로입니다.");
        string id = (await library.ImportTextAsync(input, SourceStorage.ManagedCopy)).BookId;
        Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults)).State);
        string old = library.Resolve(library.GetBook(id).Editions.First());
        byte[] epub = File.ReadAllBytes(old);
        File.WriteAllText(old, "내용이 변경된 파일");
        Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults, force: true)).State);
        Assert.Throws<IOException>(() => library.Edit(id, new("가을"), "", []));
        Assert.Equal("내용이 변경된 파일", File.ReadAllText(old));
        var renamed = library.GetBook(id);
        Assert.Equal(Path.Combine("Books", "가을", "가을.txt"), renamed.Source!.Locations.Single().Path);
        Assert.Equal(Path.Combine("Books", "가을", "가을.epub"), renamed.Editions.First().Path);
        Assert.NotEmpty(await library.RecoverAsync());
        Assert.True(library.RecoveryRequired);
        File.WriteAllBytes(old, epub);
        await library.RecoverAsync();
        Assert.False(library.RecoveryRequired);
        Assert.All(library.GetBook(id).Editions, item =>
        {
            Assert.Equal(Path.Combine("Books", "가을"), Path.GetDirectoryName(item.Path));
            Assert.True(File.Exists(library.Resolve(item)));
        });
        Assert.Equal("원본은 그대로입니다.", File.ReadAllText(input));
    }

    [Fact]
    public async Task TitleFoldersKeepAllRevisionsAndExternalOriginalsWhenRenamed()
    {
        string input = Write("원본/달빛.txt", "첫 원본");
        using var library = Open();
        string id = (await library.ImportTextAsync(input, SourceStorage.ManagedCopy)).BookId;
        await library.ImportTextAsync(input, SourceStorage.ManagedCopy);
        string relative = Path.Combine("Books", "달빛");
        Assert.Equal(Path.Combine(relative, "달빛.txt"), library.GetBook(id).Source!.Locations.Single().Path);
        Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults)).State);
        string revision = Write("수정본/달빛.txt", "두 번째 원본");
        await library.ImportTextAsync(revision, SourceStorage.ManagedCopy, replaceBook: id);
        Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults)).State);
        string cover = Write("표지.png", "cover");
        await library.SetProfileAsync(id, Defaults with { CoverPath = cover });
        string extra = Write("책 보관함/Books/달빛/보존.txt", "사용자가 추가한 파일");
        library.Edit(id, new("밤하늘"), "소개", ["태그"]);
        var book = library.GetBook(id);
        string folder = Path.Combine(library.Root, "Books", "밤하늘");
        Assert.Equal(["밤하늘 (2).epub", "밤하늘 (2).txt", "밤하늘.epub", "밤하늘.txt", "표지.png"],
            Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("두 번째 원본", File.ReadAllText(library.Resolve(book.Source!.Locations.Single())));
        Assert.All(book.Editions, e => Assert.True(File.Exists(library.Resolve(e))));
        Assert.Equal(Path.Combine("Books", "밤하늘", "표지.png"), book.Override!.CoverPath);
        Assert.Equal(2, library.History(id).Count);
        Assert.Equal("첫 원본", File.ReadAllText(input));
        Assert.Equal("두 번째 원본", File.ReadAllText(revision));
        Assert.Equal("사용자가 추가한 파일", File.ReadAllText(extra));
        Assert.True(File.Exists(cover));
        Assert.Empty(await library.RecoverAsync());
    }

    [Fact]
    public async Task FolderNamesHandleSanitizationCollisionsAndLinkedEpubs()
    {
        using var library = Open();
        async Task<string> Add(string filename, string title) =>
            (await library.ImportTextAsync(Write(filename, filename), SourceStorage.ManagedCopy,
                allowSeparate: true, suggested: new BookMetadata(title))).BookId;
        string occupied = Write("책 보관함/Books/동명_작품/메모.txt", "메모");
        string a = await Add("1.txt", "동명:작품");
        string b = await Add("2.txt", "동명/작품");
        string c = await Add("3.txt", "CON");
        string d = await Add("4.txt", new string('한', 79) + "🌊" + new string('글', 500));
        string Folder(string id) => Path.GetFileName(Path.GetDirectoryName(library.GetBook(id).Source!.Locations.Single().Path))!;
        Assert.Equal("동명_작품 (2)", Folder(a));
        Assert.Equal("동명_작품 (3)", Folder(b));
        Assert.Equal("_CON", Folder(c));
        Assert.Equal(new string('한', 79), Folder(d));
        string epub = SampleEpub("기존.epub", "3.0");
        var imported = library.GetBook((await library.ImportEpubAsync(epub)).BookId).Editions.Single();
        Assert.Equal(Path.Combine("Books", "같은 책", "같은 책.epub"), imported.Path);
        await library.LinkEditionAsync(imported.Id, a);
        var linked = Assert.Single(library.GetBook(a).Editions);
        Assert.Equal(Path.Combine("Books", Folder(a), Folder(a) + ".epub"), linked.Path);
        Assert.Equal(File.ReadAllBytes(epub), File.ReadAllBytes(library.Resolve(linked)));
        Assert.Equal("메모", File.ReadAllText(occupied));
    }

    [Fact]
    public async Task UpgradeVersionTwoAndResumeAfterRenameDoesNotReconvert()
    {
        string input = Write("새벽.txt", "제1화\n원본입니다.");
        string id, dbPath, legacy, oldTxt;
        using (var library = Open())
        {
            id = (await library.ImportTextAsync(input, SourceStorage.ManagedCopy)).BookId;
            Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults)).State);
            var book = library.GetBook(id);
            var edition = book.Editions.Single();
            legacy = BookLibrary.LegacyEditionPath(id, edition.Id);
            oldTxt = Path.Combine("Books", id[..2], id, "Sources", $"source-{book.Source!.Id}.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(library.ManagedPath(legacy))!);
            Directory.CreateDirectory(Path.GetDirectoryName(library.ManagedPath(oldTxt))!);
            File.Move(library.Resolve(edition), library.ManagedPath(legacy));
            File.Move(library.Resolve(book.Source.Locations.Single()), library.ManagedPath(oldTxt));
            Directory.Delete(Path.Combine(library.Root, "Books", "새벽"));
            dbPath = library.DatabasePath;
        }
        using (var db = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            db.Open();
            db.Execute(null, """
                UPDATE editions SET path=$epub;
                UPDATE conversion_jobs SET final_path=$epub;
                UPDATE source_locations SET path=$txt,path_key=$key;
                DROP TABLE pending_deletions; DROP TABLE layout_pending; DROP TABLE book_folders; PRAGMA user_version=2;
                """, ("epub", legacy), ("txt", oldTxt), ("key", BookLibrary.PathKey(oldTxt)));
        }
        using var reopened = Open();
        Assert.Single(Directory.GetFiles(reopened.Root, "*.v2.*.bak"));
        Assert.Single(await reopened.RecoverAsync());
        string named = Path.Combine("Books", "새벽", "새벽.epub");
        Assert.Equal(named, reopened.GetBook(id).Editions.Single().Path);
        Assert.False(Directory.Exists(Path.Combine(reopened.Root, "Books", id[..2])));
        Assert.Equal("skipped", (await reopened.ConvertAsync(id, Defaults)).State);
        using (var db = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            db.Open();
            Assert.Equal(named, db.Scalar(null, "SELECT final_path FROM conversion_jobs WHERE state='succeeded'"));
            // Simulate termination immediately after File.Move, before the final SQLite transaction.
            db.Execute(null, """
                UPDATE editions SET path=$old;
                INSERT INTO layout_pending(book_id,old_path,new_path) VALUES($id,$old,$new)
                """, ("old", legacy), ("new", named), ("id", id));
        }
        Assert.Single(await reopened.RecoverAsync());
        Assert.Empty(await reopened.RecoverAsync());
        Assert.Equal(named, reopened.GetBook(id).Editions.Single().Path);
        Assert.Equal(BookStatus.Complete, reopened.Search(Defaults).Rows.Single().Status);
    }
}

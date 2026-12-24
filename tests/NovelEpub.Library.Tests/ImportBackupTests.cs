using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;
using NovelEpub.Core.Models;

namespace NovelEpub.Library.Tests;

public sealed partial class LibraryTest
{
    [Theory]
    [InlineData("2.0")]
    [InlineData("3.0")]
    public async Task ExistingEpubMatchesMultipleCandidatesAndLinksWithoutClaimingConversion(string version)
    {
        string txt = Write("경로1/같은 책.txt", "첫 이야기");
        string second = Write("경로2/같은 책.txt", "다른 이야기");
        string epub = SampleEpub("이전 출력/같은 책.epub", version);
        using var library = Open();
        string firstBook = (await library.ImportTextAsync(txt)).BookId;
        Assert.Equal(ImportOutcome.ChangedCandidate, (await library.ImportTextAsync(second)).Outcome);
        string secondBook = (await library.ImportTextAsync(second, allowSeparate: true)).BookId;
        var result = await library.ImportEpubAsync(epub);
        Assert.Equal(2, result.Candidates?.Count);
        Assert.Equal(2, library.Search(Defaults, filter: BookFilter.Review).Count);
        Assert.Equal(1, library.Search(Defaults, filter: BookFilter.EpubOnly).Count);
        Assert.Equal(ImportOutcome.Duplicate, (await library.ImportEpubAsync(epub)).Outcome);
        var book = library.GetBook(result.BookId);
        Assert.Equal("작가", book.Metadata.Author);
        var imported = Assert.Single(book.Editions);
        Assert.Equal("imported", imported.Provenance);
        await library.LinkEditionAsync(imported.Id, firstBook, accept: true);
        var linked = Assert.Single(library.GetBook(firstBook).Editions);
        Assert.Equal("manual_link", linked.Provenance);
        Assert.Equal(imported.Path, linked.Path);
        Assert.Null(linked.Key);
        Assert.Null(linked.SettingsHash);
        Assert.Null(library.GetBook(secondBook).PreferredEditionId);
        Assert.Equal(BookStatus.LinkedEpub, library.Search(Defaults).Rows.Single(row => row.Id == firstBook).Status);
        Assert.Equal("skipped", (await library.ConvertAsync(firstBook, Defaults)).State);
        Assert.Equal("succeeded", (await library.ConvertAsync(firstBook, Defaults, force: true)).State);
        Assert.Equal("첫 이야기", File.ReadAllText(txt));
        Assert.True(File.Exists(epub));
    }

    [Theory]
    [InlineData("path")]
    [InlineData("duplicate")]
    [InlineData("dtd")]
    [InlineData("xml")]
    public async Task RejectsMalformedOrUnsafeEpub(string fault)
    {
        string epub = SampleEpub("손상.epub", "3.0", fault);
        using var library = Open();
        await Assert.ThrowsAsync<InvalidDataException>(() => library.ImportEpubAsync(epub));
        Assert.Equal(0, library.Search(Defaults).Count);
    }

    [Fact]
    public async Task ExportProtectsOriginalCollisionAndPrunesOnlyHistoricalCopies()
    {
        string epub = SampleEpub("가져오기/같은 책.epub", "3.0");
        string txt = Write("같은 책.txt", "실제 본문입니다.");
        using var library = Open();
        string book = (await library.ImportTextAsync(txt)).BookId;
        await library.ImportEpubAsync(epub, book);
        string destination = Path.GetDirectoryName(epub)!;
        await Assert.ThrowsAsync<IOException>(() => library.ExportAsync(book, Defaults, destination,
            ExportLayout.OriginalName, ExportCollision.Overwrite));
        Assert.Null(await library.ExportAsync(book, Defaults, destination, ExportLayout.OriginalName, ExportCollision.Skip));
        string? numbered = await library.ExportAsync(book, Defaults, destination, ExportLayout.OriginalName, ExportCollision.Number);
        Assert.EndsWith("같은 책 (2).epub", numbered);
        Assert.Equal(File.ReadAllBytes(epub), File.ReadAllBytes(numbered!));
        await Assert.ThrowsAsync<IOException>(() => library.ExportAsync(book, Defaults, library.Root,
            ExportLayout.OriginalName, ExportCollision.Number));
        Assert.Equal("succeeded", (await library.ConvertAsync(book, Defaults)).State);
        Assert.Equal(1, await library.PruneOldEditionsAsync(book));
        Assert.True(File.Exists(epub));
        Assert.Equal(Availability.Removed, library.GetBook(book).Editions.Single(e => e.Provenance == "manual_link").Availability);
        Assert.Single(library.History(book));
        Assert.Equal("_CON.txt", BookLibrary.SafeName("CON.txt", "도서"));
        Assert.True(BookLibrary.SafeName(new string('한', 300), "도서").Length <= 110);
    }

    [Fact]
    public async Task FullBackupRestoresSeparateLibraryAndDetectsTampering()
    {
        string txt = Write("보관.txt", "원본 파일입니다.");
        string settings = Write("settings.json", """{"schemaVersion":1,"settings":{}}""");
        using var library = Open();
        string book = (await library.ImportTextAsync(txt)).BookId;
        Assert.Equal("succeeded", (await library.ConvertAsync(book, Defaults)).State);
        string parent = Path.Combine(directory, "백업");
        string snapshot = await library.BackupAsync(parent, settings, includeFiles: false, includeReferences: false);
        Assert.True(File.Exists(snapshot));
        string backup = await library.BackupAsync(parent, settings, includeFiles: true, includeReferences: true);
        string restored = await BookLibrary.RestoreBackupAsync(backup, Path.Combine(directory, "복구"));
        Assert.False(File.Exists(Path.Combine(restored, "library.db")));
        using (var copy = new BookLibrary(Path.Combine(restored, "Library")))
        {
            Assert.Equal(BookStatus.Complete, copy.Search(Defaults).Rows.Single().Status);
            var managed = copy.GetBook(book).Source!.Locations.Single(loc => loc.Storage == SourceStorage.ManagedCopy);
            Assert.Equal("원본 파일입니다.", File.ReadAllText(copy.Resolve(managed)));
            Assert.Equal("skipped", (await copy.ConvertAsync(book, Defaults)).State);
        }
        string backedUpEpub = Directory.GetFiles(Path.Combine(backup, "Library"), "*.epub", SearchOption.AllDirectories).Single();
        File.AppendAllText(backedUpEpub, "!");
        await Assert.ThrowsAsync<InvalidDataException>(() => BookLibrary.RestoreBackupAsync(backup, Path.Combine(directory, "실패")));
        Assert.Equal("원본 파일입니다.", File.ReadAllText(txt));
        Assert.Equal(BookStatus.Complete, library.Search(Defaults).Rows.Single().Status);
    }

    [Fact]
    public async Task SchemaMigrationBacksUpExistingCatalogAndCopiesDatabaseWithBooks()
    {
        string text = Write("이동.txt", "정상 원본");
        string book, dbPath;
        using (var library = Open())
        {
            book = (await library.ImportTextAsync(text, SourceStorage.ManagedCopy)).BookId;
            dbPath = library.DatabasePath;
        }
        using (var old = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            old.Open();
            old.Execute(null, """
                DROP TABLE pending_deletions; DROP TABLE book_folders; DROP TABLE layout_pending;
                DROP TABLE edition_origins; DROP INDEX books_filename; PRAGMA user_version=1
                """);
        }
        using var reopened = Open();
        Assert.Equal("이동", reopened.GetBook(book).Metadata.Title);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(dbPath)!, "*.bak"));
        string newRoot = Path.Combine(directory, "옮긴 보관함");
        await reopened.CopyToAsync(newRoot);
        using var copy = new BookLibrary(newRoot);
        Assert.Equal(Path.Combine(newRoot, BookLibrary.DatabaseFileName), copy.DatabasePath);
        Assert.True(File.Exists(copy.Resolve(copy.GetBook(book).Source!.Locations.Single())));
        Assert.True(File.Exists(reopened.Resolve(reopened.GetBook(book).Source!.Locations.Single())));
        await Assert.ThrowsAsync<IOException>(() => reopened.CopyToAsync(newRoot));
    }

    [Fact]
    public async Task LegacySplitBackupRestoresDatabaseInsideLibrary()
    {
        string txt = Write("이전.txt", "본문");
        using var library = Open();
        string book = (await library.ImportTextAsync(txt)).BookId;
        string parent = Path.Combine(directory, "백업");
        string backup = await library.BackupAsync(parent, Path.Combine(directory, "settings.json"), true, false);
        string manifest = Path.Combine(backup, "manifest.json");
        var old = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifest))!.AsObject();
        old["Version"] = 1;
        var db = old["Files"]!.AsArray().Single(file =>
            file!["Path"]!.GetValue<string>() == Path.Combine("Library", BookLibrary.DatabaseFileName))!;
        db["Path"] = BookLibrary.DatabaseFileName;
        File.WriteAllText(manifest, old.ToJsonString());
        File.Move(Path.Combine(backup, "Library", BookLibrary.DatabaseFileName), Path.Combine(backup, BookLibrary.DatabaseFileName));
        string restored = await BookLibrary.RestoreBackupAsync(backup, Path.Combine(directory, "복구"));
        Assert.False(File.Exists(Path.Combine(restored, BookLibrary.DatabaseFileName)));
        using var copy = new BookLibrary(Path.Combine(restored, "Library"));
        Assert.Equal("이전", copy.GetBook(book).Metadata.Title);
    }

    [Fact]
    public async Task SourceHandleOrFinalHashPreventsPublishingChangedText()
    {
        string input = Write("바뀌는 원본.txt", "평범한 소설 본문입니다.\n마지막 줄.");
        using var library = Open();
        string book = (await library.ImportTextAsync(input)).BookId;
        bool tried = false, changed = false;
        var result = await library.ConvertAsync(book, Defaults, progress: new InlineProgress(update =>
        {
            if (update.Progress?.Stage != ConversionStage.Converting || tried)
                return;
            tried = true;
            try
            {
                File.WriteAllText(input, "다른 파일");
                changed = true;
            }
            catch (IOException) { }
        }));
        Assert.True(tried);
        Assert.Equal(changed ? "failed" : "succeeded", result.State);
        Assert.Equal(changed ? 0 : 1, library.GetBook(book).Editions.Count);
    }

    private string SampleEpub(string name, string version, string? fault = null)
    {
        string path = Path.Combine(directory, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        void Entry(string entry, string body, CompressionLevel level = CompressionLevel.Optimal)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry, level).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }
        Entry("mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        Entry("META-INF/container.xml", """
            <container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0">
            <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>
            """);
        string package = $$"""
            <package xmlns="http://www.idpf.org/2007/opf" version="{{version}}" unique-identifier="uid">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier id="uid">urn:test:1</dc:identifier>
              <dc:title>같은 책</dc:title><dc:creator>작가</dc:creator><dc:language>ko</dc:language></metadata>
              <manifest><item id="body" href="body.xhtml" media-type="application/xhtml+xml"/></manifest>
              <spine><itemref idref="body"/></spine>
            </package>
            """;
        if (fault == "dtd") package = "<!DOCTYPE package SYSTEM 'https://example.invalid/evil.dtd'>" + package;
        if (fault == "xml") package = package[..^6];
        Entry("OEBPS/content.opf", package);
        Entry("OEBPS/body.xhtml", """<html xmlns="http://www.w3.org/1999/xhtml"><head><title>제목</title></head><body><p>본문</p></body></html>""");
        if (fault == "path") Entry("../바깥.txt", "범위 이탈");
        if (fault == "duplicate") Entry("OEBPS/BODY.xhtml", "중복");
        return path;
    }
}

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using NovelEpub.Core.Reading;

namespace NovelEpub.Library.Tests;

public sealed partial class LibraryTest
{
    private const string LastRead = """[{"type":"last-read","pos_type":"epubcfi","pos":"epubcfi(/2/4)"}]""";
    private const string Bookmark = """[{"type":"bookmark","title":"갈피","pos":"epubcfi(/4/8)"}]""";
    private const string Notes = """[{"type":"highlight","notes":"다른 메모"}]""";
    private const string CalibrePath = "META-INF/calibre_bookmarks.txt";

    private static void SetMarks(string path, string? json, string? other = null,
        CompressionLevel level = CompressionLevel.Optimal)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        zip.GetEntry(CalibrePath)?.Delete();
        if (json != null)
        {
            using var stream = zip.CreateEntry(CalibrePath, level).Open();
            stream.Write(Encoding.ASCII.GetBytes("encoding=json+base64:\n" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes(json))));
        }
        if (other != null)
        {
            if (other != CalibrePath) zip.GetEntry(other)?.Delete();
            using var stream = zip.CreateEntry(other).Open();
            stream.Write("unrelated change"u8);
        }
    }

    private async Task<(string Id, string Path, Edition Edition)> CalibreSample(BookLibrary library)
    {
        string id = (await library.ImportTextAsync(Write("서재.txt", "제1장\n하나\n둘\n셋"))).BookId;
        Assert.Equal("succeeded", (await library.ConvertAsync(id, Defaults)).State);
        var edition = Assert.Single(library.GetBook(id).Editions);
        Assert.NotNull(edition.Integrity);
        return (id, library.Resolve(edition), edition);
    }

    [Fact]
    public async Task CalibreReadingPositionAndBookmarksKeepOriginalEditionAndExactBackup()
    {
        using var library = Open();
        var (id, path, edition) = await CalibreSample(library);
        var place = new ReadingPlace(new(1), 2, "part.xhtml", 0, null);
        library.SavePosition(id, "EPUB", edition.Sha256, place);
        SetMarks(path, LastRead);
        await library.ReconcileAsync();
        var after = Assert.Single(library.GetBook(id).Editions);
        Assert.Equal(Availability.Available, after.Availability);
        Assert.Equal(edition.Sha256, after.Sha256);
        Assert.NotEqual(edition.Sha256, after.FileHash);
        Assert.Equal(new FileInfo(path).Length, after.Bytes);
        Assert.Equal(BookStatus.Complete, Assert.Single(library.Search(Defaults).Rows).Status);
        Assert.Equal(0, library.Facets(Defaults).Counts[BookFilter.EpubMissing]);
        Assert.Equal("skipped", (await library.ConvertAsync(id, Defaults)).State);
        SetMarks(path, Bookmark);
        var export = await library.ExportAsync(id, Defaults, Path.Combine(directory, "export"),
            ExportLayout.OriginalName, ExportCollision.Number);
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(export!));
        Assert.Equal(ImportOutcome.Duplicate, (await library.ImportEpubAsync(export!)).Outcome);
        Assert.Equal(place, library.ReadPosition(id, "EPUB", edition.Sha256)!.Place);
        SetMarks(path, LastRead.Replace("/2/4", "/4/6"));
        var snapshot = await library.BackupAsync(Path.Combine(directory, "backup"), "", true, false);
        var restored = await BookLibrary.RestoreBackupAsync(snapshot, Path.Combine(directory, "restore"));
        using var copy = new BookLibrary(Path.Combine(restored, "Library"));
        await copy.ReconcileAsync(true);
        var restoredEdition = Assert.Single(copy.GetBook(id).Editions);
        Assert.Equal(Availability.Available, restoredEdition.Availability);
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(copy.Resolve(restoredEdition)));
        SetMarks(path, null);
        await library.ReconcileAsync(true);
        Assert.Equal(BookStatus.Complete, Assert.Single(library.Search(Defaults).Rows).Status);
    }

    [Fact]
    public async Task CalibreChangesBeforeRenameAndDeletionUseExactManagedFileBytes()
    {
        using var library = Open();
        var (id, path, _) = await CalibreSample(library);
        SetMarks(path, LastRead);
        byte[] marked = File.ReadAllBytes(path);
        library.Edit(id, new("도서 이름 변경"), "", []);
        var moved = library.Resolve(Assert.Single(library.GetBook(id).Editions));
        Assert.NotEqual(path, moved);
        Assert.Equal(marked, File.ReadAllBytes(moved));
        SetMarks(moved, Bookmark);
        await library.DeleteBooksAsync([id], true);
        Assert.False(File.Exists(moved));
        Assert.True(File.Exists(Path.Combine(directory, "서재.txt")));
    }

    [Fact]
    public async Task CalibreEditedNotesStillFailEvenWhenPositionAlsoChanges()
    {
        using var library = Open();
        var (id, path, _) = await CalibreSample(library);
        SetMarks(path, LastRead);
        await library.ReconcileAsync(true);
        var approved = library.GetBook(id).Editions[0].FileHash;
        SetMarks(path, Bookmark.TrimEnd(']') + "," + Notes.TrimStart('['));
        await library.ReconcileAsync(true);
        var rejected = library.GetBook(id).Editions[0];
        Assert.Equal(Availability.Damaged, rejected.Availability);
        Assert.Equal(approved, rejected.FileHash);
        Assert.Null(await library.FindReadableAsync(library.GetBook(id), Defaults));
    }

    [Theory]
    [InlineData("EPUB/Text/part-000001.xhtml")]
    [InlineData("EPUB/Styles/book.css")]
    [InlineData("EPUB/content.opf")]
    [InlineData("EPUB/nav.xhtml")]
    [InlineData("META-INF/extra.txt")]
    [InlineData(CalibrePath)]
    public async Task CalibreFileNeverMasksOtherChanges(string other)
    {
        using var library = Open();
        var (id, path, edition) = await CalibreSample(library);
        SetMarks(path, LastRead, other);
        await library.ReconcileAsync(true);
        Assert.Equal(Availability.Damaged, Assert.Single(library.GetBook(id).Editions).Availability);
        Assert.Equal(BookStatus.EpubMissing, Assert.Single(library.Search(Defaults).Rows).Status);
        Assert.Throws<ReadingFileChangedException>(() => library.OpenReader(library.GetBook(id), edition, null, Defaults, "auto", null));
        Assert.Null(await library.FindReadableAsync(library.GetBook(id), Defaults));
    }

    [Theory]
    [InlineData(Notes)]
    [InlineData("not-json")]
    [InlineData("""[{"type":"last-read"}]""")]
    [InlineData("""[{"type":"bookmark","pos":null}]""")]
    public async Task CalibreMalformedRecordsAndChangedNotesAreNotExempt(string data)
    {
        using var library = Open();
        var (id, path, _) = await CalibreSample(library);
        SetMarks(path, data);
        await library.ReconcileAsync(true);
        Assert.Equal(Availability.Damaged, library.GetBook(id).Editions.Single().Availability);
    }

    [Fact]
    public async Task CalibreImportedBookSupportsColdAndSameStampBackgroundReaderChecks()
    {
        using var library = Open();
        var (_, source, _) = await CalibreSample(library);
        SetMarks(source, LastRead);
        using var target = new BookLibrary(Path.Combine(directory, "foreign"));
        var id = (await target.ImportEpubAsync(source)).BookId;
        var book = target.GetBook(id);
        var edition = Assert.Single(book.Editions);
        string path = target.Resolve(edition);
        SetMarks(path, Bookmark);
        using (var cold = target.OpenReader(book, edition, null, Defaults, "auto", null))
            Assert.False(cold.ReusedIndex);
        // The next position keeps the length and timestamp identical to exercise the warm reader.
        SetMarks(path, LastRead, level: CompressionLevel.NoCompression);
        using (var first = target.OpenReader(book, edition, null, Defaults, "auto", null)) Assert.True(first.Count > 0);
        var stamp = File.GetLastWriteTimeUtc(path);
        long size = new FileInfo(path).Length;
        SetMarks(path, LastRead.Replace("/2/4", "/2/8"), level: CompressionLevel.NoCompression);
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.Equal(size, new FileInfo(path).Length);
        book = target.GetBook(id);
        using var warm = target.OpenReader(book, book.Editions.Single(), null, Defaults, "auto", null);
        Assert.True(warm.ReusedIndex);
        Assert.True(await warm.VerifySourceAsync(default));
        Assert.Equal(Availability.Available, target.GetBook(id).Editions.Single().Availability);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))), target.GetBook(id).Editions.Single().FileHash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CalibreV5RechecksPreviouslyDamagedEditionOnlyWithOriginalHashProof(bool unchanged)
    {
        string id;
        using (var library = Open())
        {
            var sample = await CalibreSample(library);
            id = sample.Id;
            SetMarks(sample.Path, LastRead, unchanged ? null : "EPUB/Styles/book.css");
            // Real Calibre saves also rewrite flags on existing local and central headers.
            var bytes = File.ReadAllBytes(sample.Path);
            int cursor = BitConverter.ToInt32(bytes, bytes.Length - 6);
            while (cursor < bytes.Length - 22)
            {
                int local = BitConverter.ToInt32(bytes, cursor + 42);
                bytes[cursor + 8] = bytes[local + 6] = 0x16;
                bytes[cursor + 9] = bytes[local + 7] = 0x08;
                cursor += 46 + BitConverter.ToUInt16(bytes, cursor + 28) + BitConverter.ToUInt16(bytes, cursor + 30)
                    + BitConverter.ToUInt16(bytes, cursor + 32);
            }
            File.WriteAllBytes(sample.Path, bytes);
            using var db = new SqliteConnection($"Data Source={library.DatabasePath};Pooling=False");
            db.Open();
            db.Execute(null, """
                DROP TABLE epub_integrity;
                PRAGMA user_version=5;
                UPDATE editions SET availability=4,last_write_ticks=$ticks
                """, ("ticks", File.GetLastWriteTimeUtc(sample.Path).Ticks));
        }
        using var reopened = Open();
        Assert.Single(Directory.GetFiles(reopened.Root, "*.v5.*.bak"));
        await reopened.ReconcileAsync();
        Assert.Equal(unchanged ? Availability.Available : Availability.Damaged, reopened.GetBook(id).Editions.Single().Availability);
    }
}

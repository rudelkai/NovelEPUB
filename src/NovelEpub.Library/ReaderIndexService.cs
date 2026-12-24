using NovelEpub.Core.Reading;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    // Only the built-in reader may defer verification. Export and conversion still verify up front.
    public Edition? FindReaderCandidate(BookDetails book, LibraryProfile defaults) =>
        OrderedEditions(book, defaults).FirstOrDefault(e =>
            e.Availability == Availability.Available && File.Exists(Resolve(e)));

    public ReadingDocument OpenReader(BookDetails book, Edition? edition, SourceLocation? txt,
        LibraryProfile defaults, string encoding, ReadingPlace? saved, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string path = edition != null ? Resolve(edition) : Resolve(txt ?? throw new ArgumentNullException(nameof(txt)));
        string hash = edition?.Sha256 ?? book.Source?.Sha256 ?? throw new InvalidDataException("원본 정보가 없습니다.");
        string format = edition == null ? "TXT" : "EPUB";
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit) ||
            !Path.GetExtension(path).Equals("." + format, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("선택한 파일 정보를 확인하세요.");
        var profile = book.Override?.Effective(defaults) ?? defaults;
        string? cache = null;
        try
        {
            string relative = Path.Combine(".reader-cache", CheckedId(book.Id), $"{format}-{hash}.nri");
            ManagedPath(relative + ".pages");
            cache = ManagedPath(relative);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A non-writable or redirected cache must never prevent normal reading.
        }
        try
        {
            return ReadingDocument.OpenIndexed(path, hash, encoding, profile.Options,
                edition == null ? profile.ChaptersFor(hash) : null, cache, saved, token,
                edition == null ? null : (actual, ct) => VerifyReaderEdition(edition, path, actual, ct));
        }
        catch (ReadingFileChangedException)
        {
            MarkReaderChanged(book, edition, txt);
            throw;
        }
    }

    // ReadingDocument keeps a read-only handle throughout verification. Only open a
    // second handle for an unexpected hash or a v5 book's first verified read.
    // This keeps ZIP parsing off the reader's cursor and avoids a full startup scan.
    private bool VerifyReaderEdition(Edition edition, string path, string actual, CancellationToken token)
    {
        if (actual == edition.Integrity?.FileHash) return true;
        token.ThrowIfCancellationRequested();
        using var input = LibraryFiles.Open(path);
        using var db = database.Open();
        var known = EpubIntegrity.Load(db, edition.Id);
        if (!EpubIntegrity.Verify(input, edition.Sha256, actual, known, token, out var next)) return false;
        token.ThrowIfCancellationRequested();
        var stamp = LibraryFiles.Stamp(path);
        SaveEditionCheck(db, edition.Id, new(Availability.Available, stamp.Ticks, true, stamp.Length, next));
        return true;
    }

    public void MarkReaderChanged(BookDetails book, Edition? edition, SourceLocation? txt)
    {
        if (edition == null)
        {
            if (book.Source != null && txt != null) MarkLocation(book.Source.Id, txt, Availability.Changed);
            return;
        }
        using var db = database.Open();
        db.Execute(null, """
            UPDATE editions SET availability=$status WHERE id=$id AND book_id=$book AND output_sha256=$hash
                AND availability<>$removed
            """, ("status", (int)Availability.Damaged), ("id", edition.Id), ("book", book.Id),
            ("hash", edition.Sha256), ("removed", (int)Availability.Removed));
    }

    private void RemoveReaderIndexes(string bookId, string? epubHash = null)
    {
        try
        {
            string relative = Path.Combine(".reader-cache", CheckedId(bookId));
            string folder = ManagedPath(relative);
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                string name = Path.GetFileName(file);
                int prefix = name.StartsWith("EPUB-", StringComparison.Ordinal) ? 5 :
                    name.StartsWith("TXT-", StringComparison.Ordinal) && epubHash == null ? 4 : 0;
                if (prefix == 0 || name.Length < prefix + 64 || name[(prefix + 64)..] is not (".nri" or ".nri.pages")) continue;
                string hash = name.Substring(prefix, 64);
                if (!hash.All(Uri.IsHexDigit) || epubHash != null && epubHash != hash) continue;
                File.Delete(ManagedPath(Path.Combine(relative, name)));
            }
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Disposable indexes must not block a committed library deletion.
        }
    }
}

using Microsoft.Data.Sqlite;
using NovelEpub.Core.Epub;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    public async Task<ImportResult> ImportEpubAsync(string path, string? linkTo = null, bool accept = false,
        CancellationToken token = default)
    {
        path = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".epub", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("EPUB 파일을 선택하세요.");
        await operations.WaitAsync(token).ConfigureAwait(false);
        string? stage = null;
        string? owned = null;
        try
        {
            await using var input = LibraryFiles.Open(path);
            var digest = await LibraryFiles.FingerprintAsync(input, path, token).ConfigureAwait(false);
            using var db = database.Open();
            var existing = db.Read(null, """
                SELECT id,book_id FROM editions WHERE (output_sha256=$hash OR id IN
                    (SELECT edition_id FROM epub_integrity WHERE file_sha256=$hash)) AND availability<>$removed
                ORDER BY availability,provenance='generated' DESC,created_utc DESC LIMIT 1
                """, r => (Id: r.GetString(0), Book: r.GetString(1)), ("hash", digest.Hash),
                ("removed", (int)Availability.Removed)).SingleOrDefault();
            if (existing.Id is not null)
            {
                var stored = GetBook(existing.Book).Editions.Single(edition => edition.Id == existing.Id);
                if (!await VerifyEditionAsync(stored, token).ConfigureAwait(false))
                {
                    string final = Resolve(stored);
                    if (File.Exists(final))
                        throw new IOException("등록된 관리 EPUB이 손상되었거나 사용 중입니다. 해당 파일을 먼저 확인하세요.");
                    stage = ManagedPath(Stage(Id()));
                    string temporary = Path.Combine(stage, "edition.epub");
                    var copy = await LibraryFiles.FingerprintAsync(input, path, token, temporary).ConfigureAwait(false);
                    if (digest.Hash != copy.Hash)
                        throw new InvalidDataException("EPUB가 복사 중 변경되었습니다.");
                    PublishOutput(temporary, final);
                    await VerifyEditionAsync(stored, token).ConfigureAwait(false);
                }
                RecordOrigin(db, null, existing.Id, path);
                if (linkTo is not null)
                    await LinkEditionCoreAsync(existing.Id, linkTo, accept, token).ConfigureAwait(false);
                return new(linkTo ?? existing.Book, ImportOutcome.Duplicate, LinkCandidates(linkTo ?? existing.Book)
                    .Select(item => item.BookId).Distinct().ToArray());
            }

            input.Position = 0;
            var metadata = EpubMetadataReader.Read(input, token);
            var integrity = EpubIntegrity.Inspect(input, digest.Hash, token);
            string stem = Path.GetFileNameWithoutExtension(path);
            string id = Id();
            string book = linkTo ?? Id();
            stage = ManagedPath(Stage(id));
            string staged = Path.Combine(stage, "edition.epub");
            var copied = await LibraryFiles.FingerprintAsync(input, path, token, staged).ConfigureAwait(false);
            if (digest.Hash != copied.Hash)
                throw new InvalidDataException("EPUB가 읽는 동안 변경되었습니다.");
            using var write = db.BeginTransaction();
            string? source = null;
            if (linkTo is null)
            {
                InsertBook(db, write, book, metadata.Book, stem);
                if (metadata.Description is { } description)
                    db.Execute(write, "UPDATE books SET description=$value WHERE id=$id",
                        ("value", description), ("id", book));
            }
            else
                source = RequireLinkTarget(db, write, book);
            string relative = NextBookFile(Root, db, write, book, ".epub");
            string destination = ManagedPath(relative);
            PublishOutput(staged, destination);
            owned = destination;
            var stamp = LibraryFiles.Stamp(destination);
            db.Execute(write, """
                INSERT INTO editions(id,book_id,source_id,provenance,output_sha256,path,byte_length,last_write_ticks,
                    created_utc,original_name,identifier)
                VALUES($id,$book,$source,$kind,$hash,$path,$bytes,$ticks,$now,$file,$identifier)
                """, ("id", id), ("book", book), ("source", source), ("kind", source is null ? "imported" : "manual_link"),
                ("hash", digest.Hash), ("path", relative), ("bytes", stamp.Length), ("ticks", stamp.Ticks), ("now", Now()),
                ("file", stem), ("identifier", metadata.Identifier));
            integrity?.Store(db, write, id);
            RecordOrigin(db, write, id, path);
            PreferImported(db, write, book, id, accept);
            write.Commit();
            owned = null;
            return new(book, ImportOutcome.Added, LinkCandidates(book).Select(item => item.BookId).Distinct().ToArray());
        }
        finally
        {
            if (owned is not null)
                File.Delete(owned);
            if (stage is not null)
                LibraryFiles.CleanDirectory(stage);
            operations.Release();
        }
    }

    public IReadOnlyList<LinkCandidate> LinkCandidates(string book)
    {
        using var db = database.Open();
        return db.Read(null, """
            SELECT other.id,other.title,CASE WHEN other.current_source_id IS NULL THEN 'EPUB' ELSE 'TXT' END,e.id,
                coalesce(e.original_name,(SELECT path FROM source_locations WHERE source_id=other.current_source_id
                    ORDER BY availability,last_verified_utc DESC LIMIT 1))
            FROM books original JOIN books other ON original.id<>other.id AND other.archived=0
            LEFT JOIN editions e ON e.book_id=other.id AND e.provenance='imported' AND e.availability<>$removed
            WHERE original.id=$book AND
                ((original.current_source_id IS NULL AND other.current_source_id IS NOT NULL)
                    OR (original.current_source_id IS NOT NULL AND e.id IS NOT NULL))
                AND (other.title=original.title OR other.file_stem=original.file_stem OR e.original_name=original.file_stem)
            ORDER BY other.title,other.id,e.created_utc DESC
            """, r => new LinkCandidate(r.GetString(0), r.GetString(1), r.GetString(2), r.Text(3), r.Text(4)),
            ("book", book), ("removed", (int)Availability.Removed));
    }

    public IReadOnlyList<LinkCandidate> LinkTargets(string book, string search, bool wantTxt)
    {
        using var db = database.Open();
        string look = "%" + search.Trim().Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";
        return db.Read(null, """
            SELECT b.id,b.title,CASE WHEN $txt THEN 'TXT' ELSE 'EPUB' END,e.id,
                coalesce(e.original_name,(SELECT path FROM source_locations WHERE source_id=b.current_source_id
                    ORDER BY availability,last_verified_utc DESC LIMIT 1))
            FROM books b LEFT JOIN editions e ON NOT $txt AND e.book_id=b.id AND e.provenance='imported'
                AND e.availability<>$removed
            WHERE b.id<>$book AND b.archived=0 AND (($txt AND b.current_source_id IS NOT NULL)
                OR (NOT $txt AND e.id IS NOT NULL))
                AND (b.title LIKE $search ESCAPE '!' OR b.file_stem LIKE $search ESCAPE '!' OR b.author LIKE $search ESCAPE '!')
            ORDER BY b.title,b.id,e.created_utc DESC LIMIT 250
            """, r => new LinkCandidate(r.GetString(0), r.GetString(1), r.GetString(2), r.Text(3), r.Text(4)),
            ("book", book), ("txt", wantTxt), ("search", look), ("removed", (int)Availability.Removed));
    }

    public async Task LinkEditionAsync(string edition, string target, bool accept = false, CancellationToken token = default)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var db = database.Open();
            string owner = db.Scalar(null, "SELECT book_id FROM editions WHERE id=$id AND availability<>$removed",
                ("id", edition), ("removed", (int)Availability.Removed)) as string
                ?? throw new InvalidOperationException("연결할 EPUB을 찾을 수 없습니다.");
            var item = GetBook(owner).Editions.Single(e => e.Id == edition);
            if (!await VerifyEditionAsync(item, token).ConfigureAwait(false))
                throw new IOException("연결할 EPUB을 읽을 수 없거나 해시가 다릅니다.");
            await LinkEditionCoreAsync(edition, target, accept, token).ConfigureAwait(false);
        }
        finally { operations.Release(); }
    }

    private async Task LinkEditionCoreAsync(string edition, string target, bool accept, CancellationToken token)
    {
        using var db = database.Open();
        using var write = db.BeginTransaction();
        string source = RequireLinkTarget(db, write, target);
        var former = db.Read(write, "SELECT book_id,provenance FROM editions WHERE id=$id",
            r => (Book: r.GetString(0), Provenance: r.GetString(1)), ("id", edition)).Single();
        if (former.Provenance == "generated")
        {
            if (former.Book != target)
                throw new InvalidOperationException("이 EPUB에는 다른 TXT의 검증된 변환 기록이 있습니다.");
            return;
        }
        if (former.Provenance == "manual_link" && former.Book != target)
            throw new InvalidOperationException("이미 다른 TXT에 수동 연결된 EPUB입니다.");
        if (former.Book != target)
        {
            db.Execute(write, """
                UPDATE books SET preferred_edition_id=(SELECT id FROM editions WHERE book_id=$book AND id<>$id
                    AND availability<>$removed ORDER BY created_utc DESC LIMIT 1)
                WHERE id=$book AND preferred_edition_id=$id
                """, ("book", former.Book), ("id", edition), ("removed", (int)Availability.Removed));
        }
        db.Execute(write, """
            UPDATE editions SET book_id=$target,source_id=$source,provenance='manual_link' WHERE id=$id
            """, ("target", target), ("source", source), ("id", edition));
        if (former.Book != target)
        {
            int emptied = db.Execute(write, """
                UPDATE books SET archived=1,updated_utc=$now WHERE id=$book AND current_source_id IS NULL
                AND NOT EXISTS (SELECT 1 FROM editions WHERE book_id=$book AND availability<>$removed)
                """, ("book", former.Book), ("now", Now()), ("removed", (int)Availability.Removed));
            // When a reference-only TXT takes over a same-title EPUB, reuse the existing folder.
            if (emptied != 0)
                db.Execute(write, """
                    UPDATE book_folders SET book_id=$target WHERE book_id=$old
                    AND NOT EXISTS (SELECT 1 FROM book_folders WHERE book_id=$target)
                    AND EXISTS (SELECT 1 FROM books a JOIN books b ON a.title=b.title
                        WHERE a.id=$old AND b.id=$target AND a.override_json IS NULL)
                    """, ("target", target), ("old", former.Book));
        }
        PreferImported(db, write, target, edition, accept);
        if (former.Book != target)
            QueueLayout(db, write, target);
        write.Commit();
        await ArrangeBookAsync(db, target, token).ConfigureAwait(false);
    }

    public void AcceptExisting(string book, bool accept)
    {
        using var db = database.Open();
        int updated = db.Execute(null, """
            UPDATE books SET accepted_existing=$accept,updated_utc=$now WHERE id=$book AND
                (NOT $accept OR EXISTS(SELECT 1 FROM editions WHERE book_id=$book AND provenance='manual_link'
                    AND source_id=books.current_source_id AND availability=0))
            """, ("accept", accept), ("now", Now()), ("book", book));
        if (updated == 0)
            throw new InvalidOperationException("현재 TXT에 연결된 정상 기존 EPUB이 필요합니다.");
    }

    private static string RequireLinkTarget(SqliteConnection db, SqliteTransaction write, string book) =>
        db.Scalar(write, "SELECT current_source_id FROM books WHERE id=$id AND archived=0", ("id", book)) as string
        ?? throw new InvalidOperationException("먼저 도서에 TXT 원본을 등록하세요.");

    private static void PreferImported(SqliteConnection db, SqliteTransaction write, string book, string edition, bool accept)
    {
        db.Execute(write, """
            UPDATE books SET preferred_edition_id=CASE WHEN $accept OR preferred_edition_id IS NULL THEN $edition
                ELSE preferred_edition_id END,accepted_existing=CASE WHEN $accept THEN 1 ELSE accepted_existing END,
                updated_utc=$now WHERE id=$book
            """, ("edition", edition), ("accept", accept), ("now", Now()), ("book", book));
    }

    private void RecordOrigin(SqliteConnection db, SqliteTransaction? write, string edition, string path)
    {
        if (!IsManagedPath(path))
            db.Execute(write, "INSERT OR IGNORE INTO edition_origins(edition_id,path_key) VALUES($id,$path)",
                ("id", edition), ("path", PathKey(path)));
    }
}

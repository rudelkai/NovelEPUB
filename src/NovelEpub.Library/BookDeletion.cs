using Microsoft.Data.Sqlite;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    private sealed record DeletionFile(string Id, string? BookId, string Path, string Hash);

    public async Task DeleteBooksAsync(IEnumerable<string> bookIds, bool deleteManagedFiles,
        CancellationToken token = default)
    {
        string[] ids = bookIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
            return;
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var db = database.Open();
            RequireFinishedDeletions(db);
            db.Execute(null, "CREATE TEMP TABLE selected_books(id TEXT PRIMARY KEY)");
            using (var selection = db.BeginTransaction())
            {
                foreach (string id in ids)
                {
                    token.ThrowIfCancellationRequested();
                    if (db.Execute(selection, "INSERT INTO selected_books SELECT id FROM books WHERE id=$id",
                        ("id", id)) != 1)
                        throw new InvalidOperationException("선택한 도서가 변경되었습니다. 목록을 다시 확인하세요.");
                }
                selection.Commit();
            }
            if (db.Scalar(null, """
                SELECT 1 FROM conversion_jobs WHERE book_id IN selected_books AND state IN ('queued','running','commit_pending')
                UNION ALL SELECT 1 FROM layout_pending WHERE book_id IN selected_books AND old_path IS NOT NULL LIMIT 1
                """) is not null)
                throw new InvalidOperationException("진행 중인 변환이나 파일 이동을 마친 뒤 삭제하세요.");

            List<DeletionFile> files = deleteManagedFiles
                ? await PrepareDeletionsAsync(db, ids, token).ConfigureAwait(false) : [];
            if (files.Count > 0)
            {
                using var log = db.BeginTransaction();
                foreach (var file in files)
                    db.Execute(log, "INSERT INTO pending_deletions(id,book_id,path,sha256) VALUES($id,$book,$path,$hash)",
                        ("id", file.Id), ("book", file.BookId), ("path", file.Path), ("hash", file.Hash));
                log.Commit();
            }

            try
            {
                foreach (var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    string stage = DeletionStage(file.Id);
                    Directory.CreateDirectory(Path.GetDirectoryName(stage)!);
                    File.Move(ManagedPath(file.Path), stage);
                }
                token.ThrowIfCancellationRequested();
                using var write = db.BeginTransaction();
                db.Execute(write, """
                    UPDATE books SET current_source_id=NULL,preferred_edition_id=NULL WHERE id IN selected_books;
                    DELETE FROM conversion_jobs WHERE book_id IN selected_books;
                    DELETE FROM edition_origins WHERE edition_id IN (SELECT id FROM editions WHERE book_id IN selected_books);
                    DELETE FROM editions WHERE book_id IN selected_books;
                    DELETE FROM source_locations WHERE source_id IN (SELECT id FROM sources WHERE book_id IN selected_books);
                    DELETE FROM sources WHERE book_id IN selected_books;
                    CREATE TEMP TABLE selected_tags AS SELECT DISTINCT tag_id FROM book_tags WHERE book_id IN selected_books;
                    DELETE FROM book_tags WHERE book_id IN selected_books;
                    DELETE FROM tags WHERE id IN selected_tags AND NOT EXISTS (SELECT 1 FROM book_tags WHERE tag_id=tags.id);
                    DELETE FROM books WHERE id IN selected_books;
                    """);
                token.ThrowIfCancellationRequested();
                write.Commit();
                foreach (var id in ids) RemoveReaderIndexes(id);
            }
            finally
            {
                // Complete or roll back the physical moves even if the caller cancelled.
                if (files.Count > 0)
                    await FinishDeletionsAsync(db).ConfigureAwait(false);
            }
        }
        finally { operations.Release(); }
    }

    private async Task<List<DeletionFile>> PrepareDeletionsAsync(SqliteConnection db, string[] ids, CancellationToken token)
    {
        var protectedPaths = db.Read(null, """
            SELECT path_key FROM edition_origins
            UNION ALL SELECT l.path_key FROM source_locations l JOIN sources s ON l.source_id=s.id
                WHERE l.storage_kind=$reference OR s.book_id NOT IN selected_books
            UNION ALL SELECT path FROM editions WHERE book_id NOT IN selected_books
            """, r => PathKey(r.GetString(0)), ("reference", (int)SourceStorage.Reference)).ToHashSet(StringComparer.Ordinal);
        foreach (var cover in db.Read(null, """
            SELECT override_json FROM books WHERE override_json IS NOT NULL AND id NOT IN selected_books
            """, r => ReadProfile(r.GetString(0))?.CoverPath))
            if (cover is not null)
                protectedPaths.Add(PathKey(cover));

        var files = new List<DeletionFile>();
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            string? folder = db.Scalar(null, "SELECT name FROM book_folders WHERE book_id=$id", ("id", id)) as string;
            foreach (var file in BookFiles(db, id))
            {
                string path = ManagedPath(file.Path);
                string extension = Path.GetExtension(file.Path);
                bool expectedType = file.Kind switch
                {
                    "edition" => extension == ".epub",
                    "source" => extension == ".txt",
                    "cover" => extension is ".jpg" or ".jpeg" or ".png",
                    _ => false
                };
                if (folder is null || folder != SafeName(folder, "도서") || !expectedType ||
                    !MatchesBookFile(file.Path, folder, extension) || Path.GetRelativePath(Root, path) != file.Path ||
                    protectedPaths.Contains(PathKey(path)) || !protectedPaths.Add(PathKey(file.Path)))
                    throw new InvalidDataException($"단독으로 관리하는 파일인지 확인할 수 없습니다. 기록만 삭제할 수 있습니다. ({file.Path})");
                try
                {
                    var (digest, matches) = await CheckManagedAsync(db, file.Path, path, file.Hash, token).ConfigureAwait(false);
                    if (!matches)
                        throw new InvalidDataException($"기록과 내용이 다른 파일입니다. 파일을 확인하거나 기록만 삭제하세요. ({file.Path})");
                    files.Add(new(Id(), id, file.Path, digest.Hash));
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            }
        }
        return files;
    }

    private string DeletionStage(string id) => ManagedPath(Path.Combine(".deleting", CheckedId(id) + ".tmp"));

    private static void RequireFinishedDeletions(SqliteConnection db)
    {
        if (db.Scalar(null, "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='pending_deletions'") is not null &&
            db.Scalar(null, "SELECT 1 FROM pending_deletions LIMIT 1") is not null)
            throw new InvalidOperationException("삭제 작업 복구가 필요합니다. 설정에서 전체 무결성 검사를 실행하세요.");
    }

    private async Task<int> FinishDeletionsAsync(SqliteConnection db)
    {
        var files = db.Read(null, "SELECT id,book_id,path,sha256 FROM pending_deletions",
            r => new DeletionFile(r.GetString(0), r.Text(1), r.GetString(2), r.GetString(3)));
        if (files.Count == 0)
            return 0;
        var errors = new List<string>();
        using var write = db.BeginTransaction();
        foreach (var file in files)
        {
            try
            {
                string stage = DeletionStage(file.Id);
                string original = ManagedPath(file.Path);
                if (!file.Path.StartsWith("Books" + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                    Path.GetRelativePath(Root, original) != file.Path)
                    throw new InvalidDataException("관리 파일 경로가 올바르지 않습니다.");
                Fingerprint? digest;
                try { digest = await LibraryFiles.FingerprintAsync(stage, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { digest = null; }
                if (digest is not null)
                {
                    if (digest.Value.Hash != file.Hash)
                        throw new InvalidDataException($"삭제 대기 파일의 내용이 변경되었습니다. ({stage})");
                    if (file.BookId is null)
                        File.Delete(stage);
                    else
                        File.Move(stage, original);
                }
                if (file.BookId is null)
                    RemoveEmptyParents(original);
                db.Execute(write, "DELETE FROM pending_deletions WHERE id=$id", ("id", file.Id));
            }
            catch (Exception ex) when (LibraryFiles.IsFileError(ex)) { errors.Add(ex.Message); }
        }
        write.Commit();
        if (errors.Count > 0)
        {
            RecoveryRequired = true;
            throw new IOException($"삭제 작업 중 파일 {errors.Count:N0}개 정리가 보류되었습니다. 전체 무결성 검사로 다시 시도하세요. {errors[0]}");
        }
        return files.Count;
    }
}

using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    // Reserve a folder only when there is a managed file. A reference-only TXT needs no directory.
    private static string BookFolder(string root, SqliteConnection db, SqliteTransaction? write, string book)
    {
        if (db.Scalar(write, "SELECT name FROM book_folders WHERE book_id=$book", ("book", book)) is string name)
        {
            if (name != SafeName(name, "도서") || name.Length > 100)
                throw new InvalidDataException("도서 폴더 이름이 올바르지 않습니다.");
            return name;
        }

        string title = db.Scalar(write, "SELECT title FROM books WHERE id=$book", ("book", book)) as string
            ?? throw new InvalidOperationException("도서를 찾을 수 없습니다.");
        string stem = FolderStem(title);
        for (int number = 1; ; number++)
        {
            string candidate = Numbered(stem, number);
            string key = candidate.Normalize().ToUpperInvariant();
            if (db.Scalar(write, "SELECT 1 FROM book_folders WHERE name_key=$key", ("key", key)) is not null ||
                Path.Exists(ManagedPath(root, Path.Combine("Books", candidate))))
                continue;
            db.Execute(write, "INSERT INTO book_folders(book_id,name,name_key) VALUES($book,$name,$key)",
                ("book", book), ("name", candidate), ("key", key));
            return candidate;
        }
    }

    private static string FolderStem(string title)
    {
        string name = SafeName(title.Normalize(), "도서");
        // The title is used twice in the path. Leave room for numbering and the extension.
        if (name.Length > 80)
            name = name[..(char.IsHighSurrogate(name[79]) ? 79 : 80)];
        return SafeName(name, "도서");
    }

    private static string Numbered(string stem, int number) => number == 1 ? stem : $"{stem} ({number})";
    private static string FileStem(string folder, string extension) => extension is ".txt" or ".epub" ? folder : "표지";

    private static string NextBookFile(string root, SqliteConnection db, SqliteTransaction? write,
        string book, string extension)
    {
        string folder = BookFolder(root, db, write, book);
        string stem = FileStem(folder, extension);
        for (int number = 1; ; number++)
        {
            string relative = Path.Combine("Books", folder, Numbered(stem, number) + extension);
            if (Path.Exists(ManagedPath(root, relative)))
                continue;
            // Missing and pruned editions still have a history. Never reuse their paths.
            if (db.Scalar(write, """
                SELECT 1 FROM editions WHERE path=$path
                UNION ALL SELECT 1 FROM source_locations WHERE path_key=$key
                UNION ALL SELECT 1 FROM conversion_jobs WHERE book_id=$book AND final_path=$path
                    AND state IN ('queued','running','commit_pending')
                UNION ALL SELECT 1 FROM layout_pending WHERE book_id=$book AND new_path=$path LIMIT 1
                """, ("path", relative), ("key", PathKey(relative)), ("book", book)) is null)
                return relative;
        }
    }

    private static bool MatchesBookFile(string relative, string folder, string extension)
    {
        if (Path.GetDirectoryName(relative) != Path.Combine("Books", folder) ||
            Path.GetExtension(relative) != extension)
            return false;
        string name = Path.GetFileNameWithoutExtension(relative);
        string stem = FileStem(folder, extension);
        return name == stem || name.StartsWith(stem + " (", StringComparison.Ordinal) && name.EndsWith(')') &&
            int.TryParse(name.AsSpan(stem.Length + 2, name.Length - stem.Length - 3), out int number) &&
            number > 1 && name == Numbered(stem, number);
    }

    private static void QueueLayout(SqliteConnection db, SqliteTransaction write, string book) =>
        db.Execute(write, "INSERT OR IGNORE INTO layout_pending(book_id) VALUES($book)", ("book", book));

    private sealed record BookFile(string Kind, string Id, string Path, string Hash);

    private static List<BookFile> BookFiles(SqliteConnection db, string book)
    {
        var files = db.Read(null, """
            SELECT 'edition',id,path,coalesce(v.file_sha256,output_sha256),created_utc FROM editions
                LEFT JOIN epub_integrity v ON v.edition_id=id WHERE book_id=$book AND availability<>$removed
            UNION ALL
            SELECT 'source',l.id,l.path,s.source_sha256,s.created_utc FROM sources s JOIN source_locations l ON l.source_id=s.id
                WHERE s.book_id=$book AND l.storage_kind=$managed
            ORDER BY 5,2
            """, r => new BookFile(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)),
            ("book", book), ("removed", (int)Availability.Removed), ("managed", (int)SourceStorage.ManagedCopy));
        var profile = ReadProfile(db.Scalar(null, "SELECT override_json FROM books WHERE id=$id", ("id", book)) as string);
        if (profile is { CoverPath: { } path, CoverSha256: { } hash })
            files.Add(new("cover", book, path, hash));
        return files;
    }

    // The queue is written in the same transaction as the metadata change. Record one rename at
    // a time so a crash between File.Move and the SQLite commit can be recovered by checking SHA-256.
    private async Task ArrangeBookAsync(SqliteConnection db, string book, CancellationToken token)
    {
        var pending = db.Read(null, "SELECT old_path,new_path FROM layout_pending WHERE book_id=$book",
            r => (From: r.Text(0), To: r.Text(1)), ("book", book));
        if (pending.Count == 0)
            return;
        if (db.Scalar(null, "SELECT 1 FROM conversion_jobs WHERE book_id=$book AND state='commit_pending'",
            ("book", book)) is not null)
            throw new IOException("EPUB 등록 복구가 끝난 뒤 폴더를 정리합니다.");
        var files = BookFiles(db, book);
        if (files.Count > 0)
        {
            string folder = BookFolder(Root, db, null, book);
            var (from, to) = pending[0];
            Exception? deferred = null;
            foreach (var file in files.OrderByDescending(file => file.Path == from))
            {
                token.ThrowIfCancellationRequested();
                string extension = Path.GetExtension(file.Path);
                if (MatchesBookFile(file.Path, folder, extension))
                    continue;
                if (!file.Path.StartsWith("Books" + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                    extension is not (".epub" or ".txt" or ".png" or ".jpg" or ".jpeg"))
                    throw new InvalidDataException("정리할 도서 파일의 경로가 올바르지 않습니다.");
                string old = ManagedPath(file.Path);
                if (Path.GetRelativePath(Root, old) != file.Path ||
                    db.Scalar(null, "SELECT 1 FROM source_locations WHERE path_key=$key AND storage_kind=$reference",
                        ("key", PathKey(old)), ("reference", (int)SourceStorage.Reference)) is not null)
                    throw new InvalidDataException($"원본 참조 경로는 이동할 수 없습니다. ({file.Path})");
                bool resume = file.Path == from && to is not null && MatchesBookFile(to, folder, extension);
                string next = resume ? to! : NextBookFile(Root, db, null, book, extension);
                string target = ManagedPath(next);
                bool moved = resume && !File.Exists(old) && File.Exists(target);
                try
                {
                    var (_, matches) = await CheckManagedAsync(db, file.Path, moved ? target : old, file.Hash, token)
                        .ConfigureAwait(false);
                    if (!matches)
                        throw new InvalidDataException($"도서 파일의 해시가 달라 폴더 정리를 보류했습니다. ({file.Path})");
                }
                catch (Exception ex) when (!resume && LibraryFiles.IsFileError(ex))
                {
                    // One missing historical edition should not stop the rest of the book from moving.
                    deferred ??= ex;
                    continue;
                }
                if (!moved)
                {
                    if (Path.Exists(target))
                    {
                        next = NextBookFile(Root, db, null, book, extension);
                        target = ManagedPath(next);
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    db.Execute(null, "UPDATE layout_pending SET old_path=$old,new_path=$new WHERE book_id=$book",
                        ("old", file.Path), ("new", next), ("book", book));
                    File.Move(old, target);
                }
                CommitBookFile(db, book, file, next);
                RemoveEmptyParents(old);
            }
            if (deferred is not null)
                throw new IOException(deferred.Message, deferred);
        }
        db.Execute(null, "DELETE FROM layout_pending WHERE book_id=$book", ("book", book));
    }

    private static void CommitBookFile(SqliteConnection db, string book, BookFile file, string next)
    {
        using var write = db.BeginTransaction();
        switch (file.Kind)
        {
            case "edition":
                db.Execute(write, "UPDATE editions SET path=$path WHERE id=$id", ("path", next), ("id", file.Id));
                db.Execute(write, "UPDATE conversion_jobs SET final_path=$path WHERE book_id=$book AND edition_id=$id",
                    ("path", next), ("book", book), ("id", file.Id));
                break;
            case "source":
                db.Execute(write, "UPDATE source_locations SET path=$path,path_key=$key WHERE id=$id",
                    ("path", next), ("key", PathKey(next)), ("id", file.Id));
                break;
            case "cover":
                var profile = ReadProfile(db.Scalar(write, "SELECT override_json FROM books WHERE id=$book",
                    ("book", book)) as string)!;
                db.Execute(write, "UPDATE books SET override_json=$json WHERE id=$book",
                    ("json", JsonSerializer.Serialize(profile with { CoverPath = next })), ("book", book));
                break;
        }
        db.Execute(write, "UPDATE layout_pending SET old_path=NULL,new_path=NULL WHERE book_id=$book", ("book", book));
        write.Commit();
    }

    private void RemoveEmptyParents(string path)
    {
        string books = Path.Combine(Root, "Books");
        for (var parent = Path.GetDirectoryName(path); parent is not null && parent != books && Inside(books, parent);
            parent = Path.GetDirectoryName(parent))
        {
            try { Directory.Delete(parent, recursive: false); }
            catch (Exception ex) when (LibraryFiles.IsFileError(ex)) { break; }
        }
    }
}

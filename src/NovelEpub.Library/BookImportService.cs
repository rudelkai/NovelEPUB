using Microsoft.Data.Sqlite;
using NovelEpub.Core.Models;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    public static ScanResult Scan(IEnumerable<string> paths, bool recursive, CancellationToken token = default) =>
        LibraryFiles.Scan(paths, recursive, token);

    public async Task<ImportResult> ImportTextAsync(string path, SourceStorage storage = SourceStorage.Reference,
        string? replaceBook = null, bool allowSeparate = false, BookMetadata? suggested = null,
        CancellationToken token = default)
    {
        path = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("TXT 파일을 선택하세요.");
        await operations.WaitAsync(token).ConfigureAwait(false);
        string? stage = null;
        try
        {
            string? snapshot = null;
            if (storage == SourceStorage.ManagedCopy)
            {
                stage = ManagedPath(Stage(Id()));
                snapshot = Path.Combine(stage, "source.txt");
            }
            await using var input = LibraryFiles.Open(path);
            var digest = await LibraryFiles.FingerprintAsync(input, path, token, snapshot).ConfigureAwait(false);
            using var db = database.Open();
            using var write = db.BeginTransaction();
            string filename = Path.GetFileNameWithoutExtension(path);
            var existing = db.Read(write, "SELECT id,book_id FROM sources WHERE source_sha256=$hash",
                r => (Source: r.GetString(0), Book: r.GetString(1)), ("hash", digest.Hash)).SingleOrDefault();
            var conflicting = db.Read(write, """
                SELECT DISTINCT s.book_id FROM source_locations l JOIN sources s ON s.id=l.source_id
                JOIN books b ON b.current_source_id=s.id
                WHERE l.path_key=$path AND s.source_sha256<>$hash
                """, r => r.GetString(0), ("path", PathKey(path)), ("hash", digest.Hash));
            db.Execute(write, """
                UPDATE source_locations SET availability=$changed
                WHERE path_key=$path AND source_id IN (SELECT id FROM sources WHERE source_sha256<>$hash)
                """, ("changed", (int)Availability.Changed), ("path", PathKey(path)), ("hash", digest.Hash));
            if (existing.Source is not null && replaceBook is not null && existing.Book != replaceBook)
                throw new InvalidOperationException("같은 바이트의 TXT가 이미 다른 도서에 등록되어 있습니다.");
            var namedSources = existing.Source is null && replaceBook is null && !allowSeparate
                ? db.Read(write, """
                    SELECT id FROM books WHERE archived=0 AND current_source_id IS NOT NULL
                    AND (title=$title OR file_stem=$stem) ORDER BY title,id
                    """, r => r.GetString(0), ("title", suggested?.Title ?? filename), ("stem", filename)) : [];
            if (existing.Source is null && replaceBook is null && !allowSeparate &&
                (conflicting.Count != 0 || namedSources.Count != 0))
            {
                var choices = conflicting.Concat(namedSources).Distinct().ToArray();
                write.Commit();
                return new(choices[0], ImportOutcome.ChangedCandidate, choices, conflicting.Count > 0);
            }

            string? previous = replaceBook is null ? null : db.Read(write,
                "SELECT current_source_id FROM books WHERE id=$id", r => r.Text(0), ("id", replaceBook)).Single();
            string book = existing.Book ?? replaceBook ?? Id();
            string source = existing.Source ?? Id();
            var candidates = db.Read(write, """
                SELECT id FROM books WHERE archived=0 AND id<>$id AND (title=$title OR file_stem=$stem)
                ORDER BY title,id
                """, r => r.GetString(0), ("id", book), ("title", suggested?.Title ?? filename), ("stem", filename));
            if (existing.Source is null)
            {
                if (replaceBook is null)
                    InsertBook(db, write, book, suggested ?? new(Title: filename), filename);
                db.Execute(write, """
                    INSERT INTO sources(id,book_id,source_sha256,byte_length,created_utc,predecessor_id)
                    VALUES($id,$book,$hash,$size,$now,$previous)
                    """, ("id", source), ("book", book), ("hash", digest.Hash), ("size", digest.Length), ("now", Now()),
                    ("previous", previous));
            }

            string? ownedCopy = null;
            try
            {
                if (snapshot is not null)
                {
                    string relative = db.Scalar(write,
                        "SELECT path FROM source_locations WHERE source_id=$source AND storage_kind=$storage LIMIT 1",
                        ("source", source), ("storage", (int)storage)) as string
                        ?? NextBookFile(Root, db, write, book, ".txt");
                    string final = ManagedPath(relative);
                    if (!File.Exists(final))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
                        File.Move(snapshot, final);
                        ownedCopy = final;
                    }
                    else if ((await LibraryFiles.FingerprintAsync(final, token).ConfigureAwait(false)).Hash != digest.Hash)
                        throw new InvalidDataException("이미 있는 관리 원본의 내용이 일치하지 않습니다.");
                    var stamp = LibraryFiles.Stamp(final);
                    WriteLocation(db, write, source, relative, storage, new(digest.Hash, stamp.Length, stamp.Ticks));
                }
                else
                {
                    WriteLocation(db, write, source, path, storage, digest);
                }

                if (existing.Source is null || replaceBook is not null && previous != source)
                {
                    db.Execute(write, """
                        UPDATE books SET current_source_id=$source,accepted_existing=0,updated_utc=$now WHERE id=$book
                        """, ("source", source), ("now", Now()), ("book", book));
                }
                write.Commit();
                return new(book, replaceBook is not null && previous != source ? ImportOutcome.Revision :
                    existing.Source is null ? ImportOutcome.Added : ImportOutcome.Duplicate, candidates, conflicting.Count > 0);
            }
            catch
            {
                if (ownedCopy is not null)
                    File.Delete(ownedCopy);
                throw;
            }
        }
        finally
        {
            if (stage is not null)
                LibraryFiles.CleanDirectory(stage);
            operations.Release();
        }
    }

    public async Task RelinkTextAsync(string bookId, string path, CancellationToken token = default)
    {
        if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("TXT 파일을 선택하세요.");
        path = Path.GetFullPath(path);
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var source = GetBook(bookId).Source ?? throw new InvalidOperationException("연결할 TXT 기록이 없습니다.");
            var digest = await LibraryFiles.FingerprintAsync(path, token).ConfigureAwait(false);
            if (digest.Hash != source.Sha256)
                throw new InvalidDataException("선택한 TXT의 SHA-256이 다릅니다. 새 원본 버전으로 등록할 수 있습니다.");
            using var db = database.Open();
            WriteLocation(db, null, source.Id, path, SourceStorage.Reference, digest);
        }
        finally { operations.Release(); }
    }

    private static void WriteLocation(SqliteConnection db, SqliteTransaction? write, string source, string path,
        SourceStorage storage, Fingerprint digest)
    {
        db.Execute(write, """
            INSERT INTO source_locations(id,source_id,storage_kind,path,path_key,byte_length,last_write_ticks,last_verified_utc)
            VALUES($id,$source,$storage,$path,$key,$length,$ticks,$now)
            ON CONFLICT(source_id,path_key) DO UPDATE SET path=excluded.path,byte_length=excluded.byte_length,
                last_write_ticks=excluded.last_write_ticks,last_verified_utc=excluded.last_verified_utc,availability=0
            """, ("id", Id()), ("source", source), ("storage", (int)storage), ("path", path), ("key", PathKey(path)),
            ("length", digest.Length), ("ticks", digest.WriteTicks), ("now", Now()));
    }

    private static void InsertBook(SqliteConnection db, SqliteTransaction write, string id, BookMetadata metadata,
        string filename)
    {
        db.Execute(write, """
            INSERT INTO books(id,title,author,series,volume,language,file_stem,created_utc,updated_utc)
            VALUES($id,$title,$author,$series,$volume,$language,$stem,$now,$now)
            """, ("id", id), ("title", string.IsNullOrWhiteSpace(metadata.Title) ? filename : metadata.Title.Trim()),
            ("author", metadata.Author?.Trim() ?? ""), ("series", metadata.Series?.Trim() ?? ""),
            ("volume", metadata.Volume?.ToString("G29", System.Globalization.CultureInfo.InvariantCulture)),
            ("language", metadata.Language), ("stem", filename), ("now", Now()));
    }
}

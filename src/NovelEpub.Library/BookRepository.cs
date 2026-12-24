using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    public BookDetails GetBook(string id)
    {
        using var db = database.Open();
        using var read = db.BeginTransaction(deferred: true);
        var book = db.Read(read, """
            SELECT title,author,series,volume,language,description,current_source_id,override_json,created_utc,
                   archived,accepted_existing,preferred_edition_id
            FROM books WHERE id=$id
            """, r => (Metadata: ReadMetadata(r, 0), Description: r.GetString(5), Source: r.Text(6), Override: r.Text(7),
                Added: r.GetString(8), Archived: r.GetBoolean(9), Accepted: r.GetBoolean(10), Preferred: r.Text(11)),
            ("id", id)).Single();
        SourceRevision? source = null;
        if (book.Source is { } current)
        {
            var revision = db.Read(read, "SELECT source_sha256,byte_length FROM sources WHERE id=$id",
                r => (Hash: r.GetString(0), Length: r.GetInt64(1)), ("id", current)).Single();
            var locations = db.Read(read, """
                SELECT path,storage_kind,availability,byte_length,last_write_ticks FROM source_locations
                WHERE source_id=$id ORDER BY availability, storage_kind DESC, last_verified_utc DESC
                """, r => new SourceLocation(r.GetString(0), (SourceStorage)r.GetInt32(1), (Availability)r.GetInt32(2),
                r.GetInt64(3), r.GetInt64(4)), ("id", current));
            source = new(current, revision.Hash, revision.Length, locations);
        }
        var editions = db.Read(read, """
            SELECT e.id,e.path,e.provenance,e.conversion_key,e.settings_hash,s.source_sha256,e.output_sha256,
                   e.byte_length,e.last_write_ticks,e.availability,e.created_utc,e.encoding,e.preset,e.warnings,
                   v.file_sha256,v.content_sha256,v.bookmark_sha256
            FROM editions e LEFT JOIN sources s ON s.id=e.source_id LEFT JOIN epub_integrity v ON v.edition_id=e.id
            WHERE e.book_id=$id ORDER BY e.id=$preferred DESC,e.created_utc DESC,e.id
            """, r => new Edition(r.GetString(0), r.GetString(1), r.GetString(2), r.Text(3), r.Text(4), r.Text(5),
                r.GetString(6), r.GetInt64(7), r.GetInt64(8), (Availability)r.GetInt32(9), r.GetString(10),
                r.Text(11), r.Text(12), r.Text(13)) { Integrity = EpubIntegrity.FromRow(r, 14) }, ("id", id), ("preferred", book.Preferred));
        var tags = db.Read(read, """
            SELECT t.name FROM book_tags bt JOIN tags t ON t.id=bt.tag_id WHERE bt.book_id=$id ORDER BY t.name
            """, r => r.GetString(0), ("id", id));
        return new(id, book.Metadata, book.Description, tags, source, editions, ReadProfile(book.Override), book.Added,
            book.Archived, book.Accepted, book.Preferred);
    }

    public IReadOnlyList<JobHistory> History(string id)
    {
        using var db = database.Open();
        return db.Read(null, """
            SELECT id,state,started_utc,finished_utc,error_message FROM conversion_jobs
            WHERE book_id=$id ORDER BY started_utc DESC,id
            """, r => new JobHistory(r.GetString(0), r.GetString(1), r.GetString(2), r.Text(3), r.Text(4)), ("id", id));
    }

    public void Edit(string id, BookMetadata metadata, string description, IEnumerable<string> tags)
    {
        if (!operations.Wait(0))
            throw new InvalidOperationException("라이브러리 작업이 끝난 뒤 도서 정보를 수정하세요.");
        try
        {
            using var db = database.Open();
            if (db.Scalar(null, "SELECT 1 FROM layout_pending WHERE book_id=$id AND old_path IS NOT NULL",
                ("id", id)) is not null)
                ArrangeBookAsync(db, id, default).GetAwaiter().GetResult();
            EditMetadata(db, id, metadata, description, tags);
            try { ArrangeBookAsync(db, id, default).GetAwaiter().GetResult(); }
            catch (Exception ex) when (LibraryFiles.IsFileError(ex) || ex is SqliteException)
            {
                throw new IOException("도서 정보는 저장했습니다. 다음 실행 때 폴더 정리를 다시 시도합니다. " + ex.Message, ex);
            }
        }
        finally { operations.Release(); }
    }

    private static void EditMetadata(SqliteConnection db, string id, BookMetadata metadata, string description,
        IEnumerable<string> tags)
    {
        string title = metadata.Title?.Trim() ?? string.Empty;
        if (title.Length == 0)
            throw new ArgumentException("도서 제목을 입력하세요.");
        if (metadata.Volume is <= 0 || (metadata.Volume is not null && string.IsNullOrWhiteSpace(metadata.Series)))
            throw new ArgumentException("권수를 지정하려면 시리즈 이름과 양수인 권수가 필요합니다.");
        using var write = db.BeginTransaction();
        var previous = db.Scalar(write, "SELECT title FROM books WHERE id=$id", ("id", id)) as string
            ?? throw new InvalidOperationException("도서를 찾을 수 없습니다.");
        if (FolderStem(previous) != FolderStem(title))
        {
            if (db.Scalar(write, "SELECT 1 FROM conversion_jobs WHERE book_id=$id AND state='commit_pending'",
                ("id", id)) is not null)
                throw new InvalidOperationException("EPUB 등록 복구가 끝난 뒤 이름을 변경하세요.");
            db.Execute(write, "DELETE FROM book_folders WHERE book_id=$id", ("id", id));
            QueueLayout(db, write, id);
        }
        db.Execute(write, """
            UPDATE books SET title=$title,author=$author,series=$series,volume=$volume,language=$language,
                description=$description,updated_utc=$now WHERE id=$id
            """, ("title", title), ("author", metadata.Author?.Trim() ?? ""), ("series", metadata.Series?.Trim() ?? ""),
            ("volume", metadata.Volume?.ToString("G29", CultureInfo.InvariantCulture)), ("language", metadata.Language),
            ("description", description), ("now", Now()), ("id", id));
        db.Execute(write, "DELETE FROM book_tags WHERE book_id=$id", ("id", id));
        foreach (string name in tags.Select(value => value.Trim()).Where(value => value.Length > 0))
        {
            string normalized = name.Normalize().ToUpperInvariant();
            db.Execute(write, "INSERT OR IGNORE INTO tags(name,normalized_name) VALUES($name,$normalized)",
                ("name", name), ("normalized", normalized));
            db.Execute(write, """
                INSERT OR IGNORE INTO book_tags(book_id,tag_id) SELECT $id,id FROM tags WHERE normalized_name=$name
                """, ("id", id), ("name", normalized));
        }
        write.Commit();
    }

    public void Archive(string id, bool archive) => SetArchived([id], archive);

    public void SetArchived(IEnumerable<string> ids, bool archive, CancellationToken token = default)
    {
        using var db = database.Open();
        using var write = db.BeginTransaction();
        foreach (string id in ids)
        {
            token.ThrowIfCancellationRequested();
            db.Execute(write, "UPDATE books SET archived=$archive,updated_utc=$now WHERE id=$id",
                ("archive", archive), ("now", Now()), ("id", id));
        }
        write.Commit();
    }

    public Task SetProfileAsync(string id, LibraryProfile? profile, CancellationToken token = default) =>
        UpdateProfileAsync(id, _ => profile, false, token);

    public Task SetCoverAsync(string id, CoverOptions? cover, CancellationToken token = default) =>
        UpdateProfileAsync(id, current =>
        {
            if (cover is null && (current is null || current.UseDefaultOptions && current.ChapterEdits is null))
                return null;
            var profile = current ?? new LibraryProfile(new(), UseDefaultOptions: true);
            return profile with { CoverPath = cover?.Path, CoverSha256 = null, IncludeCoverPage = cover?.IncludePage ?? true };
        }, true, token);

    public byte[]? ReadCover(string id, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var book = GetBook(id);
        if (book.Override?.CoverPath is { } cover)
            return EpubMetadataReader.ReadCoverFile(ManagedPath(cover));
        return ReadEmbeddedCover(book, token);
    }

    public byte[]? ReadEmbeddedCover(BookDetails book, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (book.Editions.FirstOrDefault(e => e.Availability == Availability.Available) is not { } edition)
            return null;
        using var input = LibraryFiles.Open(Resolve(edition));
        return EpubMetadataReader.ReadCover(input, token);
    }

    private async Task UpdateProfileAsync(string id, Func<LibraryProfile?, LibraryProfile?> change, bool validateCover,
        CancellationToken token)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        string? stage = null;
        try
        {
            using var db = database.Open();
            var previous = GetBook(id).Override;
            var profile = change(previous);
            if (profile?.CoverPath is { } cover)
            {
                if (!Path.IsPathFullyQualified(cover))
                    cover = ManagedPath(cover);
                string extension = Path.GetExtension(cover).ToLowerInvariant();
                if (extension is not (".jpg" or ".jpeg" or ".png"))
                    throw new ArgumentException("PNG 또는 JPEG 표지를 선택하세요.");
                if (new FileInfo(cover).Length > 16 * 1024 * 1024)
                    throw new InvalidDataException("표지는 16 MiB 이하여야 합니다.");
                stage = ManagedPath(Stage(Id()));
                string temporary = Path.Combine(stage, "cover" + extension);
                var digest = await LibraryFiles.FingerprintAsync(cover, token, temporary).ConfigureAwait(false);
                if (validateCover)
                    EpubMetadataReader.ReadCoverFile(temporary);
                string relative = previous?.CoverSha256 == digest.Hash && previous.CoverPath is { } saved
                    ? saved : NextBookFile(Root, db, null, id, extension);
                string managed = ManagedPath(relative);
                Directory.CreateDirectory(Path.GetDirectoryName(managed)!);
                if (!File.Exists(managed))
                    File.Move(temporary, managed);
                else if ((await LibraryFiles.FingerprintAsync(managed, token).ConfigureAwait(false)).Hash != digest.Hash)
                    throw new InvalidDataException("관리 표지 파일의 내용이 달라졌습니다.");
                profile = profile with { CoverPath = relative, CoverSha256 = digest.Hash };
            }
            db.Execute(null, "UPDATE books SET override_json=$json,updated_utc=$now WHERE id=$id",
                ("json", profile is null ? null : JsonSerializer.Serialize(profile)), ("now", Now()), ("id", id));
        }
        finally
        {
            if (stage is not null)
                LibraryFiles.CleanDirectory(stage);
            operations.Release();
        }
    }

    internal static LibraryProfile? ReadProfile(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<LibraryProfile>(json);

    private static BookMetadata ReadMetadata(SqliteDataReader r, int i) => new(r.GetString(i),
        r.GetString(i + 1), r.GetString(i + 4), r.GetString(i + 2), ParseVolume(r.Text(i + 3)));
    private static decimal? ParseVolume(string? value) =>
        decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal volume) ? volume : null;

    public BookPage Search(LibraryProfile defaults, string search = "", BookFilter filter = BookFilter.All,
        string? tag = null, string? author = null, string? series = null, BookSort sort = BookSort.Title,
        bool descending = false, int offset = 0, int? limit = 100)
    {
        using var db = SearchConnection(defaults);
        string where = FilterSql(filter);
        string column = sort switch
        {
            BookSort.Author => "author", BookSort.Series => "series", BookSort.Format => "has_txt + 2*has_epub",
            BookSort.Status => "status", BookSort.Converted => "converted", BookSort.Added => "created_utc",
            BookSort.Size => "source_bytes + epub_bytes", _ => "title"
        };
        string direction = descending ? "DESC" : "ASC";
        const string filters = """
            AND ($author IS NULL OR author=$author) AND ($series IS NULL OR series=$series)
            AND ($tag IS NULL OR EXISTS(
                SELECT 1 FROM book_tags bt JOIN tags t ON t.id=bt.tag_id
                WHERE bt.book_id=catalog.id AND t.normalized_name=$tag))
            AND ($search='%%' OR title LIKE $search ESCAPE '!' OR author LIKE $search ESCAPE '!'
                OR series LIKE $search ESCAPE '!' OR file_stem LIKE $search ESCAPE '!'
                OR EXISTS(SELECT 1 FROM source_locations sl WHERE sl.source_id=catalog.current_source_id
                    AND sl.path LIKE $search ESCAPE '!')
                OR EXISTS(SELECT 1 FROM editions e WHERE e.book_id=catalog.id AND e.original_name LIKE $search ESCAPE '!')
                OR EXISTS(SELECT 1 FROM book_tags bt JOIN tags t ON t.id=bt.tag_id
                    WHERE bt.book_id=catalog.id AND t.name LIKE $search ESCAPE '!'))
            """;
        (string Name, object? Value)[] args =
        [
            ("author", author), ("series", series), ("tag", tag?.Normalize().ToUpperInvariant()),
            ("search", "%" + search.Trim().Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%"),
            ("offset", Math.Max(0, offset)), ("limit", limit is { } size ? Math.Clamp(size, 1, 500) : -1)
        ];
        string conditions = $" WHERE ({where}) {filters}";
        using var read = db.BeginTransaction(deferred: true);
        var items = db.Read(read, Catalog + """
             SELECT id,title,author,series,volume,has_txt,has_epub,status,converted,created_utc,source_bytes,epub_bytes,
                    recent_failure,accepted_existing FROM catalog
            """ + conditions + $" ORDER BY {column} {direction}, id LIMIT $limit OFFSET $offset",
            r => new BookRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), ParseVolume(r.Text(4)),
                r.GetBoolean(5), r.GetBoolean(6), (BookStatus)r.GetInt32(7), r.Text(8), r.GetString(9), r.GetInt64(10),
                r.GetInt64(11), r.GetBoolean(12), r.GetBoolean(13)), args);
        var count = limit is null && offset <= 0 ? items.Count :
            Convert.ToInt32(db.Scalar(read, Catalog + " SELECT count(*) FROM catalog" + conditions, args));
        return new(count, items);
    }

    public LibraryFacets Facets(LibraryProfile defaults)
    {
        using var db = SearchConnection(defaults);
        var filters = Enum.GetValues<BookFilter>();
        string fields = string.Join(", ", filters.Select(filter => $"count(*) FILTER (WHERE {FilterSql(filter)})"));
        var counts = db.Read(null, Catalog + " SELECT " + fields + " FROM catalog",
            r => filters.Select((key, index) => (key, Count: r.GetInt32(index))).ToDictionary(v => v.key, v => v.Count)).Single();
        var tags = db.Read(null, """
            SELECT name FROM tags t WHERE EXISTS(SELECT 1 FROM book_tags bt JOIN books b ON b.id=bt.book_id
            WHERE bt.tag_id=t.id AND b.archived=0) ORDER BY name
            """, r => r.GetString(0));
        var authors = db.Read(null, "SELECT DISTINCT author FROM books WHERE archived=0 AND author<>'' ORDER BY author",
            r => r.GetString(0));
        var series = db.Read(null, "SELECT DISTINCT series FROM books WHERE archived=0 AND series<>'' ORDER BY series",
            r => r.GetString(0));
        return new(counts, tags, authors, series);
    }

    private SqliteConnection SearchConnection(LibraryProfile defaults)
    {
        var db = database.Open();
        var css = EpubConverter.GetEffectiveStylesheet(defaults.Options);
        var overrides = new Dictionary<string, (LibraryProfile Profile, string Css)>(StringComparer.Ordinal);
        db.CreateFunction<string, string, string, string, string?, string, string?, string>(
            "wanted_key", (hash, title, author, series, volume, language, profileJson) =>
            {
                var effective = (Profile: defaults, Css: css);
                if (profileJson is not null && !overrides.TryGetValue(profileJson, out effective))
                {
                    var profile = ReadProfile(profileJson)!.Effective(defaults);
                    effective = (profile, EpubConverter.GetEffectiveStylesheet(profile.Options));
                    if (overrides.Count < 128)
                        overrides.Add(profileJson, effective);
                }
                return ConversionFingerprint.Create(hash, effective.Profile,
                    new(title, author, language, series, ParseVolume(volume)), effective.Css).Key;
            }, isDeterministic: true);
        return db;
    }

    private static string FilterSql(BookFilter filter) => filter == BookFilter.Archived ? "archived=1" :
        "archived=0" + (filter switch
        {
            BookFilter.Complete => " AND status=1",
            BookFilter.Unconverted => " AND has_txt=1 AND accepted_existing=0 AND status IN (0,6,7,9,10,11)",
            BookFilter.Stale => " AND status IN (2,3)",
            BookFilter.Errors => " AND (status IN (4,5,9,10) OR recent_failure=1)",
            BookFilter.EpubMissing => " AND status=4",
            BookFilter.SourceMissing => " AND status=5",
            BookFilter.Review => " AND status=7",
            BookFilter.EpubOnly => " AND has_txt=0 AND has_epub=1",
            _ => ""
        });

    private const string Catalog = """
        WITH facts AS (
            SELECT b.*,s.source_sha256,coalesce(s.byte_length,0) AS source_bytes,
                s.id IS NOT NULL AS has_txt,
                EXISTS(SELECT 1 FROM source_locations l WHERE l.source_id=s.id AND l.availability=0) AS source_ok,
                EXISTS(SELECT 1 FROM source_locations l WHERE l.source_id=s.id AND l.availability=3) AS source_changed,
                e.id IS NOT NULL AS has_epub,e.availability AS epub_availability,coalesce(e.byte_length,0) AS epub_bytes,
                e.provenance AS preferred_provenance,
                old.id AS generated_id, old.source_id AS generated_source,old.created_utc AS converted,
                j.state AS last_job,
                EXISTS(SELECT 1 FROM conversion_jobs a WHERE a.book_id=b.id
                    AND a.state IN ('running','queued','commit_pending')) AS working
            FROM books b
            LEFT JOIN sources s ON s.id=b.current_source_id
            LEFT JOIN editions e ON e.id=coalesce(b.preferred_edition_id,
                (SELECT id FROM editions p WHERE p.book_id=b.id ORDER BY p.created_utc DESC LIMIT 1))
            LEFT JOIN editions old ON old.id=(SELECT id FROM editions g WHERE g.book_id=b.id AND g.provenance='generated'
                ORDER BY g.created_utc DESC LIMIT 1)
            LEFT JOIN conversion_jobs j ON j.id=(SELECT id FROM conversion_jobs h WHERE h.book_id=b.id
                ORDER BY h.started_utc DESC LIMIT 1)
        ), catalog AS (
            SELECT f.*,coalesce(last_job IN ('failed','cancelled','interrupted'),0) AS recent_failure,
                CASE
                    WHEN working THEN 8
                    WHEN has_txt AND NOT source_ok AND source_changed THEN 2
                    WHEN has_txt AND NOT source_ok THEN 5
                    WHEN generated_id IS NOT NULL AND has_txt AND EXISTS(SELECT 1 FROM editions m
                        WHERE m.book_id=f.id AND m.provenance='generated' AND m.availability=0
                        AND m.validation_status='valid' AND m.conversion_key=wanted_key(source_sha256,
                            title,author,series,volume,language,override_json)) THEN 1
                    WHEN has_epub AND epub_availability<>0 THEN 4
                    WHEN generated_id IS NOT NULL AND has_txt AND generated_source<>current_source_id THEN 2
                    WHEN generated_id IS NOT NULL AND has_txt THEN 3
                    WHEN has_txt AND last_job IN ('failed','interrupted') THEN 9
                    WHEN has_txt AND last_job='cancelled' THEN 10
                    WHEN preferred_provenance='manual_link' THEN 11
                    WHEN has_txt AND NOT accepted_existing AND EXISTS(SELECT 1 FROM books other
                        WHERE other.archived=0 AND other.id<>f.id AND other.current_source_id IS NULL
                        AND (other.title=f.title OR other.file_stem=f.file_stem)
                        AND other.preferred_edition_id IS NOT NULL) THEN 7
                    WHEN has_epub THEN 6
                    ELSE 0
                END AS status
            FROM facts f
        )
        """;
}

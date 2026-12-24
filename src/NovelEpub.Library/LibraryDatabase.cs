using Microsoft.Data.Sqlite;

namespace NovelEpub.Library;

internal sealed class LibraryDatabase
{
    private const int CurrentVersion = 6;
    private readonly string connectionString;

    internal LibraryDatabase(string path)
    {
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path, ForeignKeys = true, Pooling = false, DefaultTimeout = 5
        }.ToString();
        using var db = Open();
        int version = Convert.ToInt32(db.Scalar(null, "PRAGMA user_version"));
        if (version > CurrentVersion || version < 0)
            throw new InvalidDataException("이 라이브러리 DB를 열려면 더 최신 버전의 NovelEPUB이 필요합니다.");
        if (version < CurrentVersion)
        {
            if (version == 0 && Convert.ToInt32(db.Scalar(null, "SELECT count(*) FROM sqlite_schema WHERE type='table'")) != 0)
                throw new InvalidDataException("라이브러리 DB 스키마를 확인할 수 없습니다.");
            if (version > 0)
                Backup(path + $".v{version}.{Guid.NewGuid():N}.bak");
            using var transaction = db.BeginTransaction();
            if (version == 0)
                db.Execute(transaction, Schema);
            if (version < 2)
                db.Execute(transaction, OriginSchema);
            if (version < 3)
                db.Execute(transaction, FolderSchema);
            if (version < 4)
                db.Execute(transaction, DeletionSchema);
            db.Execute(transaction, """
                CREATE TABLE IF NOT EXISTS epub_integrity (
                    edition_id TEXT PRIMARY KEY REFERENCES editions(id) ON DELETE CASCADE,
                    file_sha256 TEXT NOT NULL, content_sha256 TEXT NOT NULL, bookmark_sha256 TEXT);
                CREATE INDEX IF NOT EXISTS epub_file_hash ON epub_integrity(file_sha256);
                CREATE TABLE IF NOT EXISTS reading_positions (
                    book_id TEXT NOT NULL REFERENCES books(id) ON DELETE CASCADE,
                    format TEXT NOT NULL, file_sha256 TEXT NOT NULL, locator_json TEXT NOT NULL,
                    updated_utc TEXT NOT NULL, PRIMARY KEY(book_id,format,file_sha256));
                CREATE TABLE IF NOT EXISTS reader_book_settings (
                    book_id TEXT PRIMARY KEY REFERENCES books(id) ON DELETE CASCADE, overrides_json TEXT NOT NULL);
                """);
            db.Execute(transaction, $"PRAGMA user_version={CurrentVersion}");
            transaction.Commit();
        }
        db.Execute(null, "PRAGMA journal_mode=WAL");
        db.Scalar(null, "SELECT id FROM books LIMIT 1");
    }

    internal SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            db.Execute(null, "PRAGMA busy_timeout=5000");
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    internal void Backup(string newPath)
    {
        using var source = Open();
        Backup(source, newPath);
    }

    internal static void Backup(SqliteConnection source, string newPath)
    {
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = newPath, Pooling = false
        }.ToString());
        target.Open();
        source.BackupDatabase(target);
        target.Execute(null, "PRAGMA journal_mode=DELETE");
        if (!string.Equals(target.Scalar(null, "PRAGMA integrity_check") as string, "ok", StringComparison.Ordinal))
            throw new InvalidDataException("SQLite 백업의 무결성을 확인할 수 없습니다.");
    }

    private const string Schema = """
        CREATE TABLE books (
            id TEXT PRIMARY KEY, title TEXT COLLATE NOCASE NOT NULL, author TEXT COLLATE NOCASE NOT NULL,
            series TEXT COLLATE NOCASE NOT NULL, volume TEXT, language TEXT NOT NULL, description TEXT NOT NULL DEFAULT '',
            file_stem TEXT COLLATE NOCASE NOT NULL, created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL,
            current_source_id TEXT, preferred_edition_id TEXT, override_json TEXT,
            archived INTEGER NOT NULL DEFAULT 0, accepted_existing INTEGER NOT NULL DEFAULT 0,
            FOREIGN KEY (id,current_source_id) REFERENCES sources(book_id,id),
            FOREIGN KEY (id,preferred_edition_id) REFERENCES editions(book_id,id)
        );
        CREATE TABLE sources (
            id TEXT PRIMARY KEY, book_id TEXT NOT NULL REFERENCES books(id), source_sha256 TEXT NOT NULL UNIQUE,
            byte_length INTEGER NOT NULL, detected_encoding TEXT, created_utc TEXT NOT NULL,
            predecessor_id TEXT, UNIQUE(book_id,id),
            FOREIGN KEY (book_id,predecessor_id) REFERENCES sources(book_id,id)
        );
        CREATE TABLE source_locations (
            id TEXT PRIMARY KEY, source_id TEXT NOT NULL REFERENCES sources(id), storage_kind INTEGER NOT NULL,
            path TEXT NOT NULL, path_key TEXT NOT NULL, byte_length INTEGER NOT NULL, last_write_ticks INTEGER NOT NULL,
            last_verified_utc TEXT NOT NULL, availability INTEGER NOT NULL DEFAULT 0, UNIQUE(source_id,path_key)
        );
        CREATE TABLE editions (
            id TEXT PRIMARY KEY, book_id TEXT NOT NULL REFERENCES books(id), source_id TEXT,
            provenance TEXT NOT NULL CHECK(provenance IN ('generated','imported','manual_link')),
            conversion_key TEXT, settings_hash TEXT, options_json TEXT, engine_compat_version INTEGER,
            output_sha256 TEXT NOT NULL, path TEXT NOT NULL UNIQUE, byte_length INTEGER NOT NULL, last_write_ticks INTEGER NOT NULL,
            created_utc TEXT NOT NULL, availability INTEGER NOT NULL DEFAULT 0, validation_status TEXT NOT NULL DEFAULT 'valid',
            encoding TEXT, preset TEXT, warnings TEXT, original_name TEXT, identifier TEXT,
            UNIQUE(book_id,id), FOREIGN KEY (book_id,source_id) REFERENCES sources(book_id,id)
        );
        CREATE TABLE conversion_jobs (
            id TEXT PRIMARY KEY, book_id TEXT NOT NULL, source_id TEXT NOT NULL, conversion_key TEXT NOT NULL,
            settings_hash TEXT NOT NULL, requested_options_json TEXT NOT NULL, engine_compat_version INTEGER NOT NULL,
            state TEXT NOT NULL, started_utc TEXT NOT NULL, finished_utc TEXT, edition_id TEXT,
            error_code TEXT, error_message TEXT, staging_path TEXT, final_path TEXT NOT NULL, expected_output_sha256 TEXT,
            encoding TEXT, preset TEXT, warnings TEXT,
            FOREIGN KEY (book_id,source_id) REFERENCES sources(book_id,id),
            FOREIGN KEY (book_id,edition_id) REFERENCES editions(book_id,id)
        );
        CREATE TABLE tags (id INTEGER PRIMARY KEY, name TEXT NOT NULL, normalized_name TEXT NOT NULL UNIQUE);
        CREATE TABLE book_tags (
            book_id TEXT NOT NULL REFERENCES books(id), tag_id INTEGER NOT NULL REFERENCES tags(id),
            PRIMARY KEY(book_id,tag_id)
        );
        CREATE INDEX source_locations_path ON source_locations(path_key);
        CREATE INDEX editions_book_key ON editions(book_id,conversion_key);
        CREATE INDEX editions_sha ON editions(output_sha256);
        CREATE INDEX jobs_book_started ON conversion_jobs(book_id,started_utc DESC);
        CREATE UNIQUE INDEX active_conversion ON conversion_jobs(book_id,conversion_key)
            WHERE state IN ('queued','running','commit_pending');
        CREATE INDEX books_title ON books(title);
        CREATE INDEX books_author ON books(author);
        CREATE INDEX books_series ON books(series);
        CREATE INDEX book_tags_tag ON book_tags(tag_id,book_id);
        """;

    private const string OriginSchema = """
        CREATE TABLE edition_origins (
            edition_id TEXT NOT NULL REFERENCES editions(id), path_key TEXT NOT NULL,
            PRIMARY KEY(edition_id,path_key)
        );
        CREATE INDEX edition_origins_path ON edition_origins(path_key);
        CREATE INDEX books_filename ON books(file_stem);
        """;

    private const string FolderSchema = """
        CREATE TABLE book_folders (
            book_id TEXT PRIMARY KEY REFERENCES books(id) ON DELETE CASCADE,
            name TEXT NOT NULL, name_key TEXT NOT NULL UNIQUE
        );
        CREATE TABLE layout_pending (
            book_id TEXT PRIMARY KEY REFERENCES books(id) ON DELETE CASCADE, old_path TEXT, new_path TEXT
        );
        INSERT INTO layout_pending(book_id)
            SELECT book_id FROM editions
            UNION SELECT s.book_id FROM sources s JOIN source_locations l ON l.source_id=s.id WHERE l.storage_kind=1
            UNION SELECT id FROM books WHERE override_json IS NOT NULL;
        """;

    // The FK becomes NULL in the same commit that removes the book. Until then, restore the staged file.
    private const string DeletionSchema = """
        CREATE TABLE pending_deletions (
            id TEXT PRIMARY KEY, book_id TEXT REFERENCES books(id) ON DELETE SET NULL,
            path TEXT NOT NULL, sha256 TEXT NOT NULL
        );
        CREATE INDEX pending_deletions_book ON pending_deletions(book_id);
        """;
}

internal static class Sql
{
    internal static SqliteCommand Command(this SqliteConnection connection, SqliteTransaction? transaction,
        string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue("$" + name, value ?? DBNull.Value);
        return command;
    }

    internal static int Execute(this SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = connection.Command(transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    internal static object? Scalar(this SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = connection.Command(transaction, sql, parameters);
        return command.ExecuteScalar();
    }

    internal static List<T> Read<T>(this SqliteConnection connection, SqliteTransaction? transaction, string sql,
        Func<SqliteDataReader, T> read, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.Command(transaction, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(read(reader));
        return rows;
    }

    internal static string? Text(this SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);
}

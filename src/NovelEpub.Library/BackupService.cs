using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    private sealed record BackupEntry(string Path, string Sha256, long Bytes);
    private sealed record BackupManifest(int Version, bool IncludesReferences, IReadOnlyList<BackupEntry> Files);
    private sealed record ManagedAsset(string Path, string Hash);

    public async Task<string> BackupAsync(string destination, string settingsPath, bool includeFiles, bool includeReferences,
        CancellationToken token = default)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        string? staging = null;
        try
        {
            string parent = Path.GetFullPath(destination);
            if (Inside(Root, parent) || HasReparsePoint(parent))
                throw new IOException("라이브러리 밖에 있는 일반 폴더를 백업 위치로 선택하세요.");
            Directory.CreateDirectory(parent);
            string name = $"NovelEPUB-{DateTime.Now:yyyyMMdd-HHmmss}-{Id()[..8]}";
            if (!includeFiles)
            {
                string output = Path.Combine(parent, name + ".db");
                string temporary = Path.Combine(parent, name + ".tmp");
                try
                {
                    token.ThrowIfCancellationRequested();
                    database.Backup(temporary);
                    File.Move(temporary, output);
                    return output;
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
            using var db = database.Open();
            RequireFinishedDeletions(db);
            if (db.Scalar(null, "SELECT 1 FROM conversion_jobs WHERE state='commit_pending' LIMIT 1") is not null)
                throw new InvalidOperationException("등록 복구가 끝난 후 전체 백업을 실행하세요.");

            staging = Path.Combine(parent, "." + name + ".staging");
            Directory.CreateDirectory(Path.Combine(staging, "Library"));
            string relativeDb = Path.Combine("Library", DatabaseFileName);
            string backupFile = Path.Combine(staging, relativeDb);
            var entries = new List<BackupEntry>();
            foreach (var asset in ManagedAssets(db))
            {
                string relative = Path.Combine("Library", asset.Path);
                var (hash, matches) = await CheckManagedAsync(db, asset.Path, ManagedPath(asset.Path), asset.Hash,
                    token, ManagedPath(staging, relative)).ConfigureAwait(false);
                if (!matches)
                    throw new InvalidDataException($"백업의 관리 파일 해시가 다릅니다. ({asset.Path})");
                entries.Add(new(relative, hash.Hash, hash.Length));
            }
            database.Backup(backupFile);
            if (includeReferences)
                await AddReferenceFilesAsync(db, backupFile, staging, entries, token).ConfigureAwait(false);
            if (File.Exists(settingsPath))
            {
                var settings = await LibraryFiles.FingerprintAsync(settingsPath, token, Path.Combine(staging, "settings.json"))
                    .ConfigureAwait(false);
                entries.Add(new("settings.json", settings.Hash, settings.Length));
            }
            var snapshot = await LibraryFiles.FingerprintAsync(backupFile, token).ConfigureAwait(false);
            entries.Add(new(relativeDb, snapshot.Hash, snapshot.Length));
            await File.WriteAllTextAsync(Path.Combine(staging, "manifest.json"),
                JsonSerializer.Serialize(new BackupManifest(2, includeReferences, entries)), token).ConfigureAwait(false);
            string target = Path.Combine(parent, name);
            Directory.Move(staging, target);
            staging = null;
            return target;
        }
        finally
        {
            if (staging is not null)
                LibraryFiles.CleanDirectory(staging);
            operations.Release();
        }
    }

    public static async Task<string> RestoreBackupAsync(string backup, string destination, CancellationToken token = default)
    {
        string input = Path.GetFullPath(backup);
        string parent = Path.GetFullPath(destination);
        if (Inside(input, parent) || HasReparsePoint(parent) || HasReparsePoint(input))
            throw new IOException("백업과 다른 일반 폴더를 복원 위치로 선택하세요.");
        string manifestPath = ManagedPath(input, "manifest.json");
        if (new FileInfo(manifestPath).Length > 64L * 1024 * 1024)
            throw new InvalidDataException("백업 매니페스트의 크기가 올바르지 않습니다.");
        BackupManifest manifest;
        try
        {
            string json = await File.ReadAllTextAsync(manifestPath, token).ConfigureAwait(false);
            manifest = JsonSerializer.Deserialize<BackupManifest>(json)
                ?? throw new InvalidDataException("백업 매니페스트를 읽을 수 없습니다.");
        }
        catch (JsonException ex) { throw new InvalidDataException("백업 매니페스트 JSON이 유효하지 않습니다.", ex); }
        if (manifest.Version is not (1 or 2) || manifest.Files is null)
            throw new InvalidDataException("지원하는 전체 백업 형식이 아닙니다.");
        string name = $"NovelEPUB-Restored-{DateTime.Now:yyyyMMdd-HHmmss}-{Id()[..8]}";
        string staging = Path.Combine(parent, "." + name + ".staging");
        Directory.CreateDirectory(Path.Combine(staging, "Library"));
        try
        {
            var seen = new Dictionary<string, string>(StringComparer.Ordinal);
            string libraryDb = Path.Combine("Library", DatabaseFileName);
            string relativeDb = manifest.Version == 1 ? DatabaseFileName : libraryDb;
            foreach (var file in manifest.Files)
            {
                token.ThrowIfCancellationRequested();
                if (file is null || file.Path is null || file.Sha256 is not { Length: 64 } || file.Bytes < 0)
                    throw new InvalidDataException("백업 매니페스트의 파일 기록이 올바르지 않습니다.");
                string source = ManagedPath(input, file.Path);
                string relative = Path.GetRelativePath(input, source);
                if ((relative != relativeDb && relative != "settings.json" &&
                    !relative.StartsWith("Library" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) ||
                    (manifest.Version == 1 && PathKey(relative) == PathKey(libraryDb)) ||
                    !seen.TryAdd(PathKey(relative), file.Sha256))
                    throw new InvalidDataException("백업 매니페스트에 중복되거나 지원하지 않는 경로가 있습니다.");
                var hash = await LibraryFiles.FingerprintAsync(source, token, ManagedPath(staging, relative)).ConfigureAwait(false);
                if (hash.Hash != file.Sha256 || hash.Length != file.Bytes)
                    throw new InvalidDataException($"백업 해시가 일치하지 않습니다. ({file.Path})");
            }
            if (!seen.ContainsKey(PathKey(relativeDb)))
                throw new InvalidDataException("백업에 SQLite DB가 없습니다.");
            string dbPath = Path.Combine(staging, relativeDb);
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = dbPath, Pooling = false, Mode = SqliteOpenMode.ReadOnly
            }.ToString()))
            {
                db.Open();
                if (!string.Equals(db.Scalar(null, "PRAGMA integrity_check") as string, "ok", StringComparison.Ordinal) ||
                    db.Scalar(null, "PRAGMA foreign_key_check") is not null)
                    throw new InvalidDataException("백업 SQLite DB의 무결성 검사에 실패했습니다.");
                foreach (var asset in ManagedAssets(db))
                {
                    string relative = Path.GetRelativePath(staging, ManagedPath(Path.Combine(staging, "Library"), asset.Path));
                    if (!seen.TryGetValue(PathKey(relative), out string? hash) || hash != asset.Hash)
                        throw new InvalidDataException($"관리 파일이나 해시가 백업 DB와 다릅니다. ({asset.Path})");
                }
            }
            if (manifest.Version == 1)
                File.Move(dbPath, Path.Combine(staging, libraryDb));
            string restored = Path.Combine(parent, name);
            Directory.Move(staging, restored);
            return restored;
        }
        finally { LibraryFiles.CleanDirectory(staging); }
    }

    private static IEnumerable<ManagedAsset> ManagedAssets(SqliteConnection db)
    {
        // Restoring a v5 or earlier snapshot must also work before its schema is upgraded.
        bool tracked = db.Scalar(null, "SELECT 1 FROM sqlite_schema WHERE name='epub_integrity' AND type='table'") != null;
        string editionHashes = tracked
            ? "SELECT path,coalesce(v.file_sha256,output_sha256) FROM editions LEFT JOIN epub_integrity v ON v.edition_id=id"
            : "SELECT path,output_sha256 FROM editions";
        var files = db.Read(null, editionHashes + """
             WHERE availability<>$removed
            UNION ALL SELECT l.path,s.source_sha256 FROM source_locations l JOIN sources s ON s.id=l.source_id
                WHERE l.storage_kind=$managed
            """, r => new ManagedAsset(r.GetString(0), r.GetString(1)), ("removed", (int)Availability.Removed),
            ("managed", (int)SourceStorage.ManagedCopy));
        var profiles = db.Read(null, "SELECT DISTINCT override_json FROM books WHERE override_json IS NOT NULL",
            r => ReadProfile(r.GetString(0)));
        foreach (var profile in profiles)
            if (profile?.CoverPath is { } path && profile.CoverSha256 is { } hash)
                files.Add(new(path, hash));
        return files.DistinctBy(asset => PathKey(asset.Path));
    }

    private static async Task AddReferenceFilesAsync(SqliteConnection source, string backupPath, string staging,
        List<BackupEntry> entries, CancellationToken token)
    {
        var refs = source.Read(null, """
            SELECT s.book_id,s.id,s.source_sha256,l.path FROM sources s JOIN source_locations l ON l.source_id=s.id
            WHERE l.storage_kind=$reference AND NOT EXISTS(SELECT 1 FROM source_locations m
                WHERE m.source_id=s.id AND m.storage_kind=$managed)
            ORDER BY s.id,l.availability,l.last_verified_utc DESC
            """, r => (Book: r.GetString(0), Source: r.GetString(1), Hash: r.GetString(2), Path: r.GetString(3)),
            ("reference", (int)SourceStorage.Reference), ("managed", (int)SourceStorage.ManagedCopy));
        using var copy = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = backupPath, ForeignKeys = true, Pooling = false }.ToString());
        copy.Open();
        foreach (var group in refs.GroupBy(item => item.Source))
        {
            bool found = false;
            foreach (var item in group)
            {
                token.ThrowIfCancellationRequested();
                string relative = NextBookFile(Path.Combine(staging, "Library"), copy, null, item.Book, ".txt");
                string backupRelative = Path.Combine("Library", relative);
                string output = ManagedPath(staging, backupRelative);
                Fingerprint hash;
                try { hash = await LibraryFiles.FingerprintAsync(item.Path, token, output).ConfigureAwait(false); }
                catch (Exception ex) when (LibraryFiles.IsFileError(ex))
                {
                    File.Delete(output);
                    continue;
                }
                if (hash.Hash != item.Hash)
                {
                    File.Delete(output);
                    continue;
                }
                var stamp = LibraryFiles.Stamp(output);
                WriteLocation(copy, null, item.Source, relative, SourceStorage.ManagedCopy,
                    new(hash.Hash, stamp.Length, stamp.Ticks));
                entries.Add(new(backupRelative, hash.Hash, hash.Length));
                found = true;
                break;
            }
            if (!found)
                throw new IOException($"백업할 외부 TXT 원본을 확인할 수 없습니다. ({group.First().Path})");
        }
    }
}

using Microsoft.Data.Sqlite;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    private sealed record FileCheck(Availability Status, long Ticks, bool Verified,
        long? Bytes = null, EpubIntegrity? Integrity = null);

    private Task<FileCheck>? networkProbe;

    public async Task ReconcileAsync(bool verifyBytes = false, string? bookId = null, CancellationToken token = default)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var db = database.Open();
            var drives = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            // Read only file records, then release the read statements before probing the filesystem.
            var locations = db.Read(null, """
                SELECT l.id,l.path,l.storage_kind,l.availability,l.byte_length,l.last_write_ticks,s.source_sha256
                FROM source_locations l JOIN sources s ON s.id=l.source_id JOIN books b ON b.current_source_id=s.id
                WHERE ($book IS NULL AND b.archived=0) OR b.id=$book
                """, r => (Id: r.GetString(0), Path: r.GetString(1), Managed: r.GetInt32(2) == (int)SourceStorage.ManagedCopy,
                    Status: (Availability)r.GetInt32(3), Length: r.GetInt64(4), Ticks: r.GetInt64(5), Hash: r.GetString(6)),
                ("book", bookId));
            foreach (var item in locations)
            {
                token.ThrowIfCancellationRequested();
                var check = await ProbeAsync(item.Path, item.Managed, item.Status, item.Hash, item.Length,
                    item.Ticks, verifyBytes, false, null, drives, token).ConfigureAwait(false);
                if (check.Status != item.Status || check.Verified)
                    db.Execute(null, """
                        UPDATE source_locations SET availability=$status,last_write_ticks=$ticks,
                            last_verified_utc=coalesce($verified,last_verified_utc) WHERE id=$id
                        """, ("status", (int)check.Status), ("ticks", check.Ticks),
                        ("verified", check.Verified ? Now() : null), ("id", item.Id));
            }

            var editions = db.Read(null, """
                SELECT e.id,e.path,e.availability,e.byte_length,e.last_write_ticks,e.output_sha256,
                       v.file_sha256,v.content_sha256,v.bookmark_sha256
                FROM editions e JOIN books b ON b.id=e.book_id LEFT JOIN epub_integrity v ON v.edition_id=e.id
                WHERE (($book IS NULL AND b.archived=0) OR b.id=$book) AND e.availability<>$removed
                """, r => (Id: r.GetString(0), Path: r.GetString(1), Status: (Availability)r.GetInt32(2),
                    Length: r.GetInt64(3), Ticks: r.GetInt64(4), Hash: r.GetString(5),
                    Integrity: EpubIntegrity.FromRow(r, 6)), ("book", bookId),
                ("removed", (int)Availability.Removed));
            foreach (var item in editions)
            {
                token.ThrowIfCancellationRequested();
                var check = await ProbeAsync(item.Path, true, item.Status, item.Hash, item.Length, item.Ticks,
                    verifyBytes || item.Integrity == null && item.Status == Availability.Damaged,
                    true, item.Integrity, drives, token).ConfigureAwait(false);
                if (check.Status != item.Status || check.Verified)
                    SaveEditionCheck(db, item.Id, check);
            }
        }
        finally { operations.Release(); }
    }

    // A viewer can save a position while the library is open. Check it on the
    // same read handle as the copy/move preflight, keeping byte-exact journals.
    private static async Task<(Fingerprint File, bool Matches)> CheckManagedAsync(SqliteConnection db, string relative,
        string path, string expected, CancellationToken token, string? copy = null)
    {
        await using var input = LibraryFiles.Open(path);
        var actual = await LibraryFiles.FingerprintAsync(input, path, token, copy).ConfigureAwait(false);
        if (actual.Hash == expected) return (actual, true);
        if (!relative.EndsWith(".epub", StringComparison.OrdinalIgnoreCase)) return (actual, false);
        var edition = db.Read(null, """
            SELECT e.id,e.output_sha256,v.file_sha256,v.content_sha256,v.bookmark_sha256
            FROM editions e LEFT JOIN epub_integrity v ON v.edition_id=e.id
            WHERE e.path=$path AND e.availability<>$removed
            """, r => new { Id = r.GetString(0), Hash = r.GetString(1), Integrity = EpubIntegrity.FromRow(r, 2) },
            ("path", relative), ("removed", (int)Availability.Removed)).SingleOrDefault();
        if (edition == null || !EpubIntegrity.Verify(input, edition.Hash, actual.Hash, edition.Integrity, token, out var proof))
            return (actual, false);
        SaveEditionCheck(db, edition.Id, new(Availability.Available, actual.WriteTicks, true, actual.Length, proof));
        return (actual, true);
    }

    private static void SaveEditionCheck(SqliteConnection db, string id, FileCheck check)
    {
        using var tx = db.BeginTransaction();
        if (db.Execute(tx, """
            UPDATE editions SET availability=$status,last_write_ticks=$ticks,byte_length=coalesce($bytes,byte_length)
            WHERE id=$id AND availability<>$removed
            """, ("status", (int)check.Status), ("ticks", check.Ticks), ("bytes", check.Bytes),
            ("id", id), ("removed", (int)Availability.Removed)) != 0)
            check.Integrity?.Store(db, tx, id);
        tx.Commit();
    }

    private async Task<FileCheck> ProbeAsync(string value, bool managed,
        Availability old, string hash, long length, long ticks, bool verify, bool edition, EpubIntegrity? known,
        Dictionary<string, bool> drives, CancellationToken token)
    {
        string path = managed ? Path.Combine(Root, value) : value;
        string? drive = Path.GetPathRoot(path);
        bool remote = false;
        if (OperatingSystem.IsWindows() && !string.IsNullOrEmpty(drive) && !drives.TryGetValue(drive, out remote))
        {
            remote = drive.StartsWith(@"\\", StringComparison.Ordinal) && !drive.StartsWith(@"\\?\", StringComparison.Ordinal)
                || drive.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase);
            if (!remote && drive.Length == 3)
            {
                try { remote = new DriveInfo(drive).DriveType == DriveType.Network; }
                catch (Exception ex) when (LibraryFiles.IsFileError(ex)) { }
            }
            drives[drive] = remote;
        }
        if (!remote)
            return await CheckAsync(value, managed, old, hash, length, ticks, verify, edition, known, token).ConfigureAwait(false);
        // A stalled SMB open can outlive cancellation. Keep at most one outstanding probe per library.
        if (networkProbe is { IsCompleted: false })
            return new(Availability.Inaccessible, ticks, false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var fileToken = timeout.Token;
        networkProbe = Task.Run(() => CheckAsync(value, managed, old, hash, length, ticks, verify, edition, known, fileToken), fileToken);
        try { return await networkProbe.WaitAsync(TimeSpan.FromSeconds(3), token).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            timeout.Cancel();
            return new(Availability.Inaccessible, ticks, false);
        }
    }

    private async Task<FileCheck> CheckAsync(string value, bool managed,
        Availability old, string hash, long length, long ticks, bool verify, bool edition, EpubIntegrity? known, CancellationToken token)
    {
        try
        {
            string path = managed ? ManagedPath(value) : Path.GetFullPath(value);
            var stamp = LibraryFiles.Stamp(path);
            if (!verify && stamp == (length, ticks) && old == Availability.Available)
            {
                using var readable = LibraryFiles.Open(path);
                return new(old, ticks, false);
            }
            if (!verify && old is Availability.Changed or Availability.Damaged && stamp.Ticks == ticks)
                return new(old, ticks, false);
            await using var input = LibraryFiles.Open(path);
            var actual = await LibraryFiles.FingerprintAsync(input, path, token).ConfigureAwait(false);
            if (!edition)
                return new(actual.Hash == hash ? Availability.Available : Availability.Changed, actual.WriteTicks, true);
            return EpubIntegrity.Verify(input, hash, actual.Hash, known, token, out var verified)
                ? new(Availability.Available, actual.WriteTicks, true, actual.Length, verified)
                : new(Availability.Damaged, actual.WriteTicks, true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(Availability.Missing, ticks, false);
        }
        catch (Exception ex) when (LibraryFiles.IsFileError(ex))
        {
            return new(Availability.Inaccessible, ticks, false);
        }
    }
}

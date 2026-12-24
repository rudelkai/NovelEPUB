using Microsoft.Data.Sqlite;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    public static async Task MigrateLegacyAsync(string databasePath, string oldRoot, string newRoot,
        CancellationToken token = default)
    {
        databasePath = Path.GetFullPath(databasePath);
        using var sourceLock = LockDatabase(databasePath);
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        source.Open();
        await CopyCatalogAsync(source, oldRoot, newRoot, token).ConfigureAwait(false);
    }

    public async Task CopyToAsync(string newRoot, CancellationToken token = default)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var source = database.Open();
            await CopyCatalogAsync(source, Root, newRoot, token).ConfigureAwait(false);
        }
        finally { operations.Release(); }
    }

    private static async Task CopyCatalogAsync(SqliteConnection source, string oldRoot, string newRoot, CancellationToken token)
    {
        RequireFinishedDeletions(source);
        string origin = Path.TrimEndingDirectorySeparator(Path.GetFullPath(oldRoot));
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(newRoot));
        bool sameFolder = PathKey(origin) == PathKey(target);
        if (HasReparsePoint(target) || !sameFolder && (Inside(origin, target) || Inside(target, origin)))
            throw new IOException("기존 라이브러리와 겹치거나 링크로 연결된 폴더는 사용할 수 없습니다.");
        Directory.CreateDirectory(target);
        string destination = Path.Combine(target, DatabaseFileName);
        using var targetLock = LockDatabase(destination);
        if (File.Exists(destination))
            throw new IOException("선택한 폴더에 이미 라이브러리 DB가 있습니다.");

        string snapshot = Path.Combine(target, $".library-{Id()}.tmp");
        try
        {
            if (!sameFolder)
            {
                var paths = ManagedAssets(source).Select(asset => asset.Path).Concat(source.Read(null, """
                    SELECT staging_path FROM conversion_jobs WHERE state='commit_pending' AND staging_path IS NOT NULL
                    UNION ALL SELECT final_path FROM conversion_jobs WHERE state='commit_pending'
                    """, r => r.GetString(0)));
                if (source.Scalar(null, "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='layout_pending'") is not null)
                    paths = paths.Concat(source.Read(null, "SELECT new_path FROM layout_pending WHERE new_path IS NOT NULL",
                        r => r.GetString(0)));
                foreach (string relative in paths.DistinctBy(PathKey))
                {
                    token.ThrowIfCancellationRequested();
                    string from = ManagedPath(origin, relative);
                    string to = ManagedPath(target, relative);
                    await CopyManagedFileAsync(from, to, token).ConfigureAwait(false);
                }
            }
            token.ThrowIfCancellationRequested();
            LibraryDatabase.Backup(source, snapshot);
            token.ThrowIfCancellationRequested();
            File.Move(snapshot, destination);
        }
        finally
        {
            if (File.Exists(snapshot))
                File.Delete(snapshot);
        }
    }

    private static async Task CopyManagedFileAsync(string from, string to, CancellationToken token)
    {
        FileStream input;
        try { input = LibraryFiles.Open(from); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return; }
        await using var ownedInput = input;
        string? temporary = File.Exists(to) ? null : to + $".{Id()}.tmp";
        try
        {
            var digest = await LibraryFiles.FingerprintAsync(input, from, token, temporary).ConfigureAwait(false);
            if (temporary is not null)
            {
                File.Move(temporary, to);
                temporary = null;
            }
            else if ((await LibraryFiles.FingerprintAsync(to, token).ConfigureAwait(false)).Hash != digest.Hash)
                throw new IOException($"다른 내용의 파일이 이미 있습니다. ({to})");
        }
        finally
        {
            if (temporary is not null && File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}

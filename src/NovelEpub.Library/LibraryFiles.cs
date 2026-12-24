using System.Buffers;
using System.Security.Cryptography;

namespace NovelEpub.Library;

public sealed partial class BookLibrary : IDisposable
{
    private readonly LibraryDatabase database;
    private readonly FileStream gate;
    private readonly SemaphoreSlim operations = new(1, 1);
    public const string DatabaseFileName = "library.db";
    public string Root { get; }
    public string DatabasePath { get; }
    public bool RecoveryRequired { get; private set; }

    public BookLibrary(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        DatabasePath = ManagedPath(Root, DatabaseFileName);
        Directory.CreateDirectory(Root);
        gate = LockDatabase(DatabasePath);
        try
        {
            database = new(DatabasePath);
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    private static FileStream LockDatabase(string path)
    {
        try
        {
            return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            throw new IOException("다른 NovelEPUB 창에서 이 라이브러리를 사용 중이거나 폴더에 쓸 수 없습니다.", ex);
        }
    }

    public void Dispose()
    {
        gate.Dispose();
        operations.Dispose();
    }

    public string Resolve(SourceLocation location) => location.Storage == SourceStorage.ManagedCopy
        ? ManagedPath(location.Path) : Path.GetFullPath(location.Path);
    public string Resolve(Edition edition) => ManagedPath(edition.Path);
    public bool IsManagedPath(string path) => Inside(Root, Path.GetFullPath(path));

    internal string ManagedPath(string relative) => ManagedPath(Root, relative);

    private static string ManagedPath(string root, string relative)
    {
        if (Path.IsPathRooted(relative))
            throw new InvalidDataException("관리 파일 경로가 라이브러리 밖을 가리킵니다.");
        string full = Path.GetFullPath(relative, root);
        string normalized = Path.GetRelativePath(root, full);
        if (Path.IsPathRooted(normalized) || normalized is "." or ".." ||
            normalized.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("관리 파일 경로가 라이브러리 밖을 가리킵니다.");
        for (string? part = full; part is not null && !string.Equals(part, root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("관리 파일의 경로에 링크 또는 정션이 포함되어 있습니다.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return full;
    }

    internal static string LegacyEditionPath(string book, string edition) =>
        Path.Combine("Books", CheckedId(book)[..2], book, "Editions", CheckedId(edition) + ".epub");
    internal static string Stage(string job) => Path.Combine(".staging", CheckedId(job));
    private static string CheckedId(string value) => Guid.TryParseExact(value, "N", out _) ? value :
        throw new InvalidDataException("라이브러리 파일 ID가 올바르지 않습니다.");
    internal static string Id() => Guid.NewGuid().ToString("N");
    internal static string Now() => DateTime.UtcNow.ToString("O");
    internal static string PathKey(string path) => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
}

internal readonly record struct Fingerprint(string Hash, long Length, long WriteTicks);

internal static class LibraryFiles
{
    internal static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
        128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal static async Task<Fingerprint> FingerprintAsync(string path, CancellationToken token,
        string? copyPath = null)
    {
        await using var input = Open(path);
        return await FingerprintAsync(input, path, token, copyPath).ConfigureAwait(false);
    }

    internal static async Task<Fingerprint> FingerprintAsync(FileStream input, string path, CancellationToken token,
        string? copyPath = null)
    {
        input.Position = 0;
        var before = Stamp(path);
        string hash;
        if (copyPath is null)
        {
            hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copyPath)!);
            await using (var output = new FileStream(copyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var streamed = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
                try
                {
                    int read;
                    while ((read = await input.ReadAsync(buffer.AsMemory(0, 128 * 1024), token).ConfigureAwait(false)) != 0)
                    {
                        streamed.AppendData(buffer.AsSpan(0, read));
                        await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    }
                    hash = Convert.ToHexStringLower(streamed.GetHashAndReset());
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
                output.Flush(true);
            }
            await using var copied = Open(copyPath);
            string copyHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(copied, token).ConfigureAwait(false));
            if (copyHash != hash)
                throw new IOException("복사 중 파일 내용이 변경되었거나 복사본이 손상되었습니다.");
        }
        if (Stamp(path) != before || input.Length != before.Length)
            throw new IOException("읽는 동안 파일이 변경되었습니다.");
        return new(hash, before.Length, before.Ticks);
    }

    internal static (long Length, long Ticks) Stamp(string path)
    {
        var info = new FileInfo(path);
        long length = info.Length;
        return (length, info.LastWriteTimeUtc.Ticks);
    }

    internal static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException;
    internal static void CleanDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (IsFileError(ex)) { }
    }

    public static ScanResult Scan(IEnumerable<string> roots, bool recursive, CancellationToken token)
    {
        var files = new List<string>();
        var errors = new List<string>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var pending = new Stack<(string Path, bool Root)>(roots.Reverse().Select(path => (path, true)));
        while (pending.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            string path = Path.GetFullPath(item.Path);
            if (!seen.Add(path))
                continue;
            try
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    if (Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".epub")
                        files.Add(path);
                    continue;
                }
                if (item.Root || recursive)
                    foreach (string child in Directory.EnumerateFileSystemEntries(path))
                        pending.Push((child, false));
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                errors.Add($"{path} · {ex.Message}");
            }
        }
        files.Sort(StringComparer.CurrentCultureIgnoreCase);
        return new(files, errors);
    }
}

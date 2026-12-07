namespace NovelEpub.WinForms;

internal static class TempRecovery
{
    private static readonly TimeSpan MinimumAge = TimeSpan.FromMinutes(2);

    internal static string[] Find(string folder)
    {
        if (!Directory.Exists(folder))
            return [];
        return Directory.EnumerateFiles(folder, ".novel-*.tmp")
            .Where(IsAbandonedCandidate).ToArray();
    }

    internal static bool Delete(string path)
    {
        if (!IsAbandonedCandidate(path))
            return false;
        try
        {
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1,
                FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsAbandonedCandidate(string path)
    {
        string name = Path.GetFileName(path);
        if (name.Length != 43 || !name.StartsWith(".novel-", StringComparison.Ordinal) ||
            !name.EndsWith(".tmp", StringComparison.Ordinal) || !Guid.TryParseExact(name.AsSpan(7, 32), "N", out _))
            return false;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                DateTime.UtcNow - info.LastWriteTimeUtc < MinimumAge)
                return false;
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

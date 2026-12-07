namespace NovelEpub.WinForms;

internal sealed record FileEntry(string Path, long Length)
{
    internal string? EncodingOverride { get; set; }
    internal NovelEpub.Core.Models.BookMetadata? Metadata { get; set; }
    internal NovelEpub.Core.Models.CoverOptions? Cover { get; set; }
    internal Dictionary<long, bool> ChapterEdits { get; } = [];
    internal string? OutputPath { get; set; }
    internal int Progress { get; set; }
}

internal sealed record DiscoveredFiles(IReadOnlyList<FileEntry> Files, IReadOnlyList<string> Notices);

internal static class FileDiscovery
{
    internal static DiscoveredFiles Find(IEnumerable<string> input, bool recursive, CancellationToken token)
    {
        var output = new List<FileEntry>();
        var notices = new List<string>();
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };

        void AddFile(string candidate)
        {
            if (!Path.GetExtension(candidate).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            {
                notices.Add($"TXT만 추가할 수 있습니다. ({candidate})");
                return;
            }
            string full = Path.GetFullPath(candidate);
            if (found.Add(full))
                output.Add(new(full, new FileInfo(full).Length));
        }

        foreach (string item in input)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string path = Path.GetFullPath(item);
                if (Directory.Exists(path))
                    pending.Enqueue(path);
                else
                    AddFile(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                notices.Add($"추가하지 못했습니다. {ex.Message}");
            }
        }

        while (pending.TryDequeue(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(folder))
                continue;
            try
            {
                foreach (string path in Directory.EnumerateFiles(folder, "*.txt", options).Order(StringComparer.OrdinalIgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { AddFile(path); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        notices.Add($"추가하지 못했습니다. {ex.Message}");
                    }
                }
                if (recursive)
                {
                    foreach (string child in Directory.EnumerateDirectories(folder, "*", options)
                                 .Order(StringComparer.OrdinalIgnoreCase))
                    {
                        token.ThrowIfCancellationRequested();
                        pending.Enqueue(child);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notices.Add($"폴더를 확인하지 못했습니다. ({folder}) {ex.Message}");
            }
        }
        return new(output, notices);
    }
}

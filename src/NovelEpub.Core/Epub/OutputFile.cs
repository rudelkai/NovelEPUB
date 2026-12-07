using System.Globalization;

namespace NovelEpub.Core.Epub;

internal static class OutputFile
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³"
    };

    internal static string Commit(string temp, string directory, string inputPath, bool overwrite, CancellationToken token,
        string extension = ".epub")
    {
        string first = DefaultPath(directory, inputPath, extension);
        string name = Path.GetFileNameWithoutExtension(first);
        if (overwrite)
        {
            token.ThrowIfCancellationRequested();
            File.Move(temp, first, overwrite: true);
            return first;
        }

        for (long attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            string path = attempt == 1 ? first : Path.Combine(directory,
                $"{name} ({attempt.ToString(CultureInfo.InvariantCulture)}){extension}");
            try
            {
                File.Move(temp, path, overwrite: false);
                return path;
            }
            catch (IOException ex) when (IsCollision(ex, path))
            {
            }
            catch (UnauthorizedAccessException) when (Directory.Exists(path))
            {
            }
        }
    }

    internal static string DefaultPath(string directory, string inputPath, string extension = ".epub") =>
        Path.Combine(directory, $"{SafeName(Path.GetFileNameWithoutExtension(inputPath))}{extension}");

    private static bool IsCollision(IOException exception, string path) =>
        (OperatingSystem.IsWindows() && (exception.HResult & 0xFFFF) is 80 or 183) ||
        File.Exists(path) || Directory.Exists(path);

    private static string SafeName(string value)
    {
        var characters = value.ToCharArray();
        for (int i = 0; i < characters.Length; i++)
        {
            char c = characters[i];
            if (c < ' ' || "<>:\"/\\|?*".Contains(c))
                characters[i] = '_';
        }

        string name = new string(characters).TrimEnd(' ', '.');
        if (name.Length > 200)
        {
            int limit = 0;
            while (limit < 200)
            {
                int next = limit + StringInfo.GetNextTextElementLength(name.AsSpan(limit));
                if (next > 200)
                    break;
                limit = next;
            }
            name = name[..limit].TrimEnd(' ', '.');
        }
        if (string.IsNullOrWhiteSpace(name))
            return "novel";

        int extension = name.IndexOf('.');
        string firstSegment = (extension < 0 ? name : name[..extension]).TrimEnd(' ');
        return ReservedNames.Contains(firstSegment) ? $"_{name}" : name;
    }
}

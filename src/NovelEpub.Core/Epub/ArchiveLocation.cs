namespace NovelEpub.Core.Epub;

internal static class ArchiveLocation
{
    internal static void CheckEntry(string name)
    {
        string path = name.EndsWith('/') ? name[..^1] : name;
        if (path.Length == 0 || path.Split('/').Any(segment => !SafeSegment(segment) || segment is "." or ".."))
            throw new InvalidDataException($"안전하지 않은 ZIP 항목 경로입니다. ({name})");
    }

    internal static (string Path, string Fragment)? Resolve(string from, string reference)
    {
        if (reference.Length == 0)
            return (from, string.Empty);
        if (reference.Contains('\\') || reference.Any(char.IsControl))
            throw new InvalidDataException($"안전하지 않은 EPUB 참조입니다. ({reference})");
        if (reference.StartsWith("//", StringComparison.Ordinal))
            return null;
        if (Uri.TryCreate(reference, UriKind.Absolute, out var external) && !reference.StartsWith('/'))
        {
            if (external.IsFile)
                throw new InvalidDataException($"EPUB에서 로컬 파일을 참조할 수 없습니다. ({reference})");
            return null;
        }
        if (reference.StartsWith('/'))
            throw new InvalidDataException($"EPUB 내부 절대 경로는 사용할 수 없습니다. ({reference})");

        int hash = reference.IndexOf('#');
        string fragment = hash < 0 ? "" : Uri.UnescapeDataString(reference[(hash + 1)..]);
        string path = hash < 0 ? reference : reference[..hash];
        int query = path.IndexOf('?');
        if (query >= 0)
            path = path[..query];
        if (path.Length == 0)
            return (from, fragment);

        var output = from.Split('/').SkipLast(1).ToList();
        foreach (string raw in path.Split('/'))
        {
            string segment = Uri.UnescapeDataString(raw);
            if (!SafeSegment(segment) || (segment is "." or ".." && raw != segment))
                throw new InvalidDataException($"안전하지 않은 EPUB 참조입니다. ({reference})");
            if (segment == ".")
                continue;
            if (segment == "..")
            {
                if (output.Count == 0)
                    throw new InvalidDataException($"EPUB 컨테이너 밖을 참조합니다. ({reference})");
                output.RemoveAt(output.Count - 1);
                continue;
            }
            output.Add(segment);
        }
        if (output.Count == 0)
            throw new InvalidDataException($"EPUB 리소스 경로가 비어 있습니다. ({reference})");
        return (string.Join('/', output), fragment);
    }

    internal static string RelativeTo(string from, string to)
    {
        var origin = from.Split('/');
        var target = to.Split('/');
        int shared = 0;
        while (shared < origin.Length - 1 && shared < target.Length - 1 && origin[shared] == target[shared])
            shared++;
        return string.Concat(Enumerable.Repeat("../", origin.Length - 1 - shared)) +
            string.Join('/', target.Skip(shared).Select(Uri.EscapeDataString));
    }

    private static bool SafeSegment(string name) =>
        name.Length > 0 && name.IndexOfAny(['/', '\\', ':']) < 0 && !name.Any(char.IsControl);
}

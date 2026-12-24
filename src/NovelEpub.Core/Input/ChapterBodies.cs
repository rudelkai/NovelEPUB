using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace NovelEpub.Core.Input;

public enum BodyComparison { NotCompared, Empty, Same, Different }

// Used only by the full-file review. Keep a digest per heading, never a copy of the novel.
internal sealed class ChapterBodies : IDisposable
{
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly Dictionary<long, (byte[]? Hash, long Characters, long Lines)> segments = [];
    private readonly Dictionary<long, List<ChapterTextClue>> clues = [];
    private long current;
    private long characters, lines;

    internal long Characters(long line) => segments[line].Characters;
    internal long Lines(long line) => segments[line].Lines;

    internal void Begin(long line)
    {
        if (current != 0) segments[current] = (characters > 0 ? hash.GetHashAndReset() : null, characters, lines);
        current = line;
        characters = lines = 0;
    }

    internal IReadOnlyList<ChapterTextClue>? Clues(long line) => clues.GetValueOrDefault(line);

    internal void Append(string text, long line, bool excluded)
    {
        if (current == 0) return;
        var span = text.AsSpan().Trim();
        if (span.IsEmpty) return;
        // A manually rejected line must not reappear as evidence of a missed title.
        if (!excluded && ChapterTextClue.Find(span, line, characters) is { } clue)
        {
            if (!clues.TryGetValue(current, out var list)) clues[current] = list = [];
            if (list.Count <= ChapterTextClue.Limit) list.Add(clue);
        }
        hash.AppendData(MemoryMarshal.AsBytes(span));
        hash.AppendData(MemoryMarshal.AsBytes("\n".AsSpan()));
        characters += span.Length;
        lines++;
    }

    internal BodyComparison Compare(ChapterCheck check)
    {
        if (check.DuplicateLine is not { } other) return BodyComparison.NotCompared;
        var a = segments[other].Hash;
        var b = segments[check.Line].Hash;
        if (a == null || b == null) return BodyComparison.Empty;
        return a.AsSpan().SequenceEqual(b) ? BodyComparison.Same : BodyComparison.Different;
    }

    public void Dispose() => hash.Dispose();
}

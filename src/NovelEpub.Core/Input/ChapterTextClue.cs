using System.Text.RegularExpressions;

namespace NovelEpub.Core.Input;

// Keep only positions and numbers, not the text. These are review clues, never automatic headings.
internal readonly partial record struct ChapterTextClue(long Line, long Offset, int Length, int Number, char Unit)
{
    internal const int Limit = 64;

    [GeneratedRegex(@"^(?:(?:(?:[#*【\[<‘'""『《][^\r\n!?。]{0,48}?|\(본\s*장\s*(?:완|끝)\)\s*)?제\s*|#{2,}\s+[^.!?]{1,46}\s+)" +
        @"(?<n>[0-9]{1,7})\s*(?<unit>[장화회])(?=$|[\s.:：#\]】>])|" +
        @"(?<n>[0-9]{1,7})(?:(?<unit>[장화회])\s{2,}\S|\.$))", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Candidate();

    internal static ChapterTextClue? Find(ReadOnlySpan<char> text, long line, long offset)
    {
        if (text.Length < 2 || text[..Math.Min(56, text.Length)].IndexOfAnyInRange('0', '9') < 0) return null;
        // A heading can be joined to its opening paragraph. Only consider an explicit label in that case.
        var prefix = text[..Math.Min(100, text.Length)];
        if (text.Length > 100 && (!prefix.StartsWith("제") || !prefix.ContainsAny(':', '：'))) return null;
        if (!Candidate().IsMatch(prefix)) return null;
        var match = Candidate().Match(prefix.ToString());
        if (!int.TryParse(match.Groups["n"].ValueSpan, out int number)) return null;
        var unit = match.Groups["unit"].ValueSpan;
        return new(line, offset, text.Length, number, unit.IsEmpty ? '\0' : unit[0]);
    }
}

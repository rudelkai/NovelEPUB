using System.Text.RegularExpressions;

namespace NovelEpub.Core.Parsing;

internal sealed partial class ChapterDetector
{
    private HashSet<string> series = [];
    private int? lastSeriesNumber;

    // Weak labels are usable only after the same format repeats across substantial body text.
    // A numbered list, a single "1. 제목" or a lone number cannot establish a series.
    private sealed class SeriesEvidence
    {
        private readonly Dictionary<string, (int Number, int Offset, long Line, int Count)> last = [];
        internal HashSet<string> Confirmed { get; } = [];

        internal void Observe(string raw, long line, int offset)
        {
            var text = raw.AsSpan().Trim();
            if (text.Length is < 3 or > MaxTitleLength || !ReadSeriesLabel(text, out string key, out int number)) return;
            if (Confirmed.Contains(key)) return;
            int count = 1;
            if (last.TryGetValue(key, out var previous) && number == previous.Number + 1 &&
                line - previous.Line >= 6 && offset - previous.Offset - raw.Length >= 120)
                count = previous.Count + 1;
            last[key] = (number, offset, line, count);
            if (count >= (key is "space" or "dot" ? 4 : 3)) Confirmed.Add(key);
        }
    }

    [GeneratedRegex(@"^(?<n>[0-9]{1,6})(?:(?<bar>[^=]*={4,})|(?<dot>\.\s+)|(?<space>\s+))",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"^(?<name>[^()[\]{}.!?:：]{2,48})\s+\((?<n>[0-9]{1,6})\)(?:\s*\(삽화\))?$", RegexOptions.CultureInvariant, 100)]
    private static partial Regex TrailingNumber();

    private static bool ReadSeriesLabel(ReadOnlySpan<char> text, out string key, out int number)
    {
        key = "";
        number = 0;
        if (text.IsEmpty) return false;
        if (char.IsAsciiDigit(text[0]))
        {
            var m = LeadingNumber().Match(text.ToString());
            if (!m.Success || !int.TryParse(m.Groups["n"].ValueSpan, out number)) return false;
            key = m.Groups["bar"].Success ? "bar" : m.Groups["dot"].Success ? "dot" : "space";
            if (key == "space")
            {
                var rest = text[m.Length..].TrimStart();
                if (rest.IsEmpty) return false;
                if (char.IsDigit(rest[0]))
                {
                    while (!rest.IsEmpty && char.IsDigit(rest[0])) rest = rest[1..];
                    if (rest.IsEmpty || !char.IsLetter(rest[0])) return false;
                }
            }
            return true;
        }
        if (text[^1] != ')') return false;
        var suffix = TrailingNumber().Match(text.ToString());
        if (!suffix.Success || !int.TryParse(suffix.Groups["n"].ValueSpan, out number)) return false;
        key = "suffix:" + suffix.Groups["name"].Value.TrimEnd();
        return true;
    }

    private bool TrySeries(ReadOnlySpan<char> text, out AutomaticChapter.Sequence? chapter)
    {
        chapter = null;
        if (!ReadSeriesLabel(text, out string key, out int number)) return false;
        if (!series.Contains(key) && !(key == "dot" && series.Contains("space") && number == lastSeriesNumber + 1))
            return false;
        chapter = new(number, "화", "");
        return true;
    }
}

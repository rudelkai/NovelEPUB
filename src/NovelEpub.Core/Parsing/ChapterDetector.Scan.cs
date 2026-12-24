using System.Text.RegularExpressions;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Parsing;

internal sealed partial class ChapterDetector
{
    internal readonly record struct Line(string Text, long Number, bool Heading, AutomaticChapter.Sequence? Sequence)
    {
        internal Line Paragraph => this with { Heading = false, Sequence = null };
    }

    // Keep at most one pending heading and a few intervening blank/credit lines.
    // Repeated labels stay in the output in their original position as paragraphs.
    internal IEnumerable<Line> Scan(IEnumerable<(string Text, long Number)> lines, CancellationToken token,
        Action<string> warn, ChapterOverrides? overrides = null, long? partialLine = null)
    {
        var classified = ClassifyLines(lines, token, warn, overrides, partialLine);
        if (!automatic) return classified;
        var recovered = RecoverBetweenHeadings(classified, overrides, token);
        return SkipPrintedContents(recovered, overrides);
    }

    private IEnumerable<Line> ClassifyLines(IEnumerable<(string Text, long Number)> lines, CancellationToken token,
        Action<string> warn, ChapterOverrides? overrides, long? partialLine)
    {
        Line? pending = null;
        var between = new List<Line>();
        foreach (var (text, number) in Prepare(lines, token, partialLine))
        {
            token.ThrowIfCancellationRequested();
            var trimmed = text.AsSpan().Trim();
            bool? decision = overrides?.ForLine(number);
            AutomaticChapter.Sequence? sequence = null;
            bool heading = !trimmed.IsEmpty && number != partialLine &&
                Classify(trimmed, number, warn, decision, out sequence);
            if (heading && sequence != null) lastSeriesNumber = sequence.Value.Number;
            var current = new Line(text, number, heading, sequence);
            bool eligible = automatic && heading && decision == null && sequence != null;
            if (pending is { } previous)
            {
                if (!heading && decision == null && between.Count < 5 && text.Length <= 200 &&
                    (trimmed.IsEmpty || Credit().IsMatch(trimmed)))
                {
                    between.Add(current);
                    continue;
                }

                if (eligible && previous.Sequence == current.Sequence)
                {
                    if (IsSeriesBanner(previous.Text) && !IsSeriesBanner(text))
                        previous = previous.Paragraph;
                    else if (Equivalent(previous.Text, text))
                    {
                        current = current.Paragraph;
                        eligible = false;
                    }
                }
                yield return previous;
                foreach (var separator in between) yield return separator;
                between.Clear();
                pending = null;
            }
            if (eligible) pending = current;
            else yield return current;
        }
        if (pending is { } last) yield return last;
        foreach (var separator in between) yield return separator;
    }

    // A compact contents list sometimes precedes the first chapter verbatim.
    // Only demote it when the first named heading repeats before any prose.
    private static IEnumerable<Line> SkipPrintedContents(IEnumerable<Line> input, ChapterOverrides? overrides)
    {
        var buffer = new List<Line>();
        AutomaticChapter.Sequence? last = null;
        int titles = 0;
        foreach (var row in input)
        {
            bool unedited = overrides?.ForLine(row.Number) == null;
            bool label = unedited && row.Heading && row.Sequence != null && row.Text.Length <= MaxTitleLength;
            if (last is { } previous)
            {
                if (buffer.Count < 160 && unedited && row.Text.Length <= 120 && string.IsNullOrWhiteSpace(row.Text))
                {
                    buffer.Add(row);
                    continue;
                }
                if (label && buffer.Count < 160 && row.Sequence == (previous with { Number = previous.Number + 1 }))
                {
                    buffer.Add(row);
                    last = row.Sequence;
                    titles++;
                    continue;
                }
                bool printed = titles >= 4 && label && buffer[0].Sequence == row.Sequence &&
                    Equivalent(buffer[0].Text, row.Text);
                foreach (var entry in buffer) yield return printed ? entry.Paragraph : entry;
                buffer.Clear();
                last = null;
            }
            if (!label) yield return row;
            else
            {
                buffer.Add(row);
                last = row.Sequence;
                titles = 1;
            }
        }
        foreach (var entry in buffer) yield return entry;
    }

    [GeneratedRegex(@"^(?:\d{4}[-./]\d{1,2}[-./]\d{1,2}\s+)?(?:작가|저자|글쓴이|글)\s*[:：]\s*\S",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex Credit();

    [GeneratedRegex(@"^={2,}\s*\d+\s*화_.*={2,}$", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Banner();

    private static bool IsSeriesBanner(string title) => Banner().IsMatch(title.AsSpan().Trim());

    [GeneratedRegex(@"[（(][\u3400-\u9fff·\s]+[）)]|[^\p{L}\p{N}]", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Decorations();

    [GeneratedRegex(@"^(?:제|第)?\d+[화장회권章話]$", RegexOptions.CultureInvariant, 100)]
    private static partial Regex NumberOnly();

    private static bool Equivalent(string first, string second)
    {
        static string Key(string value)
        {
            var text = AutomaticChapter.Unadorned(value);
            int index = text.IndexOf(". 제");
            if (index > 0 && !text[..index].ContainsAnyExceptInRange('0', '9')) text = text[(index + 2)..];
            return Decorations().Replace(text.ToString(), "").Replace('第', '제').Replace('章', '장').Replace('話', '화');
        }
        string key = Key(first);
        return key.Length > 0 && !NumberOnly().IsMatch(key) && key == Key(second);
    }
}

using System.Text.RegularExpressions;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Parsing;

internal sealed partial class ChapterDetector
{
    // A malformed label alone is not evidence. Require a unique candidate between the
    // two surrounding numbered headings and actual body text on both sides.
    [GeneratedRegex(@"^(?:[.．]\s*|\([^()]{1,22}(?:끝|완료)\)\s*)?(?:제\s*[?？]?\s*)?" +
        @"(?<n>[0-9]{1,6})(?:\s*[?？]?\s*(?<unit>장|화|회)(?<title>.*)|[.．]?\s+(?<title>\S.*))$",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex LooseLabel();

    [GeneratedRegex(@"^(?:면|씩|에서|으로|부터|까지|만에|보다|[을를은는이가의도와과에]\s)|^(?:더|정도|보고|남았다|만에|차이|완료|계속)(?:[ .!]|$)",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex ProseTail();

    private static bool CouldBeNext(string raw, AutomaticChapter.Sequence prior)
    {
        var text = raw.AsSpan().Trim();
        if (text.Length is < 3 or > MaxTitleLength || text.IndexOfAnyInRange('0', '9') < 0) return false;
        text = AutomaticChapter.Unadorned(text);
        if (!LooseLabel().IsMatch(text)) return false;
        var match = LooseLabel().Match(text.ToString());
        if (!int.TryParse(match.Groups["n"].ValueSpan, out int n) || n != (long)prior.Number + 1) return false;
        if (match.Groups["unit"].Success && match.Groups["unit"].Value != prior.Unit) return false;
        var title = match.Groups["title"].ValueSpan.Trim();
        if (title.IsEmpty) return text.StartsWith("제");
        return !char.IsDigit(title[0]) && !ProseTail().IsMatch(title) &&
            (text.StartsWith("제") || !title.EndsWith("요."));
    }

    private static IEnumerable<Line> RecoverBetweenHeadings(IEnumerable<Line> input,
        ChapterOverrides? overrides, CancellationToken token)
    {
        AutomaticChapter.Sequence? previous = null;
        var pending = new List<Line>();
        int before = 0, after = 0, bufferedChars = 0;
        bool ambiguous = false;
        foreach (var row in input)
        {
            bool candidate = !row.Heading && !ambiguous && before >= 120 &&
                previous is { Unit: "장" or "화" or "회" } prior && overrides?.ForLine(row.Number) == null &&
                CouldBeNext(row.Text, prior);
            if (candidate && pending.Count == 0)
            {
                pending.Add(row);
                bufferedChars = row.Text.Length;
                continue;
            }

            if (pending.Count != 0)
            {
                if (candidate || pending.Count >= 2048 || bufferedChars + row.Text.Length > 65536) ambiguous = true;
                if (!row.Heading && !ambiguous)
                {
                    pending.Add(row);
                    after += row.Text.AsSpan().Trim().Length;
                    bufferedChars += row.Text.Length;
                    continue;
                }
                if (!ambiguous && after >= 120 && previous is { } left && row.Sequence is { } right &&
                    right.Section == left.Section && right.Unit == left.Unit && right.Number == (long)left.Number + 2)
                    pending[0] = pending[0] with { Heading = true, Sequence = left with { Number = left.Number + 1 } };
                foreach (var buffered in pending)
                {
                    token.ThrowIfCancellationRequested();
                    yield return buffered;
                }
                pending.Clear();
                after = 0;
            }
            if (row.Heading)
            {
                previous = row.Sequence;
                before = 0;
                ambiguous = false;
            }
            else if (before < 120) before += row.Text.AsSpan().Trim().Length;
            yield return row;
        }
        foreach (var row in pending) yield return row;
    }
}

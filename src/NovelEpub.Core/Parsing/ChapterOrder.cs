using System.Text.RegularExpressions;
using NovelEpub.Core.Input;

namespace NovelEpub.Core.Parsing;

// Retain only numbers and source positions during conversion. A gap is provisional
// until we know whether a later heading fills it (for example, 1, 3, 2, 4).
internal sealed partial class ChapterOrder
{
    private readonly record struct Item(long Line, int Number, string Unit, int Part);
    private readonly Dictionary<string, List<Item>> sections = [];
    private string volume = "";

    [GeneratedRegex(@"(?:[장화회]\s*[\(（\[【]\s*(?<part>[상중하])\s*[\)）\]】]|" +
        @"[\(（\[【]\s*(?<part>[상중하]|\d{1,4})\s*[\)）\]】]\s*[.*]*$|[,，\s](?<part>[상중하])편\s*$)")]
    private static partial Regex PartSuffix();

    internal void Add(long line, AutomaticChapter.Sequence item, string title)
    {
        string section = item.Section;
        if (item.Unit == "권" && section.Length == 0) volume = $"{item.Number}권";
        else if (section.Length == 0) section = volume;
        else if (section.EndsWith('권') || section.EndsWith('부') || section.StartsWith("시즌", StringComparison.Ordinal))
            volume = section;
        if (!sections.TryGetValue(section, out var items)) sections.Add(section, items = []);
        var part = PartSuffix().Match(title).Groups["part"].Value;
        int position = part switch
        {
            "상" => -1, "중" => -2, "하" => -3,
            _ => int.TryParse(part, out int n) ? n : 0
        };
        items.Add(new(line, item.Number, item.Unit, position));
    }

    private static bool Continues(Item previous, Item current) =>
        previous.Number == current.Number && previous.Unit == current.Unit &&
        (previous.Part > 0 && current.Part == previous.Part + 1 ||
         previous.Part == -1 && current.Part is -2 or -3 || previous.Part == -2 && current.Part == -3);

    // Some translations switch between 장 and 화 while numbering the same episodes.
    // Keep separate sequences unless successive numbers dominate those switches.
    private static bool SharedNumbering(List<Item> items)
    {
        Item? last = null;
        int score = 0;
        foreach (var item in items)
        {
            if (item.Unit is not ("장" or "화")) continue;
            if (last is { } previous && previous.Unit != item.Unit)
                score += item.Number == (long)previous.Number + 1 ? 1 : -1;
            last = item;
        }
        return score > 0;
    }

    private static bool BeginsNewRun(Item[] items, int start)
    {
        if (items[start - 1].Number < 3 || items[start].Number != 1) return false;
        for (int i = start + 1; i < items.Length; i++)
        {
            if (Continues(items[i - 1], items[i])) continue;
            if (items[i].Number != items[i - 1].Number + 1) break;
            if (items[i].Number == 3) return true;
        }
        return false;
    }

    internal IEnumerable<ChapterCheck> Check(CancellationToken token)
    {
        foreach (var (section, items) in sections)
        {
            token.ThrowIfCancellationRequested();
            bool shared = SharedNumbering(items);
            foreach (var group in items.GroupBy(i => shared && i.Unit == "장" ? "화" : i.Unit))
            {
                var sequence = group.ToArray();
                int start = 0;
                for (int i = 1; i <= sequence.Length; i++)
                {
                    // An unlabelled new volume is plausible only if 1, 2, 3 follow a higher number.
                    // Still flag its boundary for review, without marking the whole volume as duplicates.
                    if (i < sequence.Length && !BeginsNewRun(sequence, i)) continue;
                    foreach (var check in CheckRange(section, sequence, start, i, token)) yield return check;
                    start = i;
                }
            }
        }
    }

    private static IEnumerable<ChapterCheck> CheckRange(string section, Item[] items, int start, int end,
        CancellationToken token)
    {
        var first = new Dictionary<int, long>();
        for (int i = start; i < end; i++) first.TryAdd(items[i].Number, items[i].Line);
        var gaps = new Dictionary<int, int>();
        int? lower = null;
        foreach (int number in first.Keys.Order())
        {
            token.ThrowIfCancellationRequested();
            if (lower is { } n && number > (long)n + 1) gaps.Add(number, n + 1);
            lower = number;
        }

        for (int i = start; i < end; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = items[i];
            Item? previous = i == 0 ? null : items[i - 1];
            bool continuation = previous is { } prior && Continues(prior, item);
            long? duplicate = first[item.Number] == item.Line || continuation ? null : first[item.Number];
            int? missing = first[item.Number] == item.Line && gaps.TryGetValue(item.Number, out int gap) ? gap : null;
            long? displaced = previous is { } priorItem && item.Number > (long)priorItem.Number + 1 &&
                duplicate == null && first.TryGetValue(item.Number - 1, out long other) ? other : null;
            yield return new(item.Line, section, item.Unit, item.Number, previous?.Line, previous?.Number,
                previous?.Unit, duplicate, missing, continuation, i == start && start != 0, displaced);
        }
    }
}

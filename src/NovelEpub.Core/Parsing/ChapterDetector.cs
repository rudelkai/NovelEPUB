using System.Text.RegularExpressions;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Parsing;

internal sealed partial class ChapterDetector
{
    private const int MaxTitleLength = 100;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private readonly Regex? pattern;
    private readonly bool automatic;
    private readonly List<(string Prefix, string Unit)> prefixes = [];

    internal ChapterDetector(ConversionOptions options)
    {
        automatic = options.Chapters == ChapterMode.Auto;
        pattern = options.Chapters switch
        {
            ChapterMode.Regex when !string.IsNullOrWhiteSpace(options.ChapterPattern) =>
                new Regex(options.ChapterPattern, RegexOptions.CultureInvariant, MatchTimeout),
            ChapterMode.Regex => throw new ArgumentException("챕터를 찾을 정규식을 입력하세요."),
            _ => null
        };
    }

    // Look ahead once so a repeated book title is recognized from the first episode.
    // Keep the window bounded even for large files and stream the rest without buffering.
    private IEnumerable<(string Text, long Number)> Prepare(IEnumerable<(string Text, long Number)> lines,
        CancellationToken token, long? partialLine = null)
    {
        if (!automatic) return lines;
        return Sample();

        IEnumerable<(string Text, long Number)> Sample()
        {
            using var input = lines.GetEnumerator();
            var sample = new List<(string Text, long Number)>();
            var seen = new Dictionary<(string Prefix, string Unit), int>();
            var patterns = new SeriesEvidence();
            int characters = 0;
            while (sample.Count < 4096 && characters < 96 * 1024 && input.MoveNext())
            {
                token.ThrowIfCancellationRequested();
                var row = input.Current;
                sample.Add(row);
                characters += row.Text.Length;
                if (row.Number == partialLine) continue;
                if (prefixes.Count < 8) Observe(row.Text.AsSpan().Trim(), seen);
                patterns.Observe(row.Text, row.Number, characters);
            }
            series = patterns.Confirmed;
            foreach (var row in sample) yield return row;
            while (input.MoveNext()) yield return input.Current;
        }
    }

    private void Observe(ReadOnlySpan<char> text, Dictionary<(string Prefix, string Unit), int> seen)
    {
        if (text.Length is < 3 or > MaxTitleLength) return;
        text = AutomaticChapter.Unadorned(text);
        foreach (var match in AutomaticChapter.EmbeddedNumber().EnumerateMatches(text))
        {
            if (match.Index is < 1 or > 48) return;
            int start = match.Index;
            if (AutomaticChapter.Open.Contains(text[start - 1])) start--;
            var prefix = text[..start].TrimEnd();
            if (prefix.IsEmpty || (!char.IsLetter(prefix[0]) && !AutomaticChapter.Open.Contains(prefix[0])) ||
                prefix.ContainsAny(".!?。…“”")) return;
            if (!AutomaticChapter.TryMatch(text[start..], out var found) || found is not { } chapter)
                return;
            var key = (prefix.ToString(), chapter.Unit);
            if (seen.TryGetValue(key, out int last) && chapter.Number == (long)last + 1 && !prefixes.Contains(key))
                prefixes.Add(key);
            seen[key] = chapter.Number;
            return;
        }
    }

    private bool MatchAuto(ReadOnlySpan<char> text, out AutomaticChapter.Sequence? chapter)
    {
        if (AutomaticChapter.TryMatch(text, out chapter))
        {
            if (chapter is { Unit: "회" } item && series.Contains("bar") && text.Contains(">>====", StringComparison.Ordinal))
                chapter = item with { Unit = "화" };
            return true;
        }
        if (series.Count != 0 && TrySeries(text, out chapter)) return true;
        text = AutomaticChapter.Unadorned(text);
        int separator = text.IndexOf(" - 제", StringComparison.Ordinal);
        if (separator is > 0 and <= 48 && char.IsLetter(text[0]) && !text[..separator].ContainsAny(".!?“”") &&
            AutomaticChapter.TryMatch(text[(separator + 3)..], out chapter) && chapter != null) return true;
        foreach (var (prefix, unit) in prefixes)
            if (text.StartsWith(prefix, StringComparison.Ordinal) &&
                AutomaticChapter.TryMatch(text[prefix.Length..], out chapter) && chapter?.Unit == unit)
                return true;
        return false;
    }

    private bool Classify(ReadOnlySpan<char> text, long line, Action<string> warn, bool? decision,
        out AutomaticChapter.Sequence? sequence)
    {
        sequence = null;
        if (decision == false || (decision == null && !automatic && pattern == null)) return false;
        try
        {
            if (text.Length > MaxTitleLength)
            {
                if (decision == true) return true;
                if (automatic && MatchAuto(text[..MaxTitleLength], out _))
                    warn($"{line}번째 줄이 챕터 제목 검사 한도 {MaxTitleLength}자를 넘어 본문으로 처리했습니다.");
                return false;
            }
            if (decision == null && automatic) return MatchAuto(text, out sequence);
            if (decision == null && !pattern!.IsMatch(text)) return false;
            // A manually included or regex-selected title can still carry a standard number.
            MatchAuto(text, out sequence);
            return true;
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new InvalidDataException($"{line}번째 줄에서 챕터 정규식 검사 시간이 초과됐습니다.", ex);
        }
    }

    // Preserve the original paragraph-joining boundaries even when automatic headings are disabled.
    internal static bool IsStandardHeading(ReadOnlySpan<char> text) =>
        text.Length <= MaxTitleLength && ParagraphBoundary().IsMatch(text);

    [GeneratedRegex(@"^(?:제\s*\d+\s*(?:화|회|장|권)(?:\s*[:.\-]\s*.+|\s+.+)?|\d+\s*(?:화|회|장|권)(?:\s*[:.\-]\s*.+|\s+.+)?|(?:프롤로그|에필로그|외전)(?:\s*[:.\-]\s*.+|\s+\d+)?|Chapter\s+\d+(?:\s*[:.\-]\s*.+|\s+.+)?)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 100)]
    private static partial Regex ParagraphBoundary();
}

using System.Text;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Parsing;

internal static class TextCleaner
{
    private const int MaxJoinedCharacters = 32 * 1024;

    internal static void Validate(ConversionOptions options)
    {
        if ((options.Cleanup & ~TextCleanupRules.All) != TextCleanupRules.None)
            throw new ArgumentException("지원하지 않는 원문 정리 옵션입니다.");
        if (options.ParagraphLength is < ConversionOptions.MinimumParagraphLength or > ConversionOptions.MaximumParagraphLength)
            throw new ArgumentException("긴 문단 분리 기준은 40~4,000자 사이여야 합니다.");
    }

    internal static IEnumerable<TextBlock> Clean(IEnumerable<TextBlock> blocks, ConversionOptions options,
        CancellationToken token, long? partialLine)
    {
        var rules = options.Cleanup;
        TextBlock? pending = null;
        string? lastPhysical = null;
        StringBuilder? joined = null;
        var quotes = new QuoteState();
        foreach (var block in blocks)
        {
            token.ThrowIfCancellationRequested();
            if (block.Kind != TextBlockKind.Paragraph || block.SourceLine == partialLine || IsBoundary(block.Text.AsSpan().Trim()))
            {
                if (pending is { } beforeBoundary)
                {
                    foreach (var item in Finish(beforeBoundary, joined, options, quotes, token))
                        yield return item;
                }
                pending = null;
                joined = null;
                lastPhysical = null;
                quotes.Reset();
                yield return block;
                continue;
            }

            if (pending is { } preceding)
            {
                if (rules.HasFlag(TextCleanupRules.JoinWrappedLines) && CanJoin(lastPhysical!, block.Text) &&
                    (joined?.Length ?? preceding.Text.Length) + block.Text.Length < MaxJoinedCharacters)
                {
                    joined ??= new StringBuilder(preceding.Text.TrimEnd());
                    if (joined[^1] != '-' || !char.IsAsciiLetter(block.Text[0]))
                        joined.Append(' ');
                    joined.Append(block.Text.TrimEnd());
                    lastPhysical = block.Text;
                    continue;
                }

                foreach (var item in Finish(preceding, joined, options, quotes, token))
                    yield return item;
            }

            pending = block;
            lastPhysical = block.Text;
            joined = null;
        }

        if (pending is { } last)
        {
            foreach (var item in Finish(last, joined, options, quotes, token))
                yield return item;
        }
    }

    private static IEnumerable<TextBlock> Finish(TextBlock source, StringBuilder? joined, ConversionOptions options,
        QuoteState quotes, CancellationToken token)
    {
        string text = joined?.ToString() ?? source.Text;
        if (options.Cleanup.HasFlag(TextCleanupRules.TrimLeadingSpaces))
        {
            int start = 0;
            while (start < text.Length && (text[start] == '\t' ||
                char.GetUnicodeCategory(text[start]) == System.Globalization.UnicodeCategory.SpaceSeparator))
                start++;
            text = text[start..];
        }
        if (options.Cleanup.HasFlag(TextCleanupRules.NormalizeQuotes))
            text = quotes.Normalize(text, token);

        IEnumerable<string> paragraphs = options.Cleanup.HasFlag(TextCleanupRules.SplitDialogue)
            ? SplitDialogue(text, token) : [text];
        foreach (string paragraph in paragraphs)
        {
            IEnumerable<string> fragments = options.Cleanup.HasFlag(TextCleanupRules.SplitLongParagraphs) &&
                paragraph.Length > options.ParagraphLength
                ? SplitSentences(paragraph, options.ParagraphLength, token) : [paragraph];
            foreach (string fragment in fragments)
                yield return source with { Text = fragment };
        }
    }

    private static bool IsBoundary(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || ChapterDetector.IsStandardHeading(text))
            return true;
        if (text[0] is '#' or '※' or '◆' or '◇' or '★' or '☆' or '—' or '―' or '•' or '·' ||
            text.StartsWith("- ") || text.StartsWith("> ") || text.StartsWith("[") || text.StartsWith("【"))
            return true;

        int digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
            digits++;
        if (digits > 0 && digits + 1 < text.Length && (text[digits] is '.' or ')') && char.IsWhiteSpace(text[digits + 1]))
            return true;
        if (text.Length > 20)
            return false;
        foreach (char c in text)
        {
            if (!(char.IsWhiteSpace(c) || "*-_=~.·•…※◆◇★☆".Contains(c)))
                return false;
        }
        return true;
    }

    private static bool CanJoin(string previous, string next)
    {
        var left = previous.AsSpan().TrimEnd();
        if (left.IsEmpty || next.Length == 0 || char.IsWhiteSpace(next[0]) || !char.IsLetterOrDigit(next[0]) ||
            char.IsAsciiLetterUpper(next[0]))
            return false;
        char end = left[^1];
        if (IsPeriod(end) || "”’\"'」』»〉》)】]".Contains(end))
            return false;
        if (",，、-".Contains(end))
            return true;
        if (left.Length < 12 || !char.IsLetterOrDigit(end))
            return false;
        return !"다요죠네까".Contains(end);
    }

    private static IEnumerable<string> SplitDialogue(string text, CancellationToken token)
    {
        var pairs = QuotePairs(text, token);
        int written = 0;
        for (int i = 0; i < pairs.Count; i++)
        {
            var pair = pairs[i];
            bool hasPrefix = !text.AsSpan(written, pair.Start - written).Trim().IsEmpty;
            int rest = SkipSpaces(text, pair.End);
            bool adjacent = (i > 0 && text.AsSpan(pairs[i - 1].End, pair.Start - pairs[i - 1].End).Trim().IsEmpty) ||
                (i + 1 < pairs.Count && text.AsSpan(pair.End, pairs[i + 1].Start - pair.End).Trim().IsEmpty);
            if (hasPrefix && rest < text.Length && !adjacent)
                continue;
            if (HasAttribution(text.AsSpan(rest)))
                continue;
            if (hasPrefix)
                yield return text[written..pair.Start].TrimEnd();
            int quoteStart = hasPrefix ? pair.Start : written;
            if (rest == text.Length)
            {
                yield return text[quoteStart..];
                yield break;
            }
            yield return text[quoteStart..pair.End];
            written = rest;
        }
        if (written < text.Length)
            yield return text[written..];
    }

    private static bool HasAttribution(ReadOnlySpan<char> after) => !after.IsEmpty &&
        (after[0] is ',' or '，' or '、' or ')' or ']' ||
         after.StartsWith("라고", StringComparison.Ordinal) || after.StartsWith("라며", StringComparison.Ordinal) ||
         after.StartsWith("하는 ", StringComparison.Ordinal) || after.StartsWith("하며", StringComparison.Ordinal) ||
         after.StartsWith("라는", StringComparison.Ordinal) || after.StartsWith("하고 ", StringComparison.Ordinal));

    private static List<(int Start, int End)> QuotePairs(string text, CancellationToken token)
    {
        var result = new List<(int Start, int End)>();
        int start = -1;
        char closer = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (start < 0)
            {
                closer = ClosingQuote(text, i);
                if (closer != '\0')
                    start = i;
            }
            else if (text[i] == closer)
            {
                if (!text.AsSpan(start + 1, i - start - 1).Trim().IsEmpty)
                    result.Add((start, i + 1));
                start = -1;
            }
        }
        return result;
    }

    private static char ClosingQuote(string text, int i) => text[i] switch
    {
        '“' => '”', '„' => '“', '«' => '»', '「' => '」', '｢' => '｣', '『' => '』',
        '"' or '＂' when i == 0 || !char.IsAsciiLetterOrDigit(text[i - 1]) => text[i],
        _ => '\0'
    };

    private static IEnumerable<string> SplitSentences(string text, int limit, CancellationToken token)
    {
        int start = 0, lastBoundary = 0;
        char closer = '\0';
        for (int i = 0; i < text.Length - 1; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (closer != '\0')
            {
                if (text[i] != closer)
                    continue;
                closer = '\0';
                if (i == 0 || !IsPeriod(text[i - 1]))
                    continue;
            }
            else
            {
                closer = ClosingQuote(text, i);
                if (closer != '\0' || !IsPeriod(text[i]) || IsAbbreviation(text, i))
                    continue;
            }

            if (!char.IsWhiteSpace(text[i + 1]))
                continue;
            int next = SkipSpaces(text, i + 1);
            if (next == text.Length)
                break;
            if (HasAttribution(text.AsSpan(next)))
                continue;
            if (i + 1 - start >= limit && lastBoundary > start)
            {
                yield return text[start..lastBoundary];
                start = SkipSpaces(text, lastBoundary);
            }
            if (i + 1 - start >= limit)
            {
                yield return text[start..(i + 1)];
                start = next;
            }
            lastBoundary = i + 1;
        }
        if (text.Length - start > limit && lastBoundary > start)
        {
            yield return text[start..lastBoundary];
            start = SkipSpaces(text, lastBoundary);
        }
        if (start < text.Length)
            yield return text[start..];
    }

    private static bool IsAbbreviation(string text, int dot)
    {
        if (text[dot] != '.')
            return false;
        int start = dot;
        while (start > 0 && char.IsAsciiLetter(text[start - 1])) start--;
        var word = text.AsSpan(start, dot - start);
        return word.Length == 1 || word is "Mr" or "Mrs" or "Ms" or "Dr" or "Prof" or "St";
    }

    private static bool IsPeriod(char c) => c is '.' or '!' or '?' or '。' or '！' or '？' or '…' or '｡';

    private static int SkipSpaces(string text, int start)
    {
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        return start;
    }

    private sealed class QuoteState
    {
        private bool doubleOpen;
        private bool singleOpen;
        private bool lowDouble;
        private bool lowSingle;

        internal void Reset() => doubleOpen = singleOpen = lowDouble = lowSingle = false;

        internal string Normalize(string text, CancellationToken token)
        {
            char[]? destination = null;
            for (int i = 0; i < text.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                char c = text[i];
                char prev = i > 0 ? text[i - 1] : '\0';
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                char replacement = c switch
                {
                    '„' => Double(true, low: true),
                    '“' => Double(!lowDouble),
                    '«' or '「' or '｢' => Double(true),
                    '”' or '»' or '」' or '｣' => Double(false),
                    '‚' => Single(true, low: true),
                    '‘' => Single(!lowSingle),
                    '‹' or '『' => Single(true),
                    '’' or '›' or '』' => Single(false),
                    '"' or '＂' when doubleOpen || !char.IsAsciiDigit(prev) => Double(!doubleOpen),
                    '\'' or '＇' when (!char.IsAsciiLetterOrDigit(prev) || !char.IsAsciiLetterOrDigit(next)) &&
                        (singleOpen || (!char.IsAsciiLetterOrDigit(prev) && !char.IsAsciiDigit(next))) => Single(!singleOpen),
                    _ => c
                };
                if (replacement != c)
                {
                    destination ??= text.ToCharArray();
                    destination[i] = replacement;
                }
            }
            return destination is null ? text : new string(destination);
        }

        private char Double(bool opening, bool low = false)
        {
            doubleOpen = opening;
            lowDouble = low;
            return opening ? '“' : '”';
        }

        private char Single(bool opening, bool low = false)
        {
            singleOpen = opening;
            lowSingle = low;
            return opening ? '‘' : '’';
        }
    }
}

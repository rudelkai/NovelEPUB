using System.Text.RegularExpressions;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Parsing;

internal sealed partial class ChapterDetector
{
    private const int MaxTitleLength = 100;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private readonly Regex? pattern;
    private readonly bool automatic;
    private (int Number, string Unit)? previousChapter;

    internal ChapterDetector(ConversionOptions options)
    {
        automatic = options.Chapters == ChapterMode.Auto;
        pattern = options.Chapters switch
        {
            ChapterMode.Auto => AutoPattern(),
            ChapterMode.Regex when !string.IsNullOrWhiteSpace(options.ChapterPattern) =>
                new Regex(options.ChapterPattern, RegexOptions.CultureInvariant, MatchTimeout),
            ChapterMode.Regex => throw new ArgumentException("챕터를 찾을 정규식을 입력하세요."),
            _ => null
        };
    }

    internal bool IsHeading(ReadOnlySpan<char> text, long line, Action<string> warn)
    {
        if (pattern is null)
            return false;

        try
        {
            if (text.Length > MaxTitleLength)
            {
                if (automatic && pattern.IsMatch(text[..MaxTitleLength]))
                    warn($"{line}번째 줄이 챕터 제목 검사 한도 {MaxTitleLength}자를 넘어 본문으로 처리했습니다.");
                return false;
            }
            if (!pattern.IsMatch(text))
                return false;
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new InvalidDataException($"{line}번째 줄에서 챕터 정규식 검사 시간이 초과됐습니다.", ex);
        }

        if (automatic)
        {
            var numberMatch = NumberedHeading().Match(text.ToString());
            if (numberMatch.Success && int.TryParse(numberMatch.Groups["number"].ValueSpan, out int number))
            {
                string unit = numberMatch.Groups["unit"].Success ? numberMatch.Groups["unit"].Value : "chapter";
                if (previousChapter is { } previous && previous.Unit == unit && (long)number != (long)previous.Number + 1)
                    warn($"{line}번째 줄의 챕터 번호가 이어지지 않습니다. ({previous.Number} → {number})");
                previousChapter = (number, unit);
            }
        }

        return true;
    }

    internal static bool IsStandardHeading(ReadOnlySpan<char> text) =>
        text.Length <= MaxTitleLength && AutoPattern().IsMatch(text);

    [GeneratedRegex(@"^(?:제\s*\d+\s*(?:화|회|장|권)(?:\s*[:.\-]\s*.+|\s+.+)?|\d+\s*(?:화|회|장|권)(?:\s*[:.\-]\s*.+|\s+.+)?|(?:프롤로그|에필로그|외전)(?:\s*[:.\-]\s*.+|\s+\d+)?|Chapter\s+\d+(?:\s*[:.\-]\s*.+|\s+.+)?)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 100)]
    private static partial Regex AutoPattern();

    [GeneratedRegex(@"^(?:Chapter\s+|제\s*)?(?<number>\d+)\s*(?<unit>[화회장권])?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 100)]
    private static partial Regex NumberedHeading();
}

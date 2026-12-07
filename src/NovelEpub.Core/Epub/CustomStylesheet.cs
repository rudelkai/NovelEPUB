using System.Text.RegularExpressions;

namespace NovelEpub.Core.Epub;

public static partial class CustomStylesheet
{
    public const int MaxLength = 16 * 1024;

    private const string DefaultCss = "body { line-height: 1.35; }\n" +
        "p { text-indent: 0.5em; }\n" +
        "p.blank-line, p.continuation { text-indent: 0; }";

    public static string GetEffectiveCss(string? css) => string.IsNullOrWhiteSpace(css) ? DefaultCss : css;

    public static void Validate(string? css)
    {
        if (string.IsNullOrWhiteSpace(css))
            throw new ArgumentException("사용할 CSS를 입력하세요.");
        if (css.Length > MaxLength)
            throw new ArgumentException($"사용자 CSS는 {MaxLength:N0}자까지 입력할 수 있습니다.");

        string source = Comment().Replace(css, string.Empty);
        if (source.IndexOfAny(['@', '\\', '\0']) >= 0 || source.Contains("/*", StringComparison.Ordinal))
            throw new ArgumentException("사용자 CSS에서 @ 규칙, 이스케이프 또는 닫히지 않은 주석을 사용할 수 없습니다.");
        foreach (Match function in Function().Matches(source))
        {
            if (!AllowedFunction().IsMatch(function.Groups[1].Value))
                throw new ArgumentException($"사용자 CSS에서 {function.Value} 함수는 사용할 수 없습니다.");
        }
        if (source.Count(c => c == '{') != source.Count(c => c == '}'))
            throw new ArgumentException("사용자 CSS의 중괄호를 확인하세요.");
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.NonBacktracking)]
    private static partial Regex Comment();

    [GeneratedRegex(@"([^\s(:;{}]+)?\s*\(", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Function();

    [GeneratedRegex(@"\A(?:rgb|rgba|hsl|hsla|calc|min|max|clamp|not|is|where|nth-child|nth-of-type)\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AllowedFunction();
}

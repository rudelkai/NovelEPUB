using System.Text.RegularExpressions;

namespace NovelEpub.Core.Parsing;

// Work on a view of the line. Neither the display title nor the source text is normalized.
internal static partial class AutomaticChapter
{
    internal readonly record struct Sequence(int Number, string Unit, string Section);
    private const string Digits = @"(?:\d{1,3}(?:[,，]\d{3})+|\d+)";
    private const string Units = "[화회장권話话回章卷]";
    private const string Markers = "#＃*＊_~=-─━—–―|｜·•▶▷◆◇■□※★☆◎●○\uFE0F\u200B\uFEFF";
    internal const string Open = "[(<【《〈〔（［「『";
    private const string Close = "])>】》〉〕）］」』";
    private const string Separators = ":：.．-–—―_·|｜、~…，,";

    [GeneratedRegex(@"^(?:\d+[.)]\s+(?=[제第]))?(?:(?<section>(?:(?:제\s*)?\d+\s*[부권]|시즌\s*\d+|본편|외전|특별편|번외편))[\s:：.\-]*)?" +
        @"(?:(?:[제第]\s*)?(?:(?<part>\d+)\s*-\s*)?(?<number>" + Digits + @")|" +
        @"[제第]\s*(?<words>[일이삼사오육칠팔구십백천영공一二三四五六七八九十百千〇零兩两]{1,12}))\s*(?<unit>" + Units + ")",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^(?:(?<special>프롤로그|에필로그|외전|번외편|특별편)(?:\s*(?<index>\d+))?|chapter\s+(?<number>\d+))",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 100)]
    private static partial Regex Special();

    [GeneratedRegex(@"(?:[제第]\s*)?" + Digits + @"\s*" + Units, RegexOptions.CultureInvariant, 100)]
    internal static partial Regex EmbeddedNumber();

    [GeneratedRegex(@"^(?:에서|부터|까지|처럼|으로|라고|이라고|[을를이가은는의에도와과])(?:\s|[.,!?]|$)",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex Particle();

    internal static ReadOnlySpan<char> Unadorned(ReadOnlySpan<char> text)
    {
        int length;
        do
        {
            length = text.Length;
            text = text.Trim().Trim(Markers);
            if (text.Length >= 2 && char.IsSurrogatePair(text[0], text[1]) &&
                char.ConvertToUtf32(text[0], text[1]) is >= 0x1F300 and <= 0x1FAFF)
                text = text[2..];
        } while (text.Length != length);
        return text;
    }

    internal static bool TryMatch(ReadOnlySpan<char> text, out Sequence? sequence)
    {
        sequence = null;
        text = Unadorned(text);
        if (text.IsEmpty) return false;
        int bracket = Open.IndexOf(text[0]);
        if (bracket >= 0)
        {
            int end = 1, depth = 1;
            for (; end < text.Length; end++)
            {
                if (text[end] == text[0]) depth++;
                if (text[end] == Close[bracket] && --depth == 0) break;
            }
            if (end == text.Length || !IsTitleTail(text[(end + 1)..], explicitLabel: true, afterBracket: true)) return false;
            text = Unadorned(text[1..end]);
        }

        bool numbered = Numbered().IsMatch(text);
        if (!numbered && !Special().IsMatch(text)) return false;
        var match = (numbered ? Numbered() : Special()).Match(text.ToString());
        var tail = text[match.Length..];
        if (!numbered && !match.Groups["number"].Success)
        {
            var rest = tail.TrimStart();
            if (!rest.IsEmpty && !Separators.Contains(rest[0]) && !Open.Contains(rest[0])) return false;
        }
        else if (!IsTitleTail(tail, bracket >= 0 || text[0] is '제' or '第' ||
            match.Groups["section"].Success || match.Groups["part"].Success))
            return false;
        if (text.StartsWith("제사장") && (tail.IsEmpty || char.IsWhiteSpace(tail[0]))) return false;

        var unitText = match.Groups["unit"].Value;
        if (tail.TrimStart() is [',' or '，', ..] &&
            (text[0] is not ('제' or '第') || !match.Groups["number"].Success || unitText == "권")) return false;
        if (match.Groups["words"].Success && NameOrProse().IsMatch(tail.Trim())) return false;
        if (unitText == "회" && char.IsDigit(text[0]) && CountExpression().IsMatch(tail.Trim())) return false;
        if (unitText == "장" && char.IsDigit(text[0]) &&
            (tail.Trim() is "…" or "……" or "..." || MeasureExpression().IsMatch(tail.Trim()))) return false;
        if (unitText == "화" && char.IsDigit(text[0]) &&
            (tail.TrimStart().StartsWith("만에 ") || tail.TrimStart().StartsWith("안에 ") || tail.Trim().EndsWith("일부 수정"))) return false;

        var special = match.Groups["special"].Value;
        int? number = match.Groups["words"].Success
            ? ReadNumeral(match.Groups["words"].ValueSpan)
            : ReadDigits(match.Groups[special.Length == 0 ? "number" : "index"].ValueSpan);
        if (number is null) return true;

        string unit = unitText switch
        {
            "話" or "话" => "화", "回" => "회", "章" => "장", "卷" => "권",
            "" => special.Length == 0 ? "chapter" : "화", var other => other
        };
        string section = special.Length == 0 ? NormalizeSection(match.Groups["section"].Value) : special;
        if (ReadDigits(match.Groups["part"].ValueSpan) is { } part)
            section = (section + " " + part + "-").TrimStart();
        sequence = new(number.Value, unit, section);
        return true;
    }

    [GeneratedRegex(@"^(?:연속(?:\s|$)|추가로\s|.{0,20}뽑기(?:권|를|가|는|에서|에|\s|$)|사용(?:할|하면|이|\s)|시도(?:할|했|\s))",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex CountExpression();

    [GeneratedRegex(@"^(?:[（(]丈[）)]|\d+\s*장(?:\s|[.,…]|$)|(?:안|안팎|밖|거리|차이|남짓|분량|가량|이상|정도|너머|높이|길이|깊이|상공)(?:에|은|는|로|가|을|의|[.\s…]|$))",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex MeasureExpression();

    [GeneratedRegex(@"^(?:(?:역시|또한)\s|[（(]第[一二三四五六七八九十]+華[）)]|[（(][\u3400-\u9fff]+[）)][이가은는와과의도나을를])",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex NameOrProse();

    private static string NormalizeSection(string raw)
    {
        if (raw.Length == 0 || ReadDigits(raw) is not { } value) return raw;
        return raw.StartsWith("시즌", StringComparison.Ordinal) ? "시즌" + value : $"{value}{raw[^1]}";
    }

    private static int? ReadDigits(ReadOnlySpan<char> digits)
    {
        long value = 0;
        bool found = false;
        foreach (char c in digits)
        {
            if (!char.IsDigit(c)) continue;
            found = true;
            value = value * 10 + (int)char.GetNumericValue(c);
            if (value > int.MaxValue) return null;
        }
        return found ? (int)value : null;
    }

    // Accept positional digits (一〇二) as well as descending powers (백이십삼, 一百二十三).
    private static int? ReadNumeral(ReadOnlySpan<char> words)
    {
        int total = 0, previousPower = 10000;
        long digits = 0;
        bool pending = false;
        foreach (char c in words)
        {
            int power = c switch { '천' or '千' => 1000, '백' or '百' => 100, '십' or '十' => 10, _ => 0 };
            if (power != 0)
            {
                if (power >= previousPower || digits > 9) return null;
                total += (pending ? (int)digits : 1) * power;
                previousPower = power;
                digits = 0;
                pending = false;
                continue;
            }
            int digit = c switch
            {
                '영' or '공' or '〇' or '零' => 0, '兩' or '两' => 2,
                _ => Math.Max("영일이삼사오육칠팔구".IndexOf(c), "零一二三四五六七八九".IndexOf(c))
            };
            if (digit < 0) return null;
            digits = digits * 10 + digit;
            pending = true;
        }
        if (previousPower < 10000 && digits > 9) return null;
        return total + digits <= int.MaxValue ? (int)(total + digits) : null;
    }

    private static bool IsTitleTail(ReadOnlySpan<char> tail, bool explicitLabel, bool afterBracket = false)
    {
        if (tail.IsEmpty) return true;
        if (!char.IsWhiteSpace(tail[0]) && !Separators.Contains(tail[0]) && !Open.Contains(tail[0]))
        {
            // A closed bracket can itself separate the subtitle, but reject particles such as [1화]에서.
            if (!afterBracket || !char.IsLetter(tail[0]) || Particle().IsMatch(tail)) return false;
        }
        var title = tail.TrimStart().TrimStart(Separators).Trim();
        var marker = title.TrimEnd(".。!").Trim().TrimStart(Open).TrimEnd(Close).Trim();
        if (marker is "끝" or "완" or "완료" or "完" or "終" or "다음 화에 계속" or "다음 편에 계속") return false;
        if (explicitLabel || title.IsEmpty || !char.IsWhiteSpace(tail[0]) || Separators.Contains(tail.TrimStart()[0]))
            return true;
        return !title.EndsWith("다.") && !title.EndsWith("요.") && !title.StartsWith("더 ") &&
               !title.StartsWith("정도 ") && !title.StartsWith("씩 ");
    }
}

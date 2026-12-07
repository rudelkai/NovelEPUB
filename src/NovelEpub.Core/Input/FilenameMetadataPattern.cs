using System.Globalization;
using System.Text.RegularExpressions;
using NovelEpub.Core.Models;

namespace NovelEpub.Core.Input;

public sealed class FilenameMetadataPattern
{
    private static readonly string[] SupportedGroups = ["title", "author", "series", "volume"];
    private readonly Regex regex;

    public FilenameMetadataPattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 1024)
            throw new ArgumentException("파일명 패턴은 1~1024자여야 합니다.", nameof(pattern));
        regex = new Regex($@"\A(?:{pattern})\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!regex.GetGroupNames().Any(SupportedGroups.Contains))
            throw new ArgumentException("title, author, series, volume 중 하나를 이름 있는 그룹으로 지정하세요.", nameof(pattern));
    }

    public BookMetadata? Match(string path, BookMetadata? basis = null)
    {
        string filename = Path.GetFileNameWithoutExtension(path);
        Match match;
        try { match = regex.Match(filename); }
        catch (RegexMatchTimeoutException ex)
        {
            throw new InvalidDataException($"파일명 패턴 검사 시간이 초과됐습니다. ({filename})", ex);
        }
        if (!match.Success)
            return null;

        string? Title(string name)
        {
            string value = match.Groups[name].Value.Trim();
            return value.Length == 0 ? null : value;
        }

        var previous = basis ?? new();
        string? series = Title("series") ?? previous.Series;
        string? number = Title("volume");
        decimal? volume = previous.Volume;
        if (number is not null)
        {
            if (series is null)
                throw new InvalidDataException($"권수를 쓰려면 시리즈 이름이 필요합니다. ({filename})");
            if (!decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal parsed) || parsed <= 0)
                throw new InvalidDataException($"권수는 양수여야 합니다. ({filename})");
            volume = parsed;
        }
        return previous with
        {
            Title = Title("title") ?? previous.Title,
            Author = Title("author") ?? previous.Author,
            Series = series,
            Volume = volume
        };
    }
}

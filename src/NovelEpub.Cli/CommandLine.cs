using System.Globalization;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.Cli;

internal sealed class CommandLine
{
    internal string Command { get; }
    internal List<string> Paths { get; } = [];
    internal Dictionary<string, string> Encodings { get; } = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    internal ConversionOptions Options { get; private set; } = new();
    internal BookMetadata Metadata { get; private set; } = new();
    internal CoverOptions? Cover { get; private set; }
    internal FilenameMetadataPattern? FilenamePattern { get; private set; }
    internal string? OutputDirectory { get; private set; }
    internal string? OutputName { get; private set; }
    internal bool KeepOrder { get; private set; }
    internal bool IncludeHeadings { get; private set; } = true;
    internal bool ApplyStyle { get; private set; }
    internal bool HasBlankMode { get; private set; }

    private CommandLine(string command) => Command = command;

    internal static CommandLine Parse(string[] args)
    {
        var value = new CommandLine(args[0].ToLowerInvariant());
        if (value.Command is not ("convert" or "merge" or "edit" or "cleanup" or "extract"))
            throw new ArgumentException("명령은 convert, merge, edit, cleanup, extract 중 하나여야 합니다.");
        bool takePaths = false, includeCoverPage = true;
        StylePreset? explicitStyle = null;
        string? coverPath = null;
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            string option = args[i];
            if (takePaths || !option.StartsWith('-'))
            {
                value.Paths.Add(Path.GetFullPath(option));
                continue;
            }
            if (option == "--")
            {
                takePaths = true;
                continue;
            }

            string Next()
            {
                if (++i == args.Length)
                    throw new ArgumentException($"{option} 옵션에 값을 입력하세요.");
                return args[i];
            }

            if (option is not "--file-encoding" && !used.Add(option))
                throw new ArgumentException($"{option} 옵션을 두 번 지정했습니다.");
            switch (option)
            {
                case "-o":
                case "--output-dir": value.OutputDirectory = Path.GetFullPath(Next()); break;
                case "--name": value.OutputName = Next(); break;
                case "--encoding": value.Options = value.Options with { EncodingName = Next() }; break;
                case "--file-encoding":
                    string pair = Next();
                    int split = pair.LastIndexOf('=');
                    if (split <= 0 || split == pair.Length - 1 ||
                        !value.Encodings.TryAdd(Path.GetFullPath(pair[..split]), pair[(split + 1)..]))
                        throw new ArgumentException("--file-encoding은 경로=인코딩 형식으로 파일마다 한 번 지정하세요.");
                    break;
                case "--blank":
                    value.HasBlankMode = true;
                    value.Options = value.Options with
                    {
                        BlankLines = Next().ToLowerInvariant() switch
                        {
                            "preserve" => BlankLineMode.Preserve, "collapse" => BlankLineMode.Collapse,
                            "remove" => BlankLineMode.Remove, _ => throw new ArgumentException("빈 줄 옵션은 preserve, collapse, remove입니다.")
                        }
                    };
                    break;
                case "--style":
                    value.ApplyStyle = true;
                    explicitStyle = Next().ToLowerInvariant() switch
                    {
                        "korean" => StylePreset.KoreanNovel, "reader" => StylePreset.ReaderDefaults,
                        "whitespace" => StylePreset.PreserveWhitespace, "custom" => StylePreset.Custom,
                        _ => throw new ArgumentException("스타일은 korean, reader, whitespace, custom 중 하나를 선택하세요.")
                    };
                    value.Options = value.Options with { Style = explicitStyle.Value };
                    break;
                case "--css":
                    value.ApplyStyle = true;
                    value.Options = value.Options with { Style = StylePreset.Custom, CustomCss = ReadCss(Next()) };
                    break;
                case "--indent":
                    value.ApplyStyle = true;
                    value.Options = value.Options with { ParagraphIndentEm = Number(Next(), option) };
                    break;
                case "--line-height":
                    value.ApplyStyle = true;
                    value.Options = value.Options with { LineHeight = Number(Next(), option) };
                    break;
                case "--chapter-pattern": value.Options = value.Options with { Chapters = ChapterMode.Regex, ChapterPattern = Next() }; break;
                case "--chapters-off": value.Options = value.Options with { Chapters = ChapterMode.Disabled }; break;
                case "--cleanup": value.Options = value.Options with { Cleanup = CleanupRules(Next()) }; break;
                case "--paragraph-length": value.Options = value.Options with { ParagraphLength = ParagraphLength(Next()) }; break;
                case "--target-kib": value.Options = value.Options with { TargetXhtmlBytes = Kib(Next(), option) }; break;
                case "--max-kib": value.Options = value.Options with { MaxXhtmlBytes = Kib(Next(), option) }; break;
                case "--trim-leading": value.Options = value.Options with { TrimLeadingBlankLines = true }; break;
                case "--trim-trailing": value.Options = value.Options with { TrimTrailingBlankLines = true }; break;
                case "--title": value.Metadata = value.Metadata with { Title = Next() }; break;
                case "--author": value.Metadata = value.Metadata with { Author = Next() }; break;
                case "--language": value.Metadata = value.Metadata with { Language = Next() }; break;
                case "--series": value.Metadata = value.Metadata with { Series = Next() }; break;
                case "--volume": value.Metadata = value.Metadata with { Volume = Number(Next(), option) }; break;
                case "--metadata-pattern": value.FilenamePattern = new(Next()); break;
                case "--cover": coverPath = Path.GetFullPath(Next()); break;
                case "--cover-image-only": includeCoverPage = false; break;
                case "--ncx": value.Options = value.Options with { IncludeNcx = true }; break;
                case "--overwrite": value.Options = value.Options with { Overwrite = true }; break;
                case "--keep-order": value.KeepOrder = true; break;
                case "--no-file-headings": value.IncludeHeadings = false; break;
                default: throw new ArgumentException($"알 수 없는 옵션입니다. ({option})");
            }
        }
        if (coverPath is not null)
            value.Cover = new(coverPath, includeCoverPage);
        else if (!includeCoverPage)
            throw new ArgumentException("--cover-image-only에는 --cover가 필요합니다.");

        if (used.Contains("--chapter-pattern") && used.Contains("--chapters-off"))
            throw new ArgumentException("챕터 정규식과 자동 감지 끄기를 함께 지정할 수 없습니다.");
        if (explicitStyle is not null and not StylePreset.Custom && used.Contains("--css"))
            throw new ArgumentException("--css 사용 시 스타일을 custom으로 지정하세요.");
        if (used.Contains("-o") && used.Contains("--output-dir"))
            throw new ArgumentException("출력 폴더는 한 번 지정하세요.");
        value.Check(used);
        return value;
    }

    private void Check(HashSet<string> used)
    {
        if (Command == "extract" && (used.Except(["-o", "--output-dir"]).Any() || Encodings.Count > 0))
            throw new ArgumentException("extract에는 출력 폴더와 EPUB 파일을 지정하세요.");
        if (Paths.Count == 0 || (Command == "merge" && Paths.Count < 2) || (Command == "edit" && Paths.Count != 1))
            throw new ArgumentException("입력 파일을 지정하세요. merge는 두 개 이상, edit는 한 개를 받습니다.");
        if (Command == "merge" && string.IsNullOrWhiteSpace(OutputName))
            throw new ArgumentException("merge에는 --name으로 출력 파일 이름을 지정하세요.");
        if (Command != "merge" && (OutputName is not null || KeepOrder || !IncludeHeadings))
            throw new ArgumentException("--name, --keep-order, --no-file-headings는 merge 전용 옵션입니다.");
        if (Command == "edit" && (used.Except(["-o", "--output-dir", "--style", "--css", "--indent", "--line-height", "--blank"]).Any() ||
            Encodings.Count > 0 || (!ApplyStyle && (!HasBlankMode || Options.BlankLines == BlankLineMode.Preserve))))
            throw new ArgumentException("edit에서는 적용할 스타일 또는 collapse/remove 빈 줄 정책을 지정하세요.");
        if (Command == "cleanup" && used.Except(["-o", "--output-dir", "--encoding", "--blank", "--cleanup",
                "--paragraph-length", "--chapter-pattern", "--chapters-off", "--trim-leading", "--trim-trailing"]).Any())
            throw new ArgumentException("cleanup에는 TXT 인코딩, 정리 규칙 및 출력 폴더 옵션을 지정할 수 있습니다.");
        if (Encodings.Keys.Any(path => !Paths.Contains(path, Encodings.Comparer)))
            throw new ArgumentException("--file-encoding에 지정한 파일을 입력 목록에도 추가하세요.");
    }

    internal string DirectoryFor(string path) => OutputDirectory ?? Path.GetDirectoryName(path)!;

    internal BookMetadata MetadataFor(string path)
    {
        var extracted = FilenamePattern?.Match(path, Metadata);
        return Metadata with
        {
            Title = Metadata.Title ?? extracted?.Title,
            Author = Metadata.Author ?? extracted?.Author,
            Series = Metadata.Series ?? extracted?.Series,
            Volume = Metadata.Volume ?? extracted?.Volume
        };
    }

    private static decimal Number(string text, string option) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal number)
            ? number : throw new ArgumentException($"{option} 옵션에 숫자를 입력하세요.");

    private static int Kib(string text, string option) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number is >= 1 and <= 512
            ? number * 1024 : throw new ArgumentException($"{option} 옵션을 1~512 KiB로 입력하세요.");

    private static int ParagraphLength(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int length) &&
        length is >= ConversionOptions.MinimumParagraphLength and <= ConversionOptions.MaximumParagraphLength
            ? length : throw new ArgumentException("--paragraph-length는 40~4,000자입니다.");

    private static TextCleanupRules CleanupRules(string value)
    {
        if (value.Equals("all", StringComparison.OrdinalIgnoreCase))
            return TextCleanupRules.All;
        TextCleanupRules result = TextCleanupRules.None;
        foreach (string name in value.Split(',', StringSplitOptions.TrimEntries))
        {
            result |= name.ToLowerInvariant() switch
            {
                "quotes" => TextCleanupRules.NormalizeQuotes, "join" => TextCleanupRules.JoinWrappedLines,
                "dialogue" => TextCleanupRules.SplitDialogue, "trim-start" => TextCleanupRules.TrimLeadingSpaces,
                "spacing" => TextCleanupRules.NormalizeParagraphSpacing, "long" => TextCleanupRules.SplitLongParagraphs,
                _ => throw new ArgumentException($"지원하지 않는 TXT 정리 옵션입니다. ({name})")
            };
        }
        return result;
    }

    private static string ReadCss(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 64 * 1024)
            throw new ArgumentException("CSS 파일은 64 KiB 이하의 UTF-8 파일이어야 합니다.");
        using var reader = new StreamReader(input, new System.Text.UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        return reader.ReadToEnd().TrimStart('\uFEFF');
    }
}

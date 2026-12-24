using System.Text;
using NovelEpub.Cli;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

Console.OutputEncoding = new UTF8Encoding(false);
if (args is ["--version"])
{
    Console.WriteLine($"NovelEPUB.Cli v{typeof(CommandLine).Assembly.GetName().Version!.ToString(3)}");
    return 0;
}
if (args.Length == 0 || args.Contains("--help") || args.Contains("-h") || args[0] == "help")
{
    Console.WriteLine("""
        NovelEPUB.Cli
          --version
          convert [옵션] TXT...
          extract [-o 출력폴더] EPUB...
          merge --name 파일명 [옵션] TXT TXT...
          edit [--style korean|reader|whitespace | --css 파일] [--blank collapse|remove] EPUB
          cleanup [정리 옵션] TXT...

        공통    -o, --output-dir 폴더   --blank preserve|collapse|remove
                --style korean|reader|whitespace|custom   --css UTF8파일
                --indent em   --line-height 배율
        TXT     --encoding 인코딩   --file-encoding 경로=인코딩
                --title 제목   --author 저자   --language 태그   --series 시리즈   --volume 권수
                --metadata-pattern 정규식   --chapter-pattern 정규식   --chapters-off
                --cover PNG/JPEG   --cover-image-only   --ncx   --overwrite
                --target-kib KiB   --max-kib KiB   --trim-leading   --trim-trailing
        정리    --cleanup all 또는 quotes,join,dialogue,trim-start,spacing,long
                --paragraph-length 글자 수 (기본 240)
        병합    --keep-order   --no-file-headings
        """);
    return args.Length == 0 ? 2 : 0;
}

using var cancel = new CancellationTokenSource();
ConsoleCancelEventHandler stop = (_, signal) => { signal.Cancel = true; cancel.Cancel(); };
Console.CancelKeyPress += stop;
try
{
    var command = CommandLine.Parse(args);
    if (command.Command == "extract")
    {
        int failures = 0;
        foreach (string path in command.Paths)
        {
            try
            {
                Console.WriteLine(await EpubTextExporter.SaveAsync(path, command.DirectoryFor(path), token: cancel.Token));
            }
            catch (OperationCanceledException) { return 130; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                Console.Error.WriteLine($"[{Path.GetFileName(path)}] {ex.Message}");
                failures++;
            }
        }
        return failures == 0 ? 0 : 1;
    }
    if (command.Command == "cleanup")
    {
        int exitCode = 0;
        foreach (string input in command.Paths)
        {
            var options = FileOptions(command, input);
            var result = await TextCleanupExporter.SaveAsync(new(input, command.DirectoryFor(input), options),
                cancellationToken: cancel.Token);
            foreach (string warning in result.Warnings)
                Console.Error.WriteLine(warning);
            if (result.OutputPath is { } cleaned)
                Console.WriteLine(cleaned);
            else
            {
                Console.Error.WriteLine($"[{Path.GetFileName(input)}] {result.Error}");
                if (result.Status == ConversionStatus.Cancelled)
                    return 130;
                exitCode = 1;
            }
        }
        return cancel.IsCancellationRequested ? 130 : exitCode;
    }
    if (command.Command == "edit")
    {
        string path = command.Paths[0];
        var result = await new ExistingEpubEditor().EditAsync(new(path, command.DirectoryFor(path),
            command.HasBlankMode ? command.Options.BlankLines : BlankLineMode.Preserve,
            command.ApplyStyle ? command.Options : null), cancellationToken: cancel.Token);
        foreach (string warning in result.Warnings)
            Console.Error.WriteLine(warning);
        if (result.OutputPath is { } updated)
        {
            Console.WriteLine($"{updated}\t본문 {result.UpdatedDocuments}개 수정\t빈 문단 {result.RemovedBlankParagraphs}개 제거");
            return 0;
        }
        Console.Error.WriteLine(result.Error);
        return result.Status == ConversionStatus.Cancelled ? 130 : 1;
    }

    var engine = new EpubConverter();
    if (command.Command == "merge")
    {
        IEnumerable<string> paths = command.KeepOrder ? command.Paths : command.Paths.Order(NaturalFileOrder.Instance);
        var sourceMetadata = command.Metadata with { Title = null };
        var inputs = paths.Select(path => new MergeSource(path, command.Encodings.GetValueOrDefault(path),
            command.FilenamePattern?.Match(path, sourceMetadata)?.Title)).ToArray();
        var result = await engine.MergeAsync(new(inputs, command.DirectoryFor(inputs[0].Path), command.OutputName!,
            command.Options, command.Metadata, command.Cover, command.IncludeHeadings), cancellationToken: cancel.Token);
        return Report(result);
    }

    int exit = 0;
    var preserve = command.Options.Overwrite
        ? command.Paths.Select(path => EpubConverter.GetDefaultOutputPath(new(path, command.DirectoryFor(path))))
            .GroupBy(path => path, command.Encodings.Comparer).Where(group => group.Skip(1).Any())
            .Select(group => Path.GetDirectoryName(group.Key)!).ToHashSet(command.Encodings.Comparer)
        : new HashSet<string>(command.Encodings.Comparer);
    if (preserve.Count > 0)
        Console.Error.WriteLine("파일명이 겹치는 출력 폴더에서는 자동으로 번호를 붙입니다.");
    foreach (string path in command.Paths)
    {
        if (cancel.IsCancellationRequested)
            return 130;
        try
        {
            var options = FileOptions(command, path);
            string directory = command.DirectoryFor(path);
            if (preserve.Contains(directory))
                options = options with { Overwrite = false };
            var job = new ConversionJob(path, directory, options, command.MetadataFor(path), Cover: command.Cover);
            int result = Report(await engine.ConvertAsync(job, cancellationToken: cancel.Token));
            if (result == 130)
                return result;
            exit = Math.Max(exit, result);
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine($"[{Path.GetFileName(path)}] {ex.Message}");
            exit = 1;
        }
    }
    return cancel.IsCancellationRequested ? 130 : exit;
}
catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or DecoderFallbackException or InvalidDataException)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
finally { Console.CancelKeyPress -= stop; }

static ConversionOptions FileOptions(CommandLine command, string path) =>
    command.Encodings.TryGetValue(path, out string? encoding)
        ? command.Options with { EncodingName = encoding } : command.Options;

static int Report(ConversionResult result)
{
    foreach (var input in result.SourceEncodings)
        Console.Error.WriteLine($"{Path.GetFileName(input.Path)} · {input.Encoding.EncodingName ?? "인코딩 확인 필요"}");
    foreach (var warning in result.Warnings)
        Console.Error.WriteLine(warning);
    if (result.OutputPath is { } file)
    {
        Console.WriteLine($"{file}\t본문 {result.PartCount}개\t챕터 {result.ChapterCount}개");
        return 0;
    }
    Console.Error.WriteLine(result.Error);
    return result.Status == ConversionStatus.Cancelled ? 130 : 1;
}

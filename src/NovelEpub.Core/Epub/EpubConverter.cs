using System.Diagnostics;
using System.Xml;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;
using NovelEpub.Core.Parsing;

namespace NovelEpub.Core.Epub;

public sealed class EpubConverter
{
    public static string GetEffectiveStylesheet(ConversionOptions options)
    {
        using var stream = new MemoryStream();
        CssBuilder.Write(stream, options);
        return EpubFormat.Utf8.GetString(stream.ToArray());
    }

    public static string GetDefaultOutputPath(ConversionJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return OutputFile.DefaultPath(Path.GetFullPath(job.OutputDirectory), Path.GetFullPath(job.InputPath));
    }

    public Task<ConversionResult> ConvertAsync(
        ConversionJob job,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Task.Run(() => Convert([new(job.InputPath, Chapters: job.Chapters)], job.OutputDirectory, null,
            job.Options, job.Metadata, job.Cover, false, progress, cancellationToken));
    }

    public Task<ConversionResult> MergeAsync(MergeJob job, IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(job.OutputName);
        var snapshot = job.Sources.ToArray();
        return Task.Run(() => Convert(snapshot, job.OutputDirectory, job.OutputName, job.Options, job.Metadata,
            job.Cover, job.IncludeFileHeadings, progress, cancellationToken));
    }

    private static ConversionResult Convert(IReadOnlyList<MergeSource> sources, string outputDirectory,
        string? mergedName, ConversionOptions? requestedOptions, BookMetadata? requestedMetadata,
        CoverOptions? requestedCover, bool fileHeadings, IProgress<ConversionProgress>? progress, CancellationToken token)
    {
        var options = requestedOptions ?? new();
        var warnings = new List<string>();
        int omittedWarnings = 0;
        string? error = null, outputPath = null, tempPath = null;
        long inputBytes = 0, outputBytes = 0;
        EncodingDetectionResult? encoding = null;
        var encodings = new List<SourceEncoding>();
        ContentIndex? content = null;
        var status = ConversionStatus.Failed;
        var stage = ConversionStage.DetectingEncoding;
        long previousReport = 0;
        long maxBytesRead = 0;

        void Warn(string message)
        {
            if (warnings.Count < 100) warnings.Add(message);
            else omittedWarnings++;
        }

        void Report(long bytes, bool force = false)
        {
            if (progress is null)
                return;
            maxBytesRead = Math.Max(maxBytesRead, bytes);
            if (!force && Stopwatch.GetElapsedTime(previousReport) < TimeSpan.FromMilliseconds(150))
                return;
            previousReport = Stopwatch.GetTimestamp();
            progress.Report(new(stage, maxBytesRead, inputBytes));
        }

        void Begin(ConversionStage next, long bytes = 0)
        {
            stage = next;
            maxBytesRead = 0;
            Report(bytes, force: true);
        }

        try
        {
            token.ThrowIfCancellationRequested();
            ValidateOptions(options);
            if (sources.Count < (mergedName is null ? 1 : 2))
                throw new ArgumentException("병합할 TXT 파일을 두 개 이상 지정하세요.");
            string directory = Path.GetFullPath(outputDirectory);
            var inputs = new List<TxtInput>(sources.Count);
            var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var source in sources)
            {
                token.ThrowIfCancellationRequested();
                var input = TxtInput.Inspect(source);
                if (!seen.Add(input.Path))
                    throw new ArgumentException($"같은 TXT 파일을 두 번 병합할 수 없습니다. ({input.Filename})");
                inputs.Add(input);
                inputBytes += input.Size;
            }
            string outputName = mergedName is null ? inputs[0].Path : MergeOutputName(mergedName);
            var metadata = ResolveMetadata(requestedMetadata, Path.GetFileNameWithoutExtension(outputName));
            var cover = requestedCover is null ? null : CoverImage.Read(requestedCover);
            string identifier = $"urn:uuid:{Guid.NewGuid():D}";

            Begin(ConversionStage.DetectingEncoding);
            var analyzed = new List<(TxtInput Input, EncodingDetector.Detection Detection)>(inputs.Count);
            long scanned = 0;
            foreach (var input in inputs)
            {
                using var stream = input.Open();
                string prefix = inputs.Count > 1 ? $"[{input.Filename}] " : string.Empty;
                var detection = EncodingDetector.Detect(stream, input.Source.EncodingName ?? options.EncodingName, token,
                    bytes => Report(scanned + bytes));
                encodings.Add(new(input.Path, detection.Result));
                if (inputs.Count == 1)
                    encoding = detection.Result;
                if (detection.Encoding is null)
                    throw new InvalidDataException(prefix + detection.Result.Message);
                if (detection.Result.Message is { } warning)
                    Warn(prefix + warning);
                if (detection.Encoding.CodePage == 51949)
                {
                    try { EncodingDetector.ValidateEucKr(stream, token); }
                    catch (InvalidDataException ex) when (prefix.Length != 0)
                    {
                        throw new InvalidDataException(prefix + ex.Message, ex);
                    }
                }
                analyzed.Add((input, detection));
                scanned += input.Size;
                Report(scanned);
            }

            string ownTemp = Path.Combine(directory, $".novel-{Guid.NewGuid():N}.tmp");
            Directory.CreateDirectory(directory);
            Begin(ConversionStage.Converting);
            token.ThrowIfCancellationRequested();
            using (var temp = new FileStream(ownTemp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                tempPath = ownTemp;
                using (var zip = new ZipPackageWriter(temp))
                using (var xhtml = new XhtmlWriter(metadata.Title!, metadata.Language))
                {
                    zip.WriteContainer();
                    var blocks = TxtInput.Read(analyzed, options, fileHeadings, Warn, bytes => Report(bytes), token);
                    content = new ContentSplitter(options, xhtml, zip, Warn, token).Write(blocks);
                    CssBuilder.Write(zip, options);
                    NavigationWriter.Write(zip, content, metadata.Language, token);
                    if (options.IncludeNcx)
                        NcxWriter.Write(zip, content, metadata, identifier, token);
                    cover?.Write(zip, metadata);
                    PackageWriter.Write(zip, content, metadata, identifier, cover, options.IncludeNcx, token);
                }
                outputBytes = temp.Length;
                if (outputBytes > uint.MaxValue || content.PartCount > ushort.MaxValue - 5)
                    Warn("출력에 ZIP64가 필요할 수 있어 일부 리더에서 열리지 않을 수 있습니다.");

                Begin(ConversionStage.Validating, inputBytes);
                PackageValidator.Validate(temp, options.MaxXhtmlBytes, token);
            }

            foreach (var input in inputs)
            {
                token.ThrowIfCancellationRequested();
                using var unchanged = input.Open();
            }

            outputPath = OutputFile.Commit(tempPath, directory, outputName, options.Overwrite, token);
            tempPath = null;
            status = ConversionStatus.Succeeded;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            status = ConversionStatus.Cancelled;
            error = "변환을 취소했습니다.";
        }
        catch (UnauthorizedAccessException ex) { error = $"파일이나 폴더의 접근 권한을 확인하세요. {ex.Message}"; }
        catch (PathTooLongException ex) { error = $"원본 또는 출력 경로가 너무 깁니다. {ex.Message}"; }
        catch (FileNotFoundException ex) { error = $"원본 또는 작업 파일을 찾을 수 없습니다. {ex.Message}"; }
        catch (DirectoryNotFoundException ex) { error = $"폴더를 찾을 수 없습니다. {ex.Message}"; }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xFFFF) is 39 or 112)
        {
            error = $"출력 드라이브에 공간이 부족합니다. {ex.Message}";
        }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xFFFF) is 32 or 33)
        {
            error = $"다른 프로그램에서 사용 중인 파일입니다. {ex.Message}";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or XmlException or NotSupportedException)
        {
            error = ex.Message;
        }
        finally
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add($"임시 파일을 지우지 못했습니다. ({tempPath}) {ex.Message}");
                }
            }
        }

        if (omittedWarnings > 0)
            warnings.Add($"추가 경고 {omittedWarnings:N0}개가 있습니다.");
        if (status == ConversionStatus.Succeeded)
            Begin(ConversionStage.Completed, inputBytes);
        return new(status, outputPath, error, encoding, warnings.AsReadOnly(), inputBytes,
            status == ConversionStatus.Succeeded ? outputBytes : 0, content?.PartCount ?? 0, content?.ChapterCount ?? 0)
        {
            SourceEncodings = encodings.AsReadOnly()
        };
    }

    private static string MergeOutputName(string value)
    {
        string name = value.Trim();
        if (name.EndsWith(".epub", StringComparison.OrdinalIgnoreCase))
            name = name[..^5];
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\']) >= 0)
            throw new ArgumentException("병합 파일 이름은 폴더 없이 입력하세요.");
        return name + ".txt";
    }

    internal static void ValidateOptions(ConversionOptions options)
    {
        Parsing.TextCleaner.Validate(options);
        if (!Enum.IsDefined(options.BlankLines) || !Enum.IsDefined(options.Chapters) || !Enum.IsDefined(options.Style))
            throw new ArgumentException("빈 줄, 챕터 또는 스타일 옵션이 올바르지 않습니다.");
        if (options.ParagraphIndentEm is < 0 or > 4 || options.LineHeight is < 1 or > 3)
            throw new ArgumentException("들여쓰기는 0~4 em, 줄 간격은 1~3 범위로 설정하세요.");
        if (options.Style == StylePreset.Custom)
            CustomStylesheet.Validate(CustomStylesheet.GetEffectiveCss(options.CustomCss));
        if (options.TargetXhtmlBytes <= 0 || options.TargetXhtmlBytes > options.MaxXhtmlBytes ||
            options.MaxXhtmlBytes > 512 * 1024)
        {
            throw new ArgumentException("XHTML 목표와 상한은 0보다 커야 하며, 상한은 512 KiB 이하여야 합니다.");
        }
    }

    private static BookMetadata ResolveMetadata(BookMetadata? supplied, string filename)
    {
        var metadata = supplied ?? new();
        string title = string.IsNullOrWhiteSpace(metadata.Title) ? filename : metadata.Title;
        if (string.IsNullOrWhiteSpace(title))
            title = "본문";
        string[] tags = (metadata.Language ?? string.Empty).Split('-');
        bool validPrimary = tags[0].Length is >= 2 and <= 8 ||
            (tags.Length > 1 && tags[0].Equals("x", StringComparison.OrdinalIgnoreCase)) ||
            (tags.Length > 1 && tags[0].Equals("i", StringComparison.OrdinalIgnoreCase));
        if (!validPrimary || !tags[0].All(char.IsAsciiLetter) ||
            tags.Skip(1).Any(tag => tag.Length is < 1 or > 8 || !tag.All(char.IsAsciiLetterOrDigit)) ||
            (tags.Length > 1 && tags[^1].Length == 1 && !tags[0].Equals("x", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("책 언어를 올바른 BCP 47 태그로 입력하세요. (예: ko, ko-KR)");
        }
        try
        {
            XmlConvert.VerifyXmlChars(title);
            if (metadata.Author is not null)
                XmlConvert.VerifyXmlChars(metadata.Author);
            if (metadata.Series is not null)
                XmlConvert.VerifyXmlChars(metadata.Series);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("책 제목, 저자 또는 시리즈에 XML 1.0에서 허용되지 않는 문자가 있습니다.", ex);
        }
        string? series = string.IsNullOrWhiteSpace(metadata.Series) ? null : metadata.Series.Trim();
        if (metadata.Volume is <= 0 || (metadata.Volume is not null && series is null))
            throw new ArgumentException("권수를 지정하려면 시리즈 이름과 양수인 권수가 필요합니다.");
        return metadata with { Title = title, Series = series };
    }
}

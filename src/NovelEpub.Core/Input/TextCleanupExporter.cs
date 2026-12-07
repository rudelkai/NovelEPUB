using System.Diagnostics;
using System.Text;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;
using NovelEpub.Core.Parsing;

namespace NovelEpub.Core.Input;

public sealed record TextCleanupJob(string InputPath, string OutputDirectory, ConversionOptions Options,
    ChapterOverrides? Chapters = null);

public sealed record TextCleanupResult(ConversionStatus Status, string? OutputPath, string? Error,
    EncodingDetectionResult? Encoding, IReadOnlyList<string> Warnings);

public static class TextCleanupExporter
{
    public static Task<TextCleanupResult> SaveAsync(TextCleanupJob job, IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Task.Run(() => Save(job, progress, cancellationToken));
    }

    private static TextCleanupResult Save(TextCleanupJob job, IProgress<ConversionProgress>? progress, CancellationToken token)
    {
        string? temp = null;
        var warnings = new List<string>();
        EncodingDetectionResult? encoding = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var options = job.Options;
            TextCleaner.Validate(options);
            if (!Enum.IsDefined(options.BlankLines))
                throw new ArgumentException("빈 줄 처리 값이 올바르지 않습니다.");
            var input = TxtInput.Inspect(new(job.InputPath, Chapters: job.Chapters));
            string directory = Path.GetFullPath(job.OutputDirectory);
            progress?.Report(new(ConversionStage.DetectingEncoding, 0, input.Size));
            EncodingDetector.Detection detection;
            using (var stream = input.Open())
            {
                detection = EncodingDetector.Detect(stream, options.EncodingName, token);
                encoding = detection.Result;
                if (detection.Encoding is null)
                    throw new InvalidDataException(encoding.Message);
                if (encoding.Message is { } message) warnings.Add(message);
                if (detection.Encoding.CodePage == 51949)
                    EncodingDetector.ValidateEucKr(stream, token);
            }

            Directory.CreateDirectory(directory);
            string pending = Path.Combine(directory, $".novel-{Guid.NewGuid():N}.tmp");
            progress?.Report(new(ConversionStage.Converting, 0, input.Size));
            long lastProgress = Stopwatch.GetTimestamp();
            void Report(long bytes)
            {
                if (progress is not null && Stopwatch.GetElapsedTime(lastProgress) >= TimeSpan.FromMilliseconds(150))
                {
                    progress.Report(new(ConversionStage.Converting, bytes, input.Size));
                    lastProgress = Stopwatch.GetTimestamp();
                }
            }

            using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temp = pending;
                using var writer = new StreamWriter(output, new UTF8Encoding(false, true)) { NewLine = "\n" };
                foreach (var block in TxtInput.Read([(input, detection)], options, false,
                    warning => { if (warnings.Count < 100) warnings.Add(warning); }, Report, token))
                {
                    token.ThrowIfCancellationRequested();
                    writer.WriteLine(block.Kind == TextBlockKind.BlankLine ? string.Empty : block.Text);
                }
            }

            string name = Path.GetFileNameWithoutExtension(input.Path) + " - 정리.txt";
            using var unchanged = input.Open();
            string saved = OutputFile.Commit(pending, directory, name, overwrite: false, token, extension: ".txt");
            temp = null;
            progress?.Report(new(ConversionStage.Completed, input.Size, input.Size));
            return new(ConversionStatus.Succeeded, saved, null, encoding, warnings.AsReadOnly());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(ConversionStatus.Cancelled, null, "TXT 정리를 취소했습니다.", encoding, warnings.AsReadOnly());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return new(ConversionStatus.Failed, null, ex.Message, encoding, warnings.AsReadOnly());
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add($"정리 작업의 임시 파일을 지우지 못했습니다. ({temp}) {ex.Message}");
                }
            }
        }
    }
}

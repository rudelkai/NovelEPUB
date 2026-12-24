using System.Security.Cryptography;
using System.Text.Json;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;
using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal enum BookDeletionMode { Ask, RecordsOnly, RecordsAndFiles }

internal sealed record AppSettings
{
    public ConversionOptions Conversion { get; init; } = new();
    public string OutputDirectory { get; init; } = string.Empty;
    public bool UseSourceFolder { get; init; }
    public bool RecursiveFolders { get; init; }
    public int Parallelism { get; init; } = 1;
    public string? FilenamePattern { get; init; }
    public string? LibraryRoot { get; init; }
    public bool LegacyLibraryMigrated { get; init; }
    public SourceStorage SourceStorageMode { get; init; }
    public BookDeletionMode DeletionMode { get; init; } = BookDeletionMode.Ask;
    public bool CoverView { get; init; }
    public WindowPlacement? LibraryWindow { get; init; }
    public ReaderPreferences Reader { get; init; } = new();
}

internal sealed class SettingsStore(string directory)
{
    private const int SchemaVersion = 1;
    private const int MaxFileBytes = 128 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    private string PathToSettings => Path.Combine(directory, "settings.json");
    internal string FilePath => PathToSettings;
    internal static string DefaultLibraryRoot(string executablePath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executablePath))!, "NovelEPUB Library");

    internal SettingsStore() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovelEpub"))
    {
    }

    internal (BookLibrary Library, AppSettings Settings) OpenLibrary(AppSettings settings, string defaultRoot, string legacyDefaultRoot)
    {
        string root = settings.LibraryRoot ?? defaultRoot;
        string legacyDatabase = Path.Combine(directory, BookLibrary.DatabaseFileName);
        if (!settings.LegacyLibraryMigrated && File.Exists(legacyDatabase))
        {
            if (!File.Exists(Path.Combine(root, BookLibrary.DatabaseFileName)))
                BookLibrary.MigrateLegacyAsync(legacyDatabase, settings.LibraryRoot ?? legacyDefaultRoot, root)
                    .GetAwaiter().GetResult();
            settings = settings with { LegacyLibraryMigrated = true };
            Save(settings);
        }
        return (new BookLibrary(root), settings);
    }

    internal (AppSettings Settings, string? Notice) Load()
    {
        try
        {
            using var gate = Enter();
            if (!File.Exists(PathToSettings))
                return (new(), null);

            try
            {
                using var stream = new FileStream(PathToSettings, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length > MaxFileBytes)
                    throw new InvalidDataException("설정 파일 크기가 한도를 초과합니다.");
                var stored = JsonSerializer.Deserialize<SettingsFile>(stream, Json);
                if (stored?.SchemaVersion != SchemaVersion || stored.Settings is null)
                    throw new InvalidDataException("설정 파일 버전 또는 구조를 확인할 수 없습니다.");
                if(stored.Settings.Reader?.Valid()!=true)
                {
                    var recovered=stored.Settings with { Reader=new() };
                    Validate(recovered);
                    return (recovered,"읽기 설정에 유효하지 않은 값이 있어 독서 환경만 기본값으로 복구했습니다.");
                }
                Validate(stored.Settings);
                return (stored.Settings, null);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
            {
                string backup = Path.Combine(directory, $"settings.{DateTime.Now:yyyyMMdd-HHmmss}.{Guid.NewGuid():N}.bak");
                try
                {
                    File.Move(PathToSettings, backup);
                    return (new(), $"설정을 기본값으로 복구했습니다. 백업: {backup}");
                }
                catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException)
                {
                    return (new(), $"기본 설정으로 시작했습니다. 손상된 설정을 백업하지 못했습니다. {backupError.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            return (new(), $"설정 파일에 접근할 수 없어 기본값으로 시작했습니다. {ex.Message}");
        }
    }

    internal void Save(AppSettings settings)
    {
        Validate(settings);
        // Serialize first so a failure preserves both the active file and any recovery backups.
        var data = JsonSerializer.SerializeToUtf8Bytes(new SettingsFile(SchemaVersion, settings), Json);
        if (data.Length > MaxFileBytes)
            throw new InvalidDataException("저장할 설정의 크기가 한도를 초과합니다.");
        using var gate = Enter();
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
        bool ownsTemp = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, PathToSettings, overwrite: true);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
                File.Delete(temp);
        }
    }

    internal static void Validate(AppSettings settings)
    {
        var conversion = settings.Conversion;
        if (settings.Reader?.Valid()!=true || conversion is null || settings.OutputDirectory is null || settings.Parallelism is < 1 or > 4 ||
            !Enum.IsDefined(settings.SourceStorageMode) || !Enum.IsDefined(settings.DeletionMode) ||
            (conversion.Cleanup & ~TextCleanupRules.All) != TextCleanupRules.None ||
            conversion.ParagraphLength is < ConversionOptions.MinimumParagraphLength or > ConversionOptions.MaximumParagraphLength ||
            !OptionPanel.Encodings.Any(item => item.Value == conversion.EncodingName) ||
            !Enum.IsDefined(conversion.BlankLines) || !Enum.IsDefined(conversion.Chapters) ||
            !Enum.IsDefined(conversion.Style) ||
            !OptionPanel.Indents.Any(item => item.Value == conversion.ParagraphIndentEm) ||
            !OptionPanel.LineHeights.Any(item => item.Value == conversion.LineHeight) ||
            conversion.TargetXhtmlBytes < 1024 || conversion.MaxXhtmlBytes > 512 * 1024 ||
            conversion.TargetXhtmlBytes > conversion.MaxXhtmlBytes ||
            conversion.TargetXhtmlBytes % 1024 != 0 || conversion.MaxXhtmlBytes % 1024 != 0)
        {
            throw new InvalidDataException("설정 값이 유효한 범위를 벗어났습니다.");
        }

        if (conversion.Chapters == ChapterMode.Regex)
        {
            if (string.IsNullOrWhiteSpace(conversion.ChapterPattern))
                throw new ArgumentException("챕터를 찾을 정규식을 입력하세요.");
            _ = new System.Text.RegularExpressions.Regex(conversion.ChapterPattern,
                System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }
        if (conversion.Style == StylePreset.Custom)
            CustomStylesheet.Validate(CustomStylesheet.GetEffectiveCss(conversion.CustomCss));
        if (settings.FilenamePattern is { Length: > 0 } pattern)
            _ = new NovelEpub.Core.Input.FilenameMetadataPattern(pattern);
    }

    private SettingsLock Enter()
    {
        string normalized = Path.GetFullPath(directory).ToUpperInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized)));
        return new SettingsLock($"Local\\NovelEpub.Settings.{hash}");
    }

    private sealed record SettingsFile(int SchemaVersion, AppSettings? Settings);

    private sealed class SettingsLock : IDisposable
    {
        private readonly Mutex mutex;

        internal SettingsLock(string name)
        {
            mutex = new Mutex(false, name);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(2)))
                    throw new TimeoutException("다른 NovelEPUB 창에서 설정을 사용 중입니다.");
            }
            catch (AbandonedMutexException) { }
            catch
            {
                mutex.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}

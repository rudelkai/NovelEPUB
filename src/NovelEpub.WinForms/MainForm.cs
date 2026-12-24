using System.ComponentModel;
using System.Diagnostics;
using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

public partial class MainForm : Form
{
    private readonly SettingsStore settings;
    private readonly Dictionary<string, DataGridViewRow> known = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource lifetime = new();
    private readonly ToolTip tooltips = new();
    private CancellationTokenSource? batch;
    private bool scanning;
    private bool closeWhenDone;
    private bool disposedResources;
    private bool recoveryUsesSource;
    private string[] abandoned = [];
    private int recoveryVersion;

    public MainForm() : this(new SettingsStore()) { }

    internal MainForm(SettingsStore settings)
    {
        this.settings = settings;
        InitializeComponent();
        Text = $"{Ui.AppTitle} — TXT → EPUB";
        var saved = settings.Load();
        options.Apply(saved.Settings);
        filenamePattern = saved.Settings.FilenamePattern;
        recoveryUsesSource = options.UseSourceFolder;
        output.Text = saved.Settings.OutputDirectory;
        if (saved.Notice is { } notice)
        {
            SetStatus(notice);
            WriteLog(notice);
        }

        addFiles.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog
            {
                Title = "TXT 소설 추가", Filter = "텍스트 소설 (*.txt)|*.txt", Multiselect = true,
                CheckFileExists = true, RestoreDirectory = true
            };
            if (picker.ShowDialog(this) == DialogResult.OK)
                await AddAsync(picker.FileNames);
        };
        addFolder.Click += async (_, _) =>
        {
            using var picker = new FolderBrowserDialog { Description = "TXT를 찾을 폴더 선택", UseDescriptionForTitle = true };
            if (picker.ShowDialog(this) == DialogResult.OK)
                await AddAsync([picker.SelectedPath]);
        };
        remove.Click += (_, _) => RemoveSelected();
        clear.Click += (_, _) =>
        {
            files.Rows.Clear();
            known.Clear();
            ListChanged("변환 목록을 비웠습니다.");
        };
        files.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete && remove.Enabled)
            {
                RemoveSelected();
                e.Handled = true;
            }
        };
        files.SelectionChanged += (_, _) =>
        {
            preferAdditionalOutput = false;
            UpdateActions();
            UpdateBars();
            RequestPreview();
        };
        files.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && metadata.Enabled) EditMetadata(); };
        metadata.Click += (_, _) => EditMetadata();
        editChapter.Click += (_, _) => EditChapter();
        chapterList.DoubleClick += (_, _) => { if (editChapter.Enabled) EditChapter(); };
        options.OptionsChanged += (_, _) =>
        {
            UpdateActions();
            RequestPreview();
            if (IsHandleCreated && recoveryUsesSource != options.UseSourceFolder)
            {
                recoveryUsesSource = options.UseSourceFolder;
                _ = CheckRecoveryAsync();
            }
        };
        options.CleanupEdited += (_, _) => previewTabs.SelectedTab = cleanupCompare;
        previewTabs.SelectedIndexChanged += (_, _) =>
        {
            previewInfo.Visible = previewTabs.SelectedTab != cleanupCompare;
            _ = ReadComparisonAsync();
        };
        saveSettings.Click += (_, _) => SaveSettings();
        chooseOutput.Click += (_, _) => ChooseOutput();
        openOutput.Click += (_, _) => OpenShell(CurrentOutput(), false);
        openBook.Click += (_, _) => OpenShell(BookToOpen, true);
        output.Leave += (_, _) => _ = CheckRecoveryAsync();
        cleanup.Click += async (_, _) => await CleanUpAsync();
        convert.Click += async (_, _) => await StartBatchAsync();
        cancel.Click += (_, _) => CancelBatch();
        previewTimer.Tick += async (_, _) => await ReadPreviewAsync();
        WireAdditionalFunctions();
        foreach (var surface in new Control[] { this, files })
        {
            surface.DragEnter += DragPaths;
            surface.DragOver += DragPaths;
            surface.DragDrop += async (_, e) =>
            {
                if (batch is null && !scanning && e.Data?.GetData(DataFormats.FileDrop) is string[] paths)
                    await AddAsync(paths);
            };
        }
        UpdateActions();
    }

    private FileEntry? SelectedEntry => files.CurrentRow is { Selected: true, Tag: FileEntry entry } ? entry :
        files.SelectedRows.Count == 1 ? files.SelectedRows[0].Tag as FileEntry : null;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        workspace.Panel1MinSize = LogicalToDeviceUnits(130);
        workspace.Panel2MinSize = LogicalToDeviceUnits(170);
        workspace.SplitterDistance = Math.Max(workspace.Panel1MinSize, (int)(workspace.Height * 0.29));
        details.Panel1MinSize = LogicalToDeviceUnits(255);
        details.Panel2MinSize = LogicalToDeviceUnits(305);
        details.SplitterDistance = Math.Min(details.Width / 2, details.Width - details.SplitterWidth - details.Panel2MinSize);
        _ = CheckRecoveryAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowCaption.Apply(Handle);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (batch is not null)
        {
            e.Cancel = true;
            closeWhenDone = true;
            CancelBatch();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposedResources)
        {
            disposedResources = true;
            lifetime.Cancel();
            previewTimer.Dispose();
            previewRequest?.Cancel();
            tooltips.Dispose();
            extraMenu.Dispose();
            lifetime.Dispose();
            appIcon?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void DragPaths(object? sender, DragEventArgs e) =>
        e.Effect = batch is null && !scanning && e.Data?.GetDataPresent(DataFormats.FileDrop) == true
            ? DragDropEffects.Copy : DragDropEffects.None;

    private async Task AddAsync(string[] paths)
    {
        if (scanning || batch is not null)
            return;
        var token = lifetime.Token;
        bool recursive = options.RecursiveFolders;
        scanning = true;
        SetStatus("TXT 파일을 확인하는 중…");
        UpdateActions();
        try
        {
            var discovery = await Task.Run(() => FileDiscovery.Find(paths, recursive, token), token);
            if (IsDisposed)
                return;
            int added = 0, duplicates = 0;
            files.SuspendLayout();
            try
            {
                foreach (var entry in discovery.Files)
                {
                    if (known.ContainsKey(entry.Path))
                    {
                        duplicates++;
                        WriteLog($"건너뜀 · 목록에 이미 있는 파일 · {entry.Path}");
                        continue;
                    }
                    string name = Path.GetFileName(entry.Path);
                    int index = files.Rows.Add(name, "자동", SizeText(entry.Length), Path.GetFileNameWithoutExtension(entry.Path),
                        string.Empty, "대기", string.Empty);
                    var row = files.Rows[index];
                    row.Tag = entry;
                    row.Cells[0].ToolTipText = entry.Path;
                    known.Add(entry.Path, row);
                    added++;
                }
            }
            finally
            {
                files.ResumeLayout();
            }
            foreach (string notice in discovery.Notices)
                WriteLog(notice);
            string summary = $"파일 {added:N0}개 추가";
            if (duplicates + discovery.Notices.Count > 0)
                summary += $" · 중복 {duplicates:N0}개 · 확인 사항 {discovery.Notices.Count:N0}개";
            ListChanged(summary);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            scanning = false;
            if (!IsDisposed)
                UpdateActions();
        }
    }

    private void RemoveSelected()
    {
        if (batch is not null || scanning)
            return;
        var rows = files.SelectedRows.Cast<DataGridViewRow>().ToArray();
        foreach (var row in rows)
        {
            if (row.Tag is FileEntry entry)
                known.Remove(entry.Path);
            files.Rows.Remove(row);
        }
        ListChanged($"파일 {rows.Length:N0}개를 목록에서 제거했습니다.");
    }

    private void ListChanged(string message)
    {
        SetStatus(message);
        UpdateActions();
        RequestPreview();
        _ = CheckRecoveryAsync();
    }

    private void EditMetadata()
    {
        if (SelectedEntry is not { } entry || batch is not null)
            return;
        using var dialog = new MetadataForm(entry);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        entry.Metadata = dialog.Metadata;
        entry.EncodingOverride = dialog.EncodingOverride;
        entry.Cover = dialog.Cover;
        var row = known[entry.Path];
        row.Cells[1].Value = entry.EncodingOverride?.ToUpperInvariant() ?? "공통 설정";
        SetMetadataCells(entry, row);
        MarkEdited(row);
        RequestPreview();
    }

    private static void SetMetadataCells(FileEntry entry, DataGridViewRow row)
    {
        if (entry.Metadata is null)
            return;
        row.Cells[3].Value = string.IsNullOrWhiteSpace(entry.Metadata.Title)
            ? Path.GetFileNameWithoutExtension(entry.Path) : entry.Metadata.Title;
        row.Cells[4].Value = entry.Metadata.Author;
        row.Cells[3].ToolTipText = string.Join(" · ", new[] { entry.Metadata.Title, entry.Metadata.Series,
            entry.Metadata.Volume?.ToString(), entry.Cover is null ? null : "표지 포함" }.Where(value => !string.IsNullOrEmpty(value)));
    }

    private void EditChapter()
    {
        if (SelectedEntry is not { } entry || batch is not null)
            return;
        long? selected = chapterList.SelectedItems.Count > 0 ? chapterList.SelectedItems[0].Tag as long? : null;
        bool? rule = selected is { } line && entry.ChapterEdits.TryGetValue(line, out bool decision) ? decision : null;
        using var dialog = new ChapterEditForm(selected ?? 1, rule, preferInclude: selected is null);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        if (dialog.Decision is { } value)
            entry.ChapterEdits[dialog.Line] = value;
        else
            entry.ChapterEdits.Remove(dialog.Line);
        MarkEdited(known[entry.Path]);
        RequestPreview();
    }

    private static void MarkEdited(DataGridViewRow row)
    {
        row.Cells[5].Value = "대기";
        row.Cells[6].Value = string.Empty;
        row.Cells[6].ToolTipText = string.Empty;
    }

    private void ChooseOutput()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "EPUB 출력 폴더 선택", UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(output.Text) ? output.Text : string.Empty
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            output.Text = dialog.SelectedPath;
            _ = CheckRecoveryAsync();
        }
    }

    private AppSettings ReadSettings() => new()
    {
        Conversion = options.Read(), OutputDirectory = output.Text.Trim(), Parallelism = options.Parallelism,
        UseSourceFolder = options.UseSourceFolder, RecursiveFolders = options.RecursiveFolders, FilenamePattern = filenamePattern
    };

    private void SaveSettings()
    {
        try
        {
            var current = settings.Load().Settings;
            settings.Save(ReadSettings() with
            {
                LibraryRoot = current.LibraryRoot, LegacyLibraryMigrated = current.LegacyLibraryMigrated,
                SourceStorageMode = current.SourceStorageMode, DeletionMode = current.DeletionMode,
                CoverView = current.CoverView, LibraryWindow = current.LibraryWindow, Reader = current.Reader
            });
            SetStatus("설정을 저장했습니다.");
            WriteLog("설정 저장 완료");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or TimeoutException)
        {
            ReportError($"설정을 저장하지 못했습니다. {ex.Message}");
        }
    }

    private string? CurrentOutput() => options.UseSourceFolder
        ? SelectedEntry is { } entry ? Path.GetDirectoryName(entry.Path) : null
        : output.Text.Trim();

    private void OpenShell(string? path, bool file)
    {
        if (string.IsNullOrWhiteSpace(path) || !(file ? File.Exists(path) : Directory.Exists(path)))
        {
            ReportError(file ? "열 수 있는 EPUB 파일이 없습니다." : "열 수 있는 출력 폴더가 없습니다.");
            return;
        }
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath(path)) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
        {
            ReportError($"Windows에서 열지 못했습니다. {ex.Message}");
        }
    }

    private void UpdateActions()
    {
        bool idle = batch is null;
        bool editable = idle && !scanning;
        bool singleSelected = files.SelectedRows.Count == 1;
        addFiles.Enabled = addFolder.Enabled = editable;
        remove.Enabled = editable && files.SelectedRows.Count > 0;
        clear.Enabled = convert.Enabled = editable && files.Rows.Count > 0;
        metadata.Enabled = editChapter.Enabled = editable && singleSelected;
        saveSettings.Enabled = options.Enabled = idle;
        extraFunctions.Enabled = editable;
        output.Enabled = chooseOutput.Enabled = idle && !options.UseSourceFolder;
        openBook.Enabled = BookToOpen is not null;
        cancel.Enabled = !idle && batch?.IsCancellationRequested == false;
        cleanup.Enabled = editable;
    }

    private async Task CheckRecoveryAsync()
    {
        if (IsDisposed || batch is not null)
            return;
        int version = ++recoveryVersion;
        var paths = options.UseSourceFolder
            ? known.Keys.Select(Path.GetDirectoryName).Where(path => path is not null).Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : string.IsNullOrWhiteSpace(output.Text) ? [] : [output.Text.Trim()];
        var result = await Task.Run(() =>
        {
            var found = new List<string>();
            var warnings = new List<string>();
            foreach (var folder in paths)
            {
                try { found.AddRange(TempRecovery.Find(Path.GetFullPath(folder))); }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    warnings.Add($"임시 파일을 확인하지 못했습니다. {ex.Message}");
                }
            }
            return (Paths: found.ToArray(), Warnings: warnings);
        });
        if (IsDisposed || version != recoveryVersion || batch is not null)
            return;
        foreach (string warning in result.Warnings)
            WriteLog(warning);
        abandoned = result.Paths;
        cleanup.Visible = abandoned.Length > 0;
        if (abandoned.Length > 0)
        {
            cleanup.Text = $"임시 파일 정리 ({abandoned.Length:N0})";
            tooltips.SetToolTip(cleanup, "이전 변환에서 남은 임시 파일을 확인하고 삭제할 수 있습니다.");
        }
    }

    private async Task CleanUpAsync()
    {
        var paths = abandoned;
        if (paths.Length == 0 || MessageBox.Show(this, $"이전 변환의 임시 파일 {paths.Length:N0}개를 삭제할까요?",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        cleanup.Enabled = false;
        int removed = await Task.Run(() => paths.Count(TempRecovery.Delete));
        if (IsDisposed)
            return;
        string message = $"임시 파일 {removed:N0}개를 정리했습니다. · 유지 {paths.Length - removed:N0}개";
        SetStatus(message);
        WriteLog(message);
        UpdateActions();
        await CheckRecoveryAsync();
    }

    private void SetStatus(string message)
    {
        status.Text = $"{files.Rows.Count:N0}개 파일 · {message}";
        tooltips.SetToolTip(status, status.Text);
    }

    private void ReportError(string message)
    {
        SetStatus(message);
        WriteLog(message);
        previewTabs.SelectedIndex = 3;
    }

    private void WriteLog(string message)
    {
        if (log.TextLength > 100_000)
        {
            log.Select(0, 25_000);
            log.SelectedText = string.Empty;
        }
        log.AppendText($"{DateTime.Now:HH:mm:ss}  {message}\n");
        log.Select(log.TextLength, 0);
        log.ScrollToCaret();
    }

    private static string SizeText(long size) => size switch
    {
        >= 1024 * 1024 => $"{size / (1024d * 1024):0.##} MiB",
        >= 1024 => $"{size / 1024d:0.##} KiB",
        _ => $"{size:N0} B"
    };
}

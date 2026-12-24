using NovelEpub.Core.Epub;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

partial class MainForm
{
    private readonly ContextMenuStrip extraMenu = new();
    private string? filenamePattern;
    private string? lastAdditionalOutput;
    private bool preferAdditionalOutput;
    private int? specialProgress;

    private string? BookToOpen => preferAdditionalOutput ? lastAdditionalOutput : SelectedEntry?.OutputPath ?? lastAdditionalOutput;

    private void WireAdditionalFunctions()
    {
        var merge = extraMenu.Items.Add("TXT 병합…");
        var extract = extraMenu.Items.Add("파일명 메타데이터 추출…");
        var edit = extraMenu.Items.Add("기존 EPUB 정리…");
        var toText = extraMenu.Items.Add("EPUB → TXT 변환…");
        var saveText = extraMenu.Items.Add("정리한 TXT 저장");
        extraMenu.Opening += (_, _) =>
        {
            merge.Enabled = files.Rows.Count >= 2;
            extract.Enabled = files.SelectedRows.Count > 0;
            saveText.Enabled = files.SelectedRows.Count == 1;
        };
        merge.Click += async (_, _) => await MergeFilesAsync();
        extract.Click += (_, _) => FillMetadata();
        edit.Click += async (_, _) => await EditEpubAsync();
        toText.Click += async (_, _) => await ExtractEpubTextAsync();
        saveText.Click += async (_, _) => await SaveCleanedTextAsync();
        extraFunctions.Click += (_, _) => Ui.ShowButtonMenu(extraFunctions, extraMenu);
    }

    private async Task ExtractEpubTextAsync()
    {
        if (batch is not null)
            return;
        using var picker = new OpenFileDialog
        {
            Filter = "전자책 (*.epub)|*.epub", Title = "TXT로 변환할 EPUB 선택",
            Multiselect = true, CheckFileExists = true, RestoreDirectory = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK)
            return;
        var paths = picker.FileNames;
        using var folder = new FolderBrowserDialog
        {
            Description = "UTF-8 TXT를 저장할 폴더를 선택하세요.", UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(output.Text) ? output.Text : Path.GetDirectoryName(paths[0])!
        };
        if (folder.ShowDialog(this) != DialogResult.OK)
            return;
        string destination = folder.SelectedPath;
        await RunAdditionalAsync("EPUB → TXT 변환", async token =>
        {
            int completed = 0, failed = 0;
            try
            {
                foreach (var path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        int index = completed + failed;
                        var progress = new Progress<int>(n => AdvanceAdditional((index * 100 + n) / paths.Length));
                        var saved = await EpubTextExporter.SaveAsync(path, destination, progress: progress, token: token);
                        WriteLog($"TXT 저장 완료 · {saved}");
                        completed++;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                    {
                        failed++;
                        WriteLog($"TXT 변환 실패 · {Path.GetFileName(path)} · {ex.Message}");
                    }
                }
                SetStatus($"TXT 저장 {completed:N0}권 · 실패 {failed:N0}권");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                SetStatus($"TXT 변환 취소 · 저장 {completed:N0}권");
            }
        });
    }

    private async Task SaveCleanedTextAsync()
    {
        if (batch is not null || SelectedEntry is not { } entry)
            return;
        string directory;
        try
        {
            directory = options.UseSourceFolder || string.IsNullOrWhiteSpace(output.Text)
                ? Path.GetDirectoryName(entry.Path)! : Path.GetFullPath(output.Text.Trim());
        }
        catch (ArgumentException ex)
        {
            ReportError($"출력 폴더를 확인하세요. {ex.Message}");
            return;
        }
        var overrides = entry.ChapterEdits.Count == 0 ? null : new ChapterOverrides(entry.ChapterEdits);
        var job = new TextCleanupJob(entry.Path, directory, ForFile(options.Read(), entry), overrides);
        await RunAdditionalAsync("TXT 정리", async token =>
        {
            var progress = new Progress<ConversionProgress>(value => AdvanceAdditional(StageProgress(value).Percent));
            var result = await TextCleanupExporter.SaveAsync(job, progress, token);
            foreach (string warning in result.Warnings)
                WriteLog($"경고 · {warning}");
            if (result.OutputPath is { } path)
            {
                AdvanceAdditional(100);
                SetStatus($"TXT 저장 완료 · {Path.GetFileName(path)}");
                WriteLog($"TXT 저장 완료 · {path}");
            }
            else
            {
                ReportError(result.Error ?? "TXT 정리본을 저장하지 못했습니다.");
            }
        });
    }

    private void FillMetadata()
    {
        var selected = files.SelectedRows.Cast<DataGridViewRow>().OrderBy(row => row.Index).ToArray();
        if (selected.Length == 0)
            return;
        using var dialog = new FilenamePatternForm(filenamePattern);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        filenamePattern = dialog.Pattern;
        int matched = 0;
        foreach (var row in selected)
        {
            var entry = (FileEntry)row.Tag!;
            try
            {
                if (dialog.Parsed!.Match(entry.Path, entry.Metadata) is not { } extracted)
                    continue;
                entry.Metadata = extracted;
                SetMetadataCells(entry, row);
                MarkEdited(row);
                matched++;
            }
            catch (InvalidDataException ex)
            {
                SetDetail(row, ex.Message);
                WriteLog(ex.Message);
            }
        }
        SetStatus($"파일명 메타데이터 {matched:N0}개 적용 · {selected.Length - matched:N0}개 유지");
    }

    private async Task MergeFilesAsync()
    {
        if (batch is not null || files.Rows.Count < 2)
            return;
        var rows = files.SelectedRows.Count >= 2 ? files.SelectedRows.Cast<DataGridViewRow>() : files.Rows.Cast<DataGridViewRow>();
        using var dialog = new MergeForm(rows.Select(row => (FileEntry)row.Tag!).ToArray());
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        var entries = dialog.OrderedFiles;
        AppSettings snapshot = ReadSettings();
        string directory;
        try
        {
            SettingsStore.Validate(snapshot);
            directory = snapshot.UseSourceFolder ? Path.GetDirectoryName(entries[0].Path)! : Path.GetFullPath(snapshot.OutputDirectory);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            ReportError($"병합 설정을 확인하세요. {ex.Message}");
            return;
        }
        if (snapshot.Conversion.Overwrite && MessageBox.Show(this, "같은 이름의 기존 EPUB을 검증된 병합본으로 교체할까요?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        var sources = entries.Select(entry => new MergeSource(entry.Path, entry.EncodingOverride, entry.Metadata?.Title,
            entry.ChapterEdits.Count == 0 ? null : new ChapterOverrides(entry.ChapterEdits))).ToArray();
        var job = new MergeJob(sources, directory, dialog.Filename, snapshot.Conversion, dialog.Metadata, dialog.Cover, dialog.IncludeHeadings);
        await RunAdditionalAsync("TXT 병합", async token =>
        {
            var progress = new Progress<ConversionProgress>(value => AdvanceAdditional(StageProgress(value).Percent));
            var result = await new EpubConverter().MergeAsync(job, progress, token);
            foreach (var item in result.SourceEncodings)
            {
                var row = known[item.Path];
                row.Cells[1].Value = PreviewService.EncodingText(item.Encoding);
            }
            foreach (var entry in entries)
            {
                var row = known[entry.Path];
                row.Cells[5].Value = result.Status switch
                {
                    ConversionStatus.Succeeded => "병합 완료", ConversionStatus.Cancelled => "취소", _ => "병합 실패"
                };
                SetDetail(row, result.Error ?? string.Empty);
                if (result.OutputPath is not null)
                    entry.OutputPath = result.OutputPath;
            }
            WriteLog($"병합 · TXT {entries.Length:N0}개 · 챕터 {result.ChapterCount:N0}개 · 파트 {result.PartCount:N0}개");
            ReportAdditional(result.Status, result.OutputPath, result.Error, result.Warnings);
        });
    }

    private async Task EditEpubAsync()
    {
        if (batch is not null)
            return;
        using var selection = new OpenFileDialog
        {
            Filter = "전자책 (*.epub)|*.epub", Title = "정리할 EPUB 선택", CheckFileExists = true, RestoreDirectory = true
        };
        if (selection.ShowDialog(this) != DialogResult.OK)
            return;
        using var dialog = new EpubEditForm(selection.FileName);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        string directory;
        try
        {
            directory = options.UseSourceFolder || string.IsNullOrWhiteSpace(output.Text)
                ? Path.GetDirectoryName(selection.FileName)! : Path.GetFullPath(output.Text.Trim());
        }
        catch (ArgumentException ex)
        {
            ReportError($"출력 폴더를 확인하세요. {ex.Message}");
            return;
        }
        var job = new EpubEditJob(selection.FileName, directory, dialog.BlankLines, dialog.ApplyStyle ? options.Read() : null);
        await RunAdditionalAsync("기존 EPUB 정리", async token =>
        {
            var result = await new ExistingEpubEditor().EditAsync(job, new Progress<int>(AdvanceAdditional), token);
            if (result.Status == ConversionStatus.Succeeded)
                WriteLog($"정리 · 본문 {result.UpdatedDocuments:N0}개 수정 · 빈 문단 {result.RemovedBlankParagraphs:N0}개 제거");
            ReportAdditional(result.Status, result.OutputPath, result.Error, result.Warnings);
        });
    }

    private async Task RunAdditionalAsync(string action, Func<CancellationToken, Task> work)
    {
        using var token = new CancellationTokenSource();
        batch = token;
        specialProgress = 0;
        cleanup.Visible = false;
        UpdateActions();
        UpdateBars();
        SetStatus($"{action} 중…");
        try { await work(token.Token); }
        finally
        {
            batch = null;
            UpdateActions();
            UpdateBars();
            if (closeWhenDone)
                Close();
            else
                _ = CheckRecoveryAsync();
        }
    }

    private void AdvanceAdditional(int percent)
    {
        if (IsDisposed || batch is null || specialProgress is null)
            return;
        specialProgress = Math.Max(specialProgress.Value, percent);
        UpdateBars();
    }

    private void ReportAdditional(ConversionStatus status, string? path, string? error, IReadOnlyList<string> warnings)
    {
        foreach (string warning in warnings)
            WriteLog($"경고 · {warning}");
        if (status == ConversionStatus.Succeeded && path is not null)
        {
            AdvanceAdditional(100);
            lastAdditionalOutput = path;
            preferAdditionalOutput = true;
            SetStatus($"완료 · {Path.GetFileName(path)}");
            WriteLog($"완료 · {path}");
        }
        else
        {
            ReportError(error ?? "작업을 완료하지 못했습니다.");
        }
    }
}

using System.Diagnostics;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

partial class MainForm
{
    private int queueCount;
    private int successCount;
    private int failureCount;
    private int cancelledCount;
    private int skippedCount;
    private int progressSum;
    private FileEntry? activeEntry;

    private async Task StartBatchAsync()
    {
        if (batch is not null || scanning || files.Rows.Count == 0)
            return;

        AppSettings snapshot;
        ConversionJob[] jobs;
        DataGridViewRow[] rows = files.Rows.Cast<DataGridViewRow>().ToArray();
        try
        {
            snapshot = ReadSettings();
            SettingsStore.Validate(snapshot);
            string? chosen = snapshot.UseSourceFolder ? null : Path.GetFullPath(snapshot.OutputDirectory);
            jobs = rows.Select(row =>
            {
                var entry = (FileEntry)row.Tag!;
                return new ConversionJob(entry.Path, chosen ?? Path.GetDirectoryName(entry.Path)!,
                    ForFile(snapshot.Conversion, entry), entry.Metadata,
                    entry.ChapterEdits.Count == 0 ? null : new ChapterOverrides(entry.ChapterEdits), entry.Cover);
            }).ToArray();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            ReportError($"변환 설정을 확인하세요. {ex.Message}");
            return;
        }
        if (snapshot.Conversion.Overwrite)
        {
            var collisionDirectories = jobs.GroupBy(EpubConverter.GetDefaultOutputPath, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => Path.GetDirectoryName(group.Key))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (collisionDirectories.Count > 0)
            {
                for (int i = 0; i < jobs.Length; i++)
                {
                    if (collisionDirectories.Contains(jobs[i].OutputDirectory))
                        jobs[i] = jobs[i] with { Options = jobs[i].Options! with { Overwrite = false } };
                }
                WriteLog("파일명이 겹치는 출력 폴더의 목록 항목에는 자동 번호를 사용합니다.");
            }
            if (jobs.Any(job => job.Options!.Overwrite) && MessageBox.Show(this,
                    "같은 이름의 기존 EPUB을 검증된 새 파일로 교체할까요?", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
        }

        specialProgress = null;
        preferAdditionalOutput = false;
        queueCount = jobs.Length;
        successCount = failureCount = cancelledCount = skippedCount = progressSum = 0;
        var startTimes = new long[jobs.Length];
        foreach (var row in rows)
        {
            var entry = (FileEntry)row.Tag!;
            entry.Progress = 0;
            row.Cells[5].Value = "대기";
            SetDetail(row, string.Empty);
        }
        using var tokenSource = new CancellationTokenSource();
        batch = tokenSource;
        cleanup.Visible = false;
        UpdateActions();
        UpdateBars();
        SetStatus("변환을 시작했습니다.");
        var updates = new Progress<QueueUpdate>(message => OnQueueUpdate(message, rows, startTimes));
        try
        {
            await ConversionQueue.RunAsync(jobs, snapshot.Parallelism, updates, tokenSource.Token);
            SetStatus($"완료 {successCount:N0}개 · 실패 {failureCount:N0}개 · 취소 {cancelledCount:N0}개 · 건너뜀 {skippedCount:N0}개");
            WriteLog(status.Text);
        }
        finally
        {
            batch = null;
            activeEntry = null;
            UpdateActions();
            UpdateBars();
            if (closeWhenDone)
                Close();
            else
                _ = CheckRecoveryAsync();
        }
    }

    private void OnQueueUpdate(QueueUpdate update, DataGridViewRow[] rows, long[] startTimes)
    {
        if (IsDisposed)
            return;
        var row = rows[update.Index];
        var entry = (FileEntry)row.Tag!;
        int percentage = entry.Progress;
        string filename = Path.GetFileName(entry.Path);
        switch (update.State)
        {
            case QueueState.Started:
                startTimes[update.Index] = Stopwatch.GetTimestamp();
                activeEntry = entry;
                row.Cells[5].Value = "처리 중";
                break;
            case QueueState.Progress:
                (string stage, int percent) = StageProgress(update.Progress!);
                row.Cells[5].Value = stage;
                percentage = Math.Max(percentage, percent);
                break;
            case QueueState.Skipped:
                skippedCount++;
                percentage = 100;
                row.Cells[5].Value = "건너뜀";
                SetDetail(row, update.Detail!);
                WriteLog($"건너뜀 · {filename} · {update.Detail}");
                break;
            case QueueState.Finished:
                percentage = 100;
                var elapsed = Stopwatch.GetElapsedTime(startTimes[update.Index]).TotalSeconds;
                Finish(row, entry, filename, update, elapsed);
                break;
        }
        progressSum += percentage - entry.Progress;
        entry.Progress = percentage;
        UpdateBars();
    }

    private void Finish(DataGridViewRow row, FileEntry entry, string filename, QueueUpdate update, double elapsedSeconds)
    {
        var result = update.Result;
        var encoding = result?.Encoding is { } enc ? PreviewService.EncodingText(enc) : null;
        if (encoding is not null)
            row.Cells[1].Value = encoding;
        string state;
        if (result?.Status == ConversionStatus.Succeeded)
        {
            successCount++;
            state = "완료";
            entry.OutputPath = result.OutputPath;
            row.Cells[2].Value = SizeText(result.InputBytes);
            WriteLog($"완료 · {filename} · {encoding} · 챕터 {result.ChapterCount:N0}개 · 파트 {result.PartCount:N0}개 · " +
                $"{SizeText(result.InputBytes)} → {SizeText(result.OutputBytes)} · {elapsedSeconds:0.000}초 · {result.OutputPath}");
        }
        else
        {
            if (result?.Status == ConversionStatus.Cancelled)
            {
                cancelledCount++;
                state = "취소";
            }
            else
            {
                failureCount++;
                state = "실패";
            }
            WriteLog($"{state} · {filename} · {encoding ?? "인코딩 미확인"} · {result?.Error ?? update.Detail}");
        }
        row.Cells[5].Value = state;
        var details = new[] { result?.Error ?? update.Detail }.Concat(result?.Warnings ?? [])
            .Where(detail => !string.IsNullOrWhiteSpace(detail));
        SetDetail(row, string.Join("\n", details));
        foreach (var warning in result?.Warnings ?? [])
            WriteLog($"경고 · {filename} · {warning}");
        UpdateActions();
    }

    private static (string Label, int Percent) StageProgress(ConversionProgress progress)
    {
        double fraction = progress.InputBytes > 0 ? Math.Clamp((double)progress.InputBytesRead / progress.InputBytes, 0, 1) : 0;
        return progress.Stage switch
        {
            ConversionStage.DetectingEncoding => ("인코딩 확인", 1 + (int)(18 * fraction)),
            ConversionStage.Converting => ("EPUB 생성", 20 + (int)(70 * fraction)),
            ConversionStage.Validating => ("EPUB 검증", 95),
            _ => ("검증 완료", 99)
        };
    }

    private void CancelBatch()
    {
        batch?.Cancel();
        SetStatus("취소 요청을 처리하는 중…");
        UpdateActions();
    }

    private void UpdateBars()
    {
        int one = specialProgress ?? (SelectedEntry ?? activeEntry)?.Progress ?? 0;
        int all = specialProgress ?? (queueCount == 0 ? 0 : progressSum / queueCount);
        itemProgress.Value = one;
        totalProgress.Value = all;
        itemLabel.Text = $"파일  {one}%";
        totalLabel.Text = $"전체  {all}%";
    }

    private static void SetDetail(DataGridViewRow row, string text)
    {
        row.Cells[6].Value = text.Split('\n', 2)[0];
        row.Cells[6].ToolTipText = text;
    }
}

using System.Text;
using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

partial class MainForm
{
    private readonly System.Windows.Forms.Timer previewTimer = new() { Interval = 180 };
    private CancellationTokenSource? previewRequest;
    private CancellationTokenSource? comparisonRequest;
    private bool comparisonReady;

    private void RequestPreview()
    {
        previewRequest?.Cancel();
        previewTimer.Stop();
        comparisonRequest?.Cancel();
        comparisonRequest = null;
        comparisonReady = false;
        if (IsDisposed || Disposing || !IsHandleCreated)
            return;
        if (SelectedEntry is null)
        {
            comparison.ShowMessage("TXT 파일을 선택하세요.");
            raw.Clear();
            structure.Clear();
            chapterList.Items.Clear();
            SetPreviewInfo("파일을 선택하면 미리보기가 표시됩니다.");
        }
        else
        {
            comparison.ShowMessage("파일 전체를 비교하는 중…");
            SetPreviewInfo("미리보기 읽는 중…");
            previewTimer.Start();
        }
    }

    private async Task ReadPreviewAsync()
    {
        previewTimer.Stop();
        _ = ReadComparisonAsync();
        if (SelectedEntry is not { } entry)
            return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        previewRequest = request;
        var value = ForFile(options.Read(), entry);
        var overrides = entry.ChapterEdits.Count == 0 ? null : new ChapterOverrides(entry.ChapterEdits);
        try
        {
            var result = await PreviewService.ReadAsync(entry.Path, value, overrides, request.Token);
            if (!IsDisposed && !request.IsCancellationRequested && ReferenceEquals(SelectedEntry, entry))
                ShowPreview(entry, result, value);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!IsDisposed && !request.IsCancellationRequested)
            {
                raw.Clear();
                structure.Clear();
                chapterList.Items.Clear();
                SetPreviewInfo($"미리보기를 열지 못했습니다. {ex.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(previewRequest, request))
                previewRequest = null;
        }
    }

    private async Task ReadComparisonAsync()
    {
        if (IsDisposed || Disposing || previewTabs.SelectedTab != cleanupCompare ||
            comparisonReady || comparisonRequest is not null || SelectedEntry is not { } entry)
            return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        comparisonRequest = request;
        var value = ForFile(options.Read(), entry);
        var overrides = entry.ChapterEdits.Count == 0 ? null : new ChapterOverrides(entry.ChapterEdits);
        try
        {
            var data = await Task.Run(() => TextCleanupComparison.Read(entry.Path, value, overrides, request.Token),
                request.Token);
            if (!IsDisposed && !request.IsCancellationRequested && ReferenceEquals(SelectedEntry, entry))
            {
                comparison.ShowComparison(data);
                comparisonReady = true;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            if (!IsDisposed && !request.IsCancellationRequested)
            {
                comparison.ShowMessage($"정리 비교를 열지 못했습니다. {ex.Message}");
                comparisonReady = true;
            }
        }
        finally
        {
            if (ReferenceEquals(comparisonRequest, request))
                comparisonRequest = null;
        }
    }

    private void ShowPreview(FileEntry entry, TextPreview result, ConversionOptions value)
    {
        raw.Text = result.Source.ReplaceLineEndings("\n");
        chapterList.BeginUpdate();
        try
        {
            chapterList.Items.Clear();
            var builder = new StringBuilder();
            var paragraphs = new List<(int Position, PreviewBlock Block)>();
            if (result.Blocks.FirstOrDefault(block => !block.IsBlank) is { IsHeading: false } first)
                chapterList.Items.Add(new ListViewItem([first.Line.ToString(), "본문"]));
            foreach (var block in result.Blocks)
            {
                paragraphs.Add((builder.Length, block));
                if (block.IsHeading)
                {
                    chapterList.Items.Add(new ListViewItem([block.Line.ToString(), block.Text.Trim()]) { Tag = block.Line });
                }
                builder.Append(block.IsBlank ? "\u00A0" : block.Text).Append('\n');
            }
            foreach (var (line, included) in entry.ChapterEdits.OrderBy(edit => edit.Key))
            {
                if (!chapterList.Items.Cast<ListViewItem>().Any(item => item.Tag as long? == line))
                    chapterList.Items.Add(new ListViewItem([line.ToString(), included ? "직접 포함 지정" : "직접 제외 지정"]) { Tag = line });
            }
            structure.Text = builder.ToString();
            decimal indentEm = value.ParagraphIndentEm ?? (value.Style == StylePreset.KoreanNovel ? 0.5m : 0m);
            int indentPixels = (int)Math.Round(indentEm * (decimal)Ui.ReaderBody.SizeInPoints * DeviceDpi / 72);
            foreach (var (position, block) in paragraphs)
            {
                if (block.IsBlank)
                    continue;
                structure.Select(position, block.Text.Length);
                if (block.IsHeading)
                {
                    structure.SelectionFont = Ui.Reader;
                    structure.SelectionIndent = 0;
                    structure.SelectionHangingIndent = 0;
                }
                else if (indentPixels > 0)
                {
                    structure.SelectionIndent = indentPixels;
                    structure.SelectionHangingIndent = -indentPixels;
                }
            }
            structure.Select(0, 0);
        }
        finally
        {
            chapterList.EndUpdate();
        }

        string encoding = PreviewService.EncodingText(result.Encoding, preview: true);
        string range = result.Truncated ? $"앞 {TextPreviewReader.LineLimit}줄 / {TextPreviewReader.CharacterLimit:N0}자 이내" : "전체 미리보기";
        string candidateList = result.Encoding.Candidates.Count == 0 ? string.Empty
            : $"후보 {string.Join(", ", result.Encoding.Candidates)}";
        string? warning = result.Error ?? result.Warnings.FirstOrDefault();
        string previewLabel = result.Truncated ? $"문단 및 빈 줄 처리 미리보기 · {range}" : "문단 및 빈 줄 처리 미리보기";
        SetPreviewInfo(warning is null ? $"{previewLabel} · {encoding}" : $"{encoding} · {warning}",
            string.Join("\n", new[] { "문단 및 빈 줄 처리 미리보기", range, candidateList, result.Error ?? string.Empty }
                .Concat(result.Warnings).Where(text => text.Length > 0)));

        if (known.TryGetValue(entry.Path, out var row) && batch is null && (string?)row.Cells[5].Value == "대기")
        {
            row.Cells[1].Value = encoding;
            row.Cells[6].Value = warning ?? string.Empty;
            row.Cells[6].ToolTipText = string.Join("\n", result.Warnings.Prepend(result.Error).Where(text => !string.IsNullOrEmpty(text)));
        }
    }

    private void SetPreviewInfo(string text, string? details = null)
    {
        previewInfo.Text = text;
        tooltips.SetToolTip(previewInfo, details ?? text);
    }

    private static ConversionOptions ForFile(ConversionOptions options, FileEntry entry) =>
        entry.EncodingOverride is { } encoding ? options with { EncodingName = encoding } : options;
}

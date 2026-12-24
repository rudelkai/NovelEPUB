using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

internal sealed class ChapterReviewPanel : UserControl
{
    private readonly string path;
    private readonly ConversionOptions options;
    private readonly Dictionary<long, bool> decisions;
    private readonly CancellationToken token;
    private CancellationTokenSource? running;
    private readonly Label summary = new()
    {
        Dock = DockStyle.Top, AutoSize = true, Padding = new(0, 5, 0, 9), ForeColor = Ui.Ink,
        AccessibleName = "목차 검증 요약"
    };
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, VirtualMode = true, MultiSelect = false, RowHeadersVisible = false,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Ui.Paper,
        BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        GridColor = Ui.Line, AccessibleName = "제목 후보 검증", ColumnHeadersHeight = 33,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing
    };
    private readonly CheckBox filter = new() { Text = "확인 필요만 보기", AutoSize = true, Margin = new(0, 6, 15, 0) };
    private enum GapFilter { All, Gaps, Body, Heading, Uncertain, Numbering }
    private sealed record HeldReason(string Basis, int Count)
    {
        public override string ToString() => $"보류 · {Basis} ({Count:N0})";
    }

    private readonly ComboBox gapFilter = Ui.Choices<GapFilter>("누락 구간 필터",
    [
        new(GapFilter.All, "전체 유형"), new(GapFilter.Gaps, "누락 의심 전체"),
        new(GapFilter.Body, "본문 누락 의심"), new(GapFilter.Heading, "제목 누락 추정"),
        new(GapFilter.Uncertain, "판단 보류"), new(GapFilter.Numbering, "번호·인식 의심")
    ]);
    private readonly Label evidence = new()
    {
        AccessibleName = "분량 비교 근거", Dock = DockStyle.Bottom, ForeColor = Ui.Ink,
        Padding = new(6, 6, 6, 6), AutoSize = true, BackColor = Ui.Canvas, Visible = false
    };
    private readonly Button check = Ui.Button("다시 검사");
    private readonly Button edit = Ui.Button("챕터 줄 지정…");
    private IReadOnlyList<ChapterCandidate> rows = [];
    private IReadOnlyList<ChapterCandidate> visible = [];
    internal bool Edited { get; private set; }

    internal ChapterReviewPanel(string path, ConversionOptions options, Dictionary<long, bool> decisions, CancellationToken token)
    {
        this.path = path;
        this.options = options;
        this.decisions = decisions;
        this.token = token;
        Dock = DockStyle.Fill;
        BackColor = Ui.Paper;
        Padding = new(8);
        Resize += (_, _) => summary.MaximumSize = evidence.MaximumSize = new(Math.Max(1, ClientSize.Width - Padding.Horizontal), 0);
        grid.RowTemplate.Height = 30;
        grid.DefaultCellStyle.Padding = new(4, 0, 4, 0);
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Ui.TableHeader;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Ui.TableHeader;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Ui.Ink;
        grid.EnableHeadersVisualStyles = false;
        AddColumn("원문 줄", 80);
        AddColumn("제목 후보", 150, 42);
        AddColumn("번호 검증", 122);
        AddColumn("이전 위치 및 비교 결과", 215, 58);
        AddColumn("본문 대조", 136);
        grid.Columns[4].DisplayIndex = 3;
        grid.Columns[4].ToolTipText = "같은 번호의 본문은 일치 여부를, 건너뛴 번호는 주변 회차와의 분량 차이를 확인합니다.";
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.ColumnIndex == 4 && (uint)e.RowIndex < (uint)visible.Count && visible[e.RowIndex].Gap is { } gap)
                e.ToolTipText = gap.Detail;
        };
        grid.CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex >= (uint)visible.Count) return;
            var row = visible[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => row.Line.ToString("N0"),
                1 => row.Title + (row.Decision == true ? " · 수동 포함" : ""),
                2 => row.Included ? row.Check?.Status ?? "번호 없음" : "제외",
                3 => row.Check?.Detail ?? "",
                _ when row.Gap != null => row.Gap.Label,
                _ => row.Body switch
                {
                    BodyComparison.Same => "본문 일치",
                    BodyComparison.Different => "본문 다름",
                    BodyComparison.Empty => "빈 구간 있음",
                    _ => ""
                }
            };
        };
        grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex == 2 && (uint)e.RowIndex < (uint)visible.Count &&
                visible[e.RowIndex].Check?.NeedsReview == true && !SystemInformation.HighContrast)
                e.CellStyle!.ForeColor = Color.FromArgb(174, 58, 10);
        };
        gapFilter.Dock = DockStyle.None;
        gapFilter.Width = 162;
        gapFilter.DropDownWidth = 242;
        gapFilter.Margin = new(0, 3, 12, 0);
        var actions = Ui.Buttons(filter, gapFilter, edit, check);
        actions.WrapContents = true;
        actions.Dock = DockStyle.Bottom;
        actions.Padding = new(0, 8, 0, 0);
        Controls.Add(grid);
        Controls.Add(summary);
        Controls.Add(evidence);
        Controls.Add(actions);
        filter.CheckedChanged += (_, _) => Render();
        gapFilter.SelectedIndexChanged += (_, _) =>
        {
            if (!gapFilter.Enabled) return;
            filter.Enabled = gapFilter.SelectedIndex == 0;
            Render();
        };
        grid.CurrentCellChanged += (_, _) => ShowEvidence();
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) edit.PerformClick(); };
        edit.Click += async (_, _) =>
        {
            int index = grid.CurrentCell?.RowIndex ?? -1;
            var selected = index < 0 ? null : visible[index];
            using var dialog = new ChapterEditForm(selected?.Line ?? 1, selected?.Decision, selected?.Included != true);
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            if (dialog.Decision is { } chosen) decisions[dialog.Line] = chosen;
            else decisions.Remove(dialog.Line);
            Edited = true;
            await InspectAsync(dialog.Line);
        };
        check.Click += async (_, _) =>
        {
            if (running != null) running.Cancel();
            else await InspectAsync();
        };
    }

    private void AddColumn(string title, int width, int fill = 0) =>
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = title, Width = width, MinimumWidth = width, FillWeight = Math.Max(fill, 1),
            SortMode = DataGridViewColumnSortMode.NotSortable,
            AutoSizeMode = fill == 0 ? DataGridViewAutoSizeColumnMode.None : DataGridViewAutoSizeColumnMode.Fill
        });

    internal async Task InspectAsync(long? focusLine = null)
    {
        if (running != null || IsDisposed) return;
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(token);
        running = scan;
        edit.Enabled = filter.Enabled = gapFilter.Enabled = evidence.Visible = false;
        check.Text = "검사 취소";
        summary.Text = "TXT 전체에서 제목과 번호 순서를 확인하고 있습니다…";
        rows = [];
        Render();
        try
        {
            var edits = new ChapterOverrides(decisions);
            var result = await Task.Run(() => ChapterReview.Read(path, options, edits, scan.Token), scan.Token);
            if (IsDisposed) return;
            scan.Token.ThrowIfCancellationRequested();
            rows = result.Rows;
            var numbers = rows.Select(r => r.Check).OfType<ChapterCheck>().ToArray();
            int issues = numbers.Count(c => c.NeedsReview);
            int pairs = numbers.Count(c => c.PreviousNumber != null);
            string verdict = issues > 0 ? $"확인 필요 {issues:N0}건" :
                pairs > 0 ? "번호 순서 이상 없음" : options.Chapters == ChapterMode.Disabled
                    ? "목차 생성이 꺼져 있습니다. 수동 지정만 검사합니다." : "비교 가능한 번호 쌍이 없습니다";
            summary.Text = $"전체 {result.Lines:N0}줄   ·   목차 {rows.Count(r => r.Included):N0}개   ·   " +
                $"번호 비교 {pairs:N0}회   ·   {verdict}   ·   본문 일치 {rows.Count(r => r.Body == BodyComparison.Same):N0}건" + Environment.NewLine +
                $"누락 의심 {numbers.Count(c => c.MissingFrom != null):N0}구간 · 중복 {numbers.Count(c => c.DuplicateLine != null):N0}건" +
                $" · 역순 {numbers.Count(c => c.Reversed):N0}건 · 재시작 {numbers.Count(c => c.Restart):N0}건" +
                $" · 순서 확인 {numbers.Count(c => c.DisplacedLine != null):N0}건 · 분할 연속 {numbers.Count(c => c.Continuation):N0}건";
            UpdateHeldReasons();
            int gaps = rows.Count(r => r.Gap != null);
            if (gaps > 0)
            {
                int body = rows.Count(r => r.Gap?.Kind == GapKind.BodyMissing);
                int heading = rows.Count(r => r.Gap?.Kind == GapKind.HeadingMissing);
                int numbering = rows.Count(r => r.Gap?.Kind == GapKind.Numbering);
                summary.Text += Environment.NewLine +
                    $"본문 누락 의심 {body:N0}구간 · 제목 누락 추정 {heading:N0}구간 · 번호·인식 의심 {numbering:N0}구간 · 판단 보류 {gaps - body - heading - numbering:N0}구간";
            }
            else gapFilter.SelectedIndex = 0;
            if (issues == 0) filter.Checked = false;
            filter.Enabled = issues > 0 && gapFilter.SelectedIndex == 0;
            gapFilter.Enabled = evidence.Visible = gaps > 0;
            Render(focusLine);
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
            if (!IsDisposed) summary.Text = "전체 검사를 취소했습니다.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            if (!IsDisposed) summary.Text = "목차를 검사할 수 없습니다. " + ex.Message;
        }
        finally
        {
            running = null;
            if (!IsDisposed)
            {
                edit.Enabled = true;
                check.Text = "다시 검사";
            }
        }
    }

    private void UpdateHeldReasons()
    {
        var previous = gapFilter.SelectedItem as HeldReason;
        if (previous != null) gapFilter.SelectedIndex = 0;
        while (gapFilter.Items[^1] is HeldReason)
            gapFilter.Items.RemoveAt(gapFilter.Items.Count - 1);
        var groups = rows.Where(r => r.Gap?.Kind == GapKind.Uncertain)
            .GroupBy(r => r.Gap!.Basis).OrderByDescending(group => group.Count());
        foreach (var group in groups)
        {
            int index = gapFilter.Items.Add(new HeldReason(group.Key, group.Count()));
            if (group.Key == previous?.Basis) gapFilter.SelectedIndex = index;
        }
    }

    private void Render(long? focusLine = null)
    {
        grid.RowCount = 0;
        visible = gapFilter.SelectedItem is HeldReason reason
            ? rows.Where(r => r.Gap?.Kind == GapKind.Uncertain && r.Gap.Basis == reason.Basis).ToArray()
            : Ui.Selected<GapFilter>(gapFilter) switch
        {
            GapFilter.Gaps => rows.Where(r => r.Gap != null).ToArray(),
            GapFilter.Body => rows.Where(r => r.Gap?.Kind == GapKind.BodyMissing).ToArray(),
            GapFilter.Heading => rows.Where(r => r.Gap?.Kind == GapKind.HeadingMissing).ToArray(),
            GapFilter.Uncertain => rows.Where(r => r.Gap?.Kind == GapKind.Uncertain).ToArray(),
            GapFilter.Numbering => rows.Where(r => r.Gap?.Kind == GapKind.Numbering).ToArray(),
            _ => filter.Checked ? rows.Where(r => r.Check?.NeedsReview == true).ToArray() : rows
        };
        grid.RowCount = visible.Count;
        ShowEvidence();
        if (focusLine is not { } line || visible.Count == 0) return;
        int index = 0;
        while (index < visible.Count - 1 && visible[index].Line < line) index++;
        grid.CurrentCell = grid[1, index];
    }

    private void ShowEvidence()
    {
        if (!gapFilter.Enabled) return;
        int index = grid.CurrentCell?.RowIndex ?? -1;
        evidence.Text = (uint)index < (uint)visible.Count && visible[index].Gap is { } gap
            ? $"{gap.Label} · {gap.Basis}   |   {gap.Detail}"
            : visible.Count == 0 ? "선택한 유형에 해당하는 구간이 없습니다."
            : "누락 의심 행을 선택하면 주변 회차와 분량을 비교할 수 있습니다." + Environment.NewLine +
              "분량만으로 본문 누락을 확정할 수 없습니다.";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) running?.Cancel();
        base.Dispose(disposing);
    }
}

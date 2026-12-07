using NovelEpub.Core.Input;

namespace NovelEpub.WinForms;

internal sealed class CleanupComparisonView : UserControl
{
    private readonly Button previous = Ui.Button("이전 변경");
    private readonly Button next = Ui.Button("다음 변경");
    private readonly Label status = Ui.Label("TXT 파일을 선택하세요.");
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, VirtualMode = true, ReadOnly = true, RowHeadersVisible = false,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        AllowUserToResizeColumns = false, MultiSelect = false, BackgroundColor = Ui.Paper,
        BorderStyle = BorderStyle.FixedSingle, GridColor = Ui.Line, AccessibleName = "원문과 정리 결과",
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders
    };
    private TextCleanupComparison? comparison;
    private int currentChange = -1;

    internal CleanupComparisonView()
    {
        Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new(5) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        status.Anchor = AnchorStyles.Left;
        bar.Controls.AddRange([previous, next, status]);
        layout.Controls.Add(bar, 0, 0);

        grid.Font = Ui.Reader;
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        grid.DefaultCellStyle.Padding = new Padding(4, 2, 4, 2);
        grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.TopLeft;
        grid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "원문", SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "정리 결과", SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.CellValueNeeded += (_, e) =>
        {
            if (comparison is not { } data || (uint)e.RowIndex >= (uint)data.Rows.Count)
                return;
            var row = data.Rows[e.RowIndex];
            e.Value = e.ColumnIndex == 0 ? row.Original : row.Result;
        };
        grid.CellFormatting += FormatChange;
        layout.Controls.Add(grid, 0, 1);
        Controls.Add(layout);

        previous.Click += (_, _) => MoveToChange(currentChange - 1);
        next.Click += (_, _) => MoveToChange(currentChange + 1);
        previous.Enabled = next.Enabled = false;
    }

    internal void ShowMessage(string message)
    {
        grid.RowCount = 0;
        comparison = null;
        currentChange = -1;
        status.Text = message;
        previous.Enabled = next.Enabled = false;
    }

    internal void ShowComparison(TextCleanupComparison data)
    {
        ShowMessage("변경 사항 없음");
        comparison = data;
        grid.RowCount = data.Rows.Count;
        grid.ClearSelection();
        if (data.ChangeStarts.Count > 0)
        {
            next.Enabled = true;
            status.Text = $"변경 구간 {data.ChangeStarts.Count:N0}개";
        }
    }

    private void MoveToChange(int index)
    {
        if (comparison is not { } data || (uint)index >= (uint)data.ChangeStarts.Count)
            return;
        currentChange = index;
        grid.FirstDisplayedScrollingRowIndex = data.ChangeStarts[index];
        status.Text = $"변경 구간 {index + 1:N0} / {data.ChangeStarts.Count:N0}";
        previous.Enabled = index > 0;
        next.Enabled = index + 1 < data.ChangeStarts.Count;
    }

    private void FormatChange(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (comparison is not { } data || (uint)e.RowIndex >= (uint)data.Rows.Count ||
            !data.Rows[e.RowIndex].Changed)
            return;
        var style = e.CellStyle;
        if (!SystemInformation.HighContrast && style is not null)
        {
            style.BackColor = e.ColumnIndex == 0 ? Color.FromArgb(255, 226, 225) : Color.FromArgb(222, 245, 225);
            style.ForeColor = Color.FromArgb(34, 35, 34);
        }
        string? text = e.ColumnIndex == 0 ? data.Rows[e.RowIndex].Original : data.Rows[e.RowIndex].Result;
        if (string.IsNullOrWhiteSpace(text) || SystemInformation.HighContrast)
        {
            e.Value = text switch
            {
                null => "—",
                "" => "〈빈 줄〉",
                _ when string.IsNullOrWhiteSpace(text) => "〈공백〉",
                _ => (e.ColumnIndex == 0 ? "− " : "+ ") + text
            };
            e.FormattingApplied = true;
        }
    }
}

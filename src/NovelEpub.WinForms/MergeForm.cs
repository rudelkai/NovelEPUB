using NovelEpub.Core.Input;
using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

internal sealed class MergeForm : Form
{
    private readonly ListBox files = new()
    {
        Dock = DockStyle.Fill, HorizontalScrollbar = true, AccessibleName = "병합 파일 순서"
    };
    private readonly TextBox filename = new() { Dock = DockStyle.Fill, MaxLength = 200, AccessibleName = "출력 파일명" };
    private readonly TextBox title = new() { Dock = DockStyle.Fill, MaxLength = 512, AccessibleName = "병합본 제목" };
    private readonly TextBox author = new() { Dock = DockStyle.Fill, MaxLength = 512, AccessibleName = "병합본 저자" };
    private readonly CoverPicker cover = new();
    private readonly CheckBox headings = new() { Text = "파일마다 제목을 목차에 추가", Checked = true, AutoSize = true };
    private readonly Button earlier = Ui.Button("위로");
    private readonly Button later = Ui.Button("아래로");

    internal FileEntry[] OrderedFiles => files.Items.Cast<InputRow>().Select(row => row.Entry).ToArray();
    internal string Filename => filename.Text.Trim();
    internal BookMetadata Metadata => new(title.Text, author.Text);
    internal CoverOptions? Cover => cover.Value;
    internal bool IncludeHeadings => headings.Checked;

    internal MergeForm(IEnumerable<FileEntry> candidates)
    {
        Text = "TXT 병합";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(640, 530);
        MinimumSize = new Size(500, 470);
        ShowInTaskbar = false;
        Fill(candidates.OrderBy(entry => entry.Path, NaturalFileOrder.Instance));
        filename.Text = "소설 합본";
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Ui.Label("목록 위에서부터 한 권으로 묶습니다. 파일 사이에서 새 파트를 시작합니다."), 0, 0);
        layout.Controls.Add(files, 0, 1);
        var reset = Ui.Button("자연 순서로 정렬");
        layout.Controls.Add(Ui.Buttons(earlier, later, reset), 0, 2);
        var fields = Ui.Fields();
        Ui.Field(fields, "파일명", filename);
        Ui.Field(fields, "제목", title);
        Ui.Field(fields, "저자", author);
        Ui.Field(fields, "표지", cover);
        Ui.Field(fields, string.Empty, headings);
        var merge = Ui.Button("병합 시작", true);
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = merge;
        CancelButton = cancel;
        Ui.Field(fields, string.Empty, Ui.Buttons(merge, cancel));
        layout.Controls.Add(fields, 0, 3);
        Controls.Add(layout);

        earlier.Click += (_, _) => MoveSelected(-1);
        later.Click += (_, _) => MoveSelected(1);
        reset.Click += (_, _) => Fill(OrderedFiles.OrderBy(entry => entry.Path, NaturalFileOrder.Instance).ToArray());
        files.SelectedIndexChanged += (_, _) => Buttons();
        merge.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(filename.Text) && filename.Text.IndexOfAny(['/', '\\']) < 0)
                DialogResult = DialogResult.OK;
            else
                MessageBox.Show(this, "폴더 경로 없이 출력 파일명을 입력하세요.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        Buttons();
    }

    private void Fill(IEnumerable<FileEntry> entries)
    {
        files.Items.Clear();
        files.Items.AddRange(entries.Select(entry => new InputRow(entry)).Cast<object>().ToArray());
        if (files.Items.Count > 0)
            files.SelectedIndex = 0;
    }

    private void MoveSelected(int delta)
    {
        int from = files.SelectedIndex, to = from + delta;
        if (from < 0 || to < 0 || to >= files.Items.Count)
            return;
        object row = files.Items[from]!;
        files.Items.RemoveAt(from);
        files.Items.Insert(to, row);
        files.SelectedIndex = to;
    }

    private void Buttons()
    {
        earlier.Enabled = files.SelectedIndex > 0;
        later.Enabled = files.SelectedIndex >= 0 && files.SelectedIndex < files.Items.Count - 1;
    }

    private sealed record InputRow(FileEntry Entry)
    {
        public override string ToString() => $"{Entry.Path}   [{Entry.EncodingOverride?.ToUpperInvariant() ?? "공통 설정"}]";
    }
}

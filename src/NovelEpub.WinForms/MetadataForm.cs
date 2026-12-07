using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

internal sealed class MetadataForm : Form
{
    private readonly TextBox title = Field("책 제목");
    private readonly TextBox author = Field("저자");
    private readonly TextBox language = Field("언어 태그", 64);
    private readonly TextBox series = Field("시리즈");
    private readonly NumericUpDown volume = new()
    {
        Minimum = 0, Maximum = 1000000, DecimalPlaces = 2, Increment = 0.5m, Dock = DockStyle.Fill,
        AccessibleName = "권수, 0은 생략"
    };
    private readonly CoverPicker cover;
    private readonly ComboBox encoding = Ui.Choices("파일 인코딩", new[] { new Choice<string>("", "공통 설정 사용") }
        .Concat(OptionPanel.Encodings));

    internal BookMetadata Metadata => new(title.Text, author.Text, language.Text.Trim(), series.Text,
        volume.Value == 0 ? null : volume.Value);
    internal string? EncodingOverride => Ui.Selected<string>(encoding) is { Length: > 0 } value ? value : null;
    internal CoverOptions? Cover => cover.Value;

    internal MetadataForm(FileEntry entry)
    {
        Text = "파일 설정";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(570, 360);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        title.Text = entry.Metadata?.Title ?? Path.GetFileNameWithoutExtension(entry.Path);
        author.Text = entry.Metadata?.Author ?? string.Empty;
        language.Text = entry.Metadata?.Language ?? "ko";
        series.Text = entry.Metadata?.Series ?? string.Empty;
        volume.Value = Math.Min(entry.Metadata?.Volume ?? 0, volume.Maximum);
        cover = new(entry.Cover);
        Ui.Select(encoding, entry.EncodingOverride ?? "");
        var save = Ui.Button("적용", true);
        save.DialogResult = DialogResult.OK;
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = save;
        CancelButton = cancel;
        var fields = Ui.Fields();
        Ui.Field(fields, "제목(&T)", title);
        Ui.Field(fields, "저자(&A)", author);
        Ui.Field(fields, "시리즈", series);
        Ui.Field(fields, "권수 (선택)", volume);
        Ui.Field(fields, "언어(&L)", language);
        Ui.Field(fields, "인코딩(&E)", encoding);
        Ui.Field(fields, "표지", cover);
        Ui.Field(fields, string.Empty, Ui.Buttons(save, cancel));
        Controls.Add(fields);
    }

    private static TextBox Field(string name, int maxLength = 512) => new()
    {
        Dock = DockStyle.Fill, AccessibleName = name, MaxLength = maxLength
    };
}

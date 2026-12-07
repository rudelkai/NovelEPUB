namespace NovelEpub.WinForms;

internal sealed class ChapterEditForm : Form
{
    private readonly NumericUpDown line = new()
    {
        Minimum = 1, Maximum = long.MaxValue, Value = 1, Dock = DockStyle.Fill, AccessibleName = "원문 줄 번호"
    };
    private readonly ComboBox mode = Ui.Choices("챕터 지정 방식", new Choice<bool?>[]
    {
        new(false, "목차에서 제외"), new(true, "챕터로 포함"), new(null, "감지 규칙 사용")
    });

    internal long Line => (long)line.Value;
    internal bool? Decision => Ui.Selected<bool?>(mode);

    internal ChapterEditForm(long initialLine, bool? initialDecision, bool preferInclude)
    {
        Text = "챕터 줄 지정";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(360, 140);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        line.Value = initialLine;
        Ui.Select<bool?>(mode, initialDecision ?? preferInclude);
        var apply = Ui.Button("적용", true);
        apply.DialogResult = DialogResult.OK;
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = apply;
        CancelButton = cancel;
        var fields = Ui.Fields();
        Ui.Field(fields, "원문 줄(&L)", line);
        Ui.Field(fields, "처리 방식(&M)", mode);
        Ui.Field(fields, string.Empty, Ui.Buttons(apply, cancel));
        Controls.Add(fields);
    }
}

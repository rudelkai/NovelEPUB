using NovelEpub.Core.Input;

namespace NovelEpub.WinForms;

internal sealed class FilenamePatternForm : Form
{
    private readonly TextBox pattern = new()
    {
        Dock = DockStyle.Fill, MaxLength = 1024, AccessibleName = "파일명 정규식"
    };

    internal string Pattern => pattern.Text;
    internal FilenameMetadataPattern? Parsed { get; private set; }

    internal FilenamePatternForm(string? initial)
    {
        Text = "파일명 메타데이터 추출";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(630, 145);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        pattern.Text = initial ?? @"\[(?<author>[^\]]+)\]\s*(?<title>.+)";
        var fields = Ui.Fields();
        Ui.Field(fields, "", Ui.Label("확장자를 제외한 이름에 적용합니다. 그룹 이름은 title, author, series, volume입니다."));
        Ui.Field(fields, "정규식", pattern);
        var apply = Ui.Button("선택 파일에 적용", true);
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = apply;
        CancelButton = cancel;
        Ui.Field(fields, "", Ui.Buttons(apply, cancel));
        Controls.Add(fields);
        apply.Click += (_, _) =>
        {
            try
            {
                Parsed = new(Pattern);
                DialogResult = DialogResult.OK;
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
    }
}

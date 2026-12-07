using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

internal sealed class EpubEditForm : Form
{
    private readonly ComboBox blank = Ui.Choices("기존 EPUB 빈 줄 정책", new Choice<BlankLineMode>[]
    {
        new(BlankLineMode.Collapse, "연속 빈 줄을 한 줄로"), new(BlankLineMode.Remove, "빈 줄 제거"),
        new(BlankLineMode.Preserve, "기존 빈 줄 유지")
    });
    private readonly CheckBox style = new() { Text = "현재 변환 설정의 스타일 추가", AutoSize = true };

    internal BlankLineMode BlankLines => Ui.Selected<BlankLineMode>(blank);
    internal bool ApplyStyle => style.Checked;

    internal EpubEditForm(string inputPath)
    {
        Text = "기존 EPUB 정리";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(470, 190);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        var fields = Ui.Fields();
        var name = Ui.Label(Path.GetFileName(inputPath));
        name.MaximumSize = new Size(320, 0);
        Ui.Field(fields, "원본", name);
        Ui.Field(fields, "빈 줄 처리", blank);
        Ui.Field(fields, "스타일", style);
        Ui.Field(fields, "", Ui.Label("변경 사항은 이름에 ‘- 정리’를 붙인 새 EPUB에 저장합니다."));
        var apply = Ui.Button("정리 시작", true);
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = apply;
        CancelButton = cancel;
        Ui.Field(fields, "", Ui.Buttons(apply, cancel));
        Controls.Add(fields);
        apply.Click += (_, _) =>
        {
            if (ApplyStyle || BlankLines != BlankLineMode.Preserve)
                DialogResult = DialogResult.OK;
            else
                MessageBox.Show(this, "스타일이나 빈 줄 정리 중 하나를 선택하세요.", Text, MessageBoxButtons.OK);
        };
    }
}

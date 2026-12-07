using NovelEpub.Core.Epub;

namespace NovelEpub.WinForms;

internal sealed class SettingsForm : Form
{
    private readonly TextBox editor = new()
    {
        Multiline = true, AcceptsReturn = true, AcceptsTab = true, ScrollBars = ScrollBars.Vertical,
        MaxLength = CustomStylesheet.MaxLength, Dock = DockStyle.Fill, AccessibleName = "사용자 CSS"
    };

    internal string Css => CustomStylesheet.GetEffectiveCss(editor.Text);

    internal SettingsForm(string? css)
    {
        Text = "전자잉크 사용자 CSS";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(550, 360);
        MinimumSize = new Size(420, 280);
        ShowInTaskbar = false;
        var save = Ui.Button("적용", true);
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = save;
        CancelButton = cancel;
        editor.Text = CustomStylesheet.GetEffectiveCss(css).ReplaceLineEndings(Environment.NewLine);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Ui.Label("CSS를 비워 두면 전자잉크 기본값을 사용합니다. 외부 리소스는 차단됩니다."));
        layout.Controls.Add(editor);
        layout.Controls.Add(Ui.Buttons(save, cancel));
        Controls.Add(layout);
        save.Click += (_, _) =>
        {
            try
            {
                CustomStylesheet.Validate(Css);
                DialogResult = DialogResult.OK;
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
    }
}

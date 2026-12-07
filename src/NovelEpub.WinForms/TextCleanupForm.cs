using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

internal sealed class TextCleanupForm : Form
{
    private readonly (TextCleanupRules Rule, string Label)[] labels =
    [
        (TextCleanupRules.NormalizeQuotes, "인용부호를 곡선 따옴표로 통일 (“…”, ‘…’)"),
        (TextCleanupRules.JoinWrappedLines, "잘린 문장 연결"),
        (TextCleanupRules.SplitDialogue, "대화문 분리"),
        (TextCleanupRules.TrimLeadingSpaces, "문단 앞 공백 정리"),
        (TextCleanupRules.NormalizeParagraphSpacing, "문단 사이 빈 줄을 한 줄로"),
        (TextCleanupRules.SplitLongParagraphs, "긴 문단 분리")
    ];
    private readonly List<(TextCleanupRules Rule, CheckBox Control)> checks = [];
    private readonly NumericUpDown length = new()
    {
        Minimum = ConversionOptions.MinimumParagraphLength, Maximum = ConversionOptions.MaximumParagraphLength,
        Increment = 20, Value = ConversionOptions.DefaultParagraphLength, Dock = DockStyle.Fill,
        AccessibleName = "긴 문단 분리 기준 글자 수"
    };

    internal int ParagraphLength => (int)length.Value;
    internal TextCleanupRules Rules => checks.Where(item => item.Control.Checked)
        .Aggregate(TextCleanupRules.None, (rules, item) => rules | item.Rule);

    internal TextCleanupForm(TextCleanupRules rules, int paragraphLength)
    {
        Text = "TXT 원문 정리";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(470, 300);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        length.Value = paragraphLength;

        var fields = Ui.Fields(128);
        Ui.Field(fields, "", Ui.Label("선택한 규칙을 미리보기, TXT 저장, EPUB 변환에 적용합니다."));
        foreach (var (rule, label) in labels)
        {
            var check = new CheckBox { Text = label, Checked = rules.HasFlag(rule), AutoSize = true };
            checks.Add((rule, check));
            Ui.Field(fields, "", check);
        }
        Ui.Field(fields, "분리 기준 (글자)", length);

        var apply = Ui.Button("적용", true);
        apply.DialogResult = DialogResult.OK;
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = apply;
        CancelButton = cancel;
        Ui.Field(fields, "", Ui.Buttons(apply, cancel));
        Controls.Add(fields);

        var split = checks[^1].Control;
        length.Enabled = split.Checked;
        split.CheckedChanged += (_, _) => length.Enabled = split.Checked;
    }
}

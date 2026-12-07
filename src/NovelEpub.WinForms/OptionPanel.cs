using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

internal sealed class OptionPanel : UserControl
{
    internal static readonly Choice<string>[] Encodings =
    [
        new("auto", "자동 감지"), new("utf-8", "UTF-8"), new("cp949", "CP949"),
        new("euc-kr", "EUC-KR"), new("utf-16le", "UTF-16 LE"), new("utf-16be", "UTF-16 BE"),
        new("utf-32le", "UTF-32 LE"), new("utf-32be", "UTF-32 BE")
    ];
    internal static readonly Choice<decimal?>[] Indents =
    [
        new(null, "프리셋 기본값"), new(0m, "0em"), new(0.5m, "0.5em"),
        new(1m, "1em"), new(1.5m, "1.5em"), new(2m, "2em")
    ];
    internal static readonly Choice<decimal?>[] LineHeights =
    [
        new(null, "프리셋 기본값"), new(1m, "1"), new(1.15m, "1.15"), new(1.25m, "1.25"),
        new(1.4m, "1.4"), new(1.5m, "1.5"), new(1.75m, "1.75"), new(2m, "2")
    ];

    private readonly ComboBox encoding = Ui.Choices("공통 인코딩", Encodings);
    private readonly ComboBox blankLines = Ui.Choices("빈 줄 처리", new Choice<BlankLineMode>[]
    {
        new(BlankLineMode.Collapse, "한 줄로 제한"), new(BlankLineMode.Preserve, "원래 개수 유지"),
        new(BlankLineMode.Remove, "빈 줄 제거")
    });
    private readonly ComboBox chapters = Ui.Choices("챕터 감지", new Choice<ChapterMode>[]
    {
        new(ChapterMode.Auto, "자동 감지"), new(ChapterMode.Regex, "사용자 정규식"), new(ChapterMode.Disabled, "끄기")
    });
    private readonly ComboBox style = Ui.Choices("프리셋", new Choice<StylePreset>[]
    {
        new(StylePreset.KoreanNovel, "한글 소설 기본"), new(StylePreset.ReaderDefaults, "리더 설정 우선"),
        new(StylePreset.PreserveWhitespace, "원문 가로 공백 유지"), new(StylePreset.Custom, "전자잉크 사용자 CSS")
    });
    private readonly ComboBox indent = Ui.Choices("들여쓰기", Indents);
    private readonly ComboBox spacing = Ui.Choices("줄 간격", LineHeights);
    private readonly TextBox pattern = new() { Dock = DockStyle.Fill, MaxLength = 2000, AccessibleName = "챕터 정규식" };
    private readonly CheckBox trimLeading = new() { Text = "시작 빈 줄 제거", AutoSize = true };
    private readonly CheckBox trimTrailing = new() { Text = "끝 빈 줄 제거", AutoSize = true };
    private readonly CheckBox recursive = new() { Text = "하위 폴더 포함", AutoSize = true };
    private readonly CheckBox overwrite = new() { Text = "기존 EPUB 덮어쓰기", AutoSize = true };
    private readonly CheckBox ncx = new() { Text = "구형 리더용 NCX 목차 추가", AutoSize = true };
    private readonly ComboBox destination = Ui.Choices("저장 위치", new Choice<bool>[]
    {
        new(false, "지정한 출력 폴더"), new(true, "각 원본 TXT 폴더")
    });
    private readonly NumericUpDown target = SizeBox("XHTML 목표 크기", 512, 256);
    private readonly NumericUpDown maximum = SizeBox("XHTML 최대 크기", 512, 512);
    private readonly NumericUpDown parallelism = SizeBox("동시 변환 수", 4, 1);
    private readonly Button editCss = Ui.Button("CSS 편집…");
    private readonly Button preserveLines = Ui.Button("원문 빈 줄도 유지");
    private readonly Button advancedToggle = Ui.Button("고급 설정");
    private readonly Button cleanupButton = Ui.Button("원문 정리…");
    private readonly Panel general = new() { Dock = DockStyle.Fill, BackColor = Ui.Paper, AutoScroll = true };
    private readonly Panel advanced = new() { Dock = DockStyle.Fill, BackColor = Ui.Paper, AutoScroll = true, Visible = false };
    private readonly Label heading = Ui.Label("변환 설정", Ui.Strong);
    private string? customCss;
    private bool showAdvanced;
    private bool changing;
    private TextCleanupRules cleanupRules;
    private int cleanupLength = ConversionOptions.DefaultParagraphLength;

    internal event EventHandler? OptionsChanged;
    internal event EventHandler? CleanupEdited;
    internal bool UseSourceFolder => Ui.Selected<bool>(destination);
    internal bool RecursiveFolders => recursive.Checked;
    internal int Parallelism => (int)parallelism.Value;

    internal OptionPanel()
    {
        Dock = DockStyle.Fill;
        BackColor = Ui.Paper;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(heading, 0, 0);
        header.Controls.Add(advancedToggle, 1, 0);
        var content = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        content.Controls.AddRange([general, advanced]);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(content, 0, 1);
        Controls.Add(layout);

        var basicFields = Ui.Fields();
        basicFields.Padding = new Padding(1, 2, 3, 2);
        basicFields.ColumnStyles[0].SizeType = SizeType.Percent;
        basicFields.ColumnStyles[0].Width = 100;
        basicFields.ColumnStyles[1].SizeType = SizeType.AutoSize;
        Ui.Field(basicFields, "출력 형식", StaticValue("EPUB 3"));
        Ui.Field(basicFields, "인코딩", Compact(encoding, 134));
        Ui.Field(basicFields, "문단 처리", Compact(cleanupButton, 134));
        Ui.Field(basicFields, "연속 빈 줄", Compact(blankLines, 134));
        Ui.Field(basicFields, "들여쓰기", Compact(indent, 134));
        Ui.Field(basicFields, "줄 간격", Compact(spacing, 134));
        Ui.Field(basicFields, "파일 분할 (KiB)", Compact(target, 134));
        Ui.Field(basicFields, "목차 생성", Compact(chapters, 134));
        Ui.Field(basicFields, "정규식", Compact(pattern, 205));
        Ui.Field(basicFields, "프리셋", Compact(style, 170));
        var styleActions = Ui.Buttons(editCss, preserveLines);
        Ui.Field(basicFields, string.Empty, styleActions);
        general.Controls.Add(basicFields);

        var advancedFields = Ui.Fields();
        Ui.Field(advancedFields, "저장 위치", destination);
        Ui.Field(advancedFields, "최대 KiB", maximum);
        Ui.Field(advancedFields, "동시 변환", parallelism);
        Ui.Field(advancedFields, string.Empty, overwrite);
        Ui.Field(advancedFields, string.Empty, ncx);
        Ui.Field(advancedFields, string.Empty, recursive);
        Ui.Field(advancedFields, string.Empty, trimLeading);
        Ui.Field(advancedFields, string.Empty, trimTrailing);
        advanced.Controls.Add(advancedFields);

        foreach (var box in new[] { encoding, blankLines, chapters, style, destination, indent, spacing })
            box.SelectedIndexChanged += Changed;
        foreach (var check in new[] { trimLeading, trimTrailing, recursive, overwrite, ncx })
            check.CheckedChanged += Changed;
        foreach (var number in new[] { target, maximum, parallelism })
            number.ValueChanged += Changed;
        pattern.TextChanged += Changed;
        cleanupButton.Click += (_, _) =>
        {
            using var cleanup = new TextCleanupForm(cleanupRules, cleanupLength);
            if (cleanup.ShowDialog(FindForm()) != DialogResult.OK)
                return;
            cleanupRules = cleanup.Rules;
            cleanupLength = cleanup.ParagraphLength;
            UpdateCleanupButton();
            Changed(this, EventArgs.Empty);
            CleanupEdited?.Invoke(this, EventArgs.Empty);
        };
        advancedToggle.Click += (_, _) =>
        {
            showAdvanced = !showAdvanced;
            advancedToggle.Text = showAdvanced ? "기본 설정" : "고급 설정";
            heading.Text = showAdvanced ? "고급 설정" : "변환 설정";
            advanced.Visible = showAdvanced;
            general.Visible = !showAdvanced;
        };
        editCss.Click += (_, _) =>
        {
            using var dialog = new SettingsForm(customCss);
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            {
                customCss = dialog.Css;
                Changed(this, EventArgs.Empty);
            }
        };
        preserveLines.Click += (_, _) => Ui.Select(blankLines, BlankLineMode.Preserve);
        Changed(this, EventArgs.Empty);
    }

    internal ConversionOptions Read() => new(Ui.Selected<string>(encoding), Ui.Selected<BlankLineMode>(blankLines),
        Ui.Selected<ChapterMode>(chapters), (int)target.Value * 1024, (int)maximum.Value * 1024)
    {
        Cleanup = cleanupRules, ParagraphLength = cleanupLength,
        TrimLeadingBlankLines = trimLeading.Checked, TrimTrailingBlankLines = trimTrailing.Checked,
        ChapterPattern = pattern.Text, Style = Ui.Selected<StylePreset>(style), CustomCss = customCss,
        ParagraphIndentEm = Ui.Selected<StylePreset>(style) == StylePreset.Custom ? null : Ui.Selected<decimal?>(indent),
        LineHeight = Ui.Selected<StylePreset>(style) == StylePreset.Custom ? null : Ui.Selected<decimal?>(spacing),
        Overwrite = overwrite.Checked, IncludeNcx = ncx.Checked
    };

    internal void Apply(AppSettings settings)
    {
        var value = settings.Conversion;
        cleanupRules = value.Cleanup;
        cleanupLength = value.ParagraphLength;
        UpdateCleanupButton();
        customCss = value.CustomCss;
        Ui.Select(encoding, value.EncodingName);
        Ui.Select(blankLines, value.BlankLines);
        Ui.Select(chapters, value.Chapters);
        Ui.Select(style, value.Style);
        Ui.Select(indent, value.ParagraphIndentEm);
        Ui.Select(spacing, value.LineHeight);
        Ui.Select(destination, settings.UseSourceFolder);
        pattern.Text = value.ChapterPattern ?? string.Empty;
        trimLeading.Checked = value.TrimLeadingBlankLines;
        trimTrailing.Checked = value.TrimTrailingBlankLines;
        overwrite.Checked = value.Overwrite;
        ncx.Checked = value.IncludeNcx;
        recursive.Checked = settings.RecursiveFolders;
        target.Value = value.TargetXhtmlBytes / 1024;
        maximum.Value = value.MaxXhtmlBytes / 1024;
        parallelism.Value = settings.Parallelism;
        Changed(this, EventArgs.Empty);
    }

    private void UpdateCleanupButton()
    {
        int count = System.Numerics.BitOperations.PopCount((uint)cleanupRules);
        cleanupButton.Text = count == 0 ? "원문 정리…" : $"원문 정리 ({count})…";
    }

    private void Changed(object? sender, EventArgs args)
    {
        if (changing)
            return;
        var preset = Ui.Selected<StylePreset>(style);
        pattern.Enabled = Ui.Selected<ChapterMode>(chapters) == ChapterMode.Regex;
        pattern.Visible = pattern.Enabled;
        var fields = (TableLayoutPanel)pattern.Parent!;
        fields.GetControlFromPosition(0, fields.GetRow(pattern))!.Visible = pattern.Enabled;
        editCss.Visible = preset == StylePreset.Custom;
        preserveLines.Visible = preset == StylePreset.PreserveWhitespace;
        indent.Enabled = spacing.Enabled = preset != StylePreset.Custom;
        changing = true;
        try
        {
            string defaultText = preset == StylePreset.Custom ? "사용자 CSS" : "리더 설정 사용";
            SetDefaultCaption(indent, preset == StylePreset.KoreanNovel ? "0.5em (기본)" : defaultText);
            SetDefaultCaption(spacing, preset == StylePreset.KoreanNovel ? "1.25 (기본)" : defaultText);
        }
        finally { changing = false; }
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void SetDefaultCaption(ComboBox box, string caption)
    {
        if (((Choice<decimal?>)box.Items[0]!).Label == caption)
            return;
        int selection = box.SelectedIndex;
        box.Items[0] = new Choice<decimal?>(null, caption);
        box.SelectedIndex = selection;
    }

    private static Control Compact(Control control, int width)
    {
        control.Dock = DockStyle.None;
        control.Anchor = AnchorStyles.Right;
        control.Width = width;
        return control;
    }

    private static Label StaticValue(string text)
    {
        var label = Ui.Label(text);
        label.MinimumSize = new Size(0, 24);
        label.TextAlign = ContentAlignment.MiddleRight;
        label.Anchor = AnchorStyles.Right;
        return label;
    }

    private static NumericUpDown SizeBox(string name, int max, int value) => new()
    {
        Minimum = 1, Maximum = max, Value = value, Dock = DockStyle.Fill, AccessibleName = name
    };
}

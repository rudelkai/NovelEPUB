namespace NovelEpub.WinForms;

internal sealed partial class ReadingSettingsDialog
{
    // All edits stay in this dialog until Apply. Both tabs show the same draft.
    private readonly Dictionary<PaperTemplate, ReaderPalette> palettes;
    private readonly List<Action> paletteViews = [];
    private bool syncingPalette;

    private static string TemplateLabel(PaperTemplate slot) => slot switch
    {
        PaperTemplate.Paper => "종이",
        PaperTemplate.White => "흰색",
        PaperTemplate.Night => "밤",
        PaperTemplate.HighContrast => "고대비",
        PaperTemplate.User1 => "사용자 1",
        PaperTemplate.User2 => "사용자 2",
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    private ReaderPalette? SavedColors(PaperTemplate slot) =>
        palettes.GetValueOrDefault(slot) ?? ReaderPalette.Original(slot);

    private void RefreshColors()
    {
        syncingPalette = true;
        try { foreach (var update in paletteViews) update(); }
        finally { syncingPalette = false; }
    }

    private void EditColor(ReaderOptions updated)
    {
        if (building || syncingPalette) return;
        Change(updated);
        if (current.Template is PaperTemplate.User1 or PaperTemplate.User2)
            palettes[current.Template] = ReaderPalette.From(current);
        RefreshColors();
    }

    private void SelectTemplate(PaperTemplate slot)
    {
        var colors = SavedColors(slot);
        if (colors == null) palettes[slot] = colors = ReaderPalette.From(current);
        Change(colors.Apply(current, slot));
        RefreshColors();
    }

    private void RestoreTemplate()
    {
        var slot = current.Template;
        palettes.Remove(slot);
        SelectTemplate(ReaderPalette.Original(slot) == null ? PaperTemplate.Paper : slot);
    }

    private void PaletteFields(bool advanced)
    {
        var choices = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            ColumnCount = 3, RowCount = 2, AccessibleName = "지면 색상 템플릿"
        };
        for (int i = 0; i < 3; i++) choices.ColumnStyles.Add(new(SizeType.Percent, 100f / 3));
        for (int i = 0; i < 2; i++) choices.RowStyles.Add(new(SizeType.Percent, 50));
        foreach (var slot in Enum.GetValues<PaperTemplate>())
        {
            var name = TemplateLabel(slot);
            var button = Ui.Button(name);
            button.AccessibleName = name + " 템플릿";
            button.Dock = DockStyle.Fill;
            button.Margin = new Padding(2);
            button.MinimumSize = new(0, LogicalToDeviceUnits(36));
            button.Click += (_, _) => SelectTemplate(slot);
            choices.Controls.Add(button, (int)slot % 3, (int)slot / 3);
            paletteViews.Add(() =>
            {
                var colors = SavedColors(slot);
                bool selected = slot == current.Template && colors != null;
                button.Text = (selected ? "✓  " : colors == null ? "＋ " : "") + name;
                var preview = colors?.Apply(current, slot);
                button.BackColor = preview?.ColorOf(preview.Paper) ?? Ui.Canvas;
                button.ForeColor = preview?.ColorOf(preview.Ink) ?? Ui.Muted;
                button.FlatAppearance.BorderSize = selected ? 2 : 1;
                button.FlatAppearance.BorderColor = selected ? Color.FromArgb(39, 132, 191) : Ui.Line;
                button.AccessibleDescription = selected ? "선택됨" : colors == null ? "현재 색상으로 만들기" : "색상 적용";
            });
        }
        Field("", choices);
        ColorField("배경색", o => o.Paper, value => EditColor(current with { Paper = value }));
        ColorField("글자색", o => o.Ink, value => EditColor(current with { Ink = value }));

        if (advanced)
        {
            ColorField("제목", o => o.Heading, value => EditColor(current with { Heading = value }));
            ColorField("링크", o => o.Link, value => EditColor(current with { Link = value }));
            ColorField("선택 영역", o => o.Selection, value => EditColor(current with { Selection = value }));
            var brightness = Number("본문 밝기 (%)", current.Brightness, 40, 130, 5,
                value => EditColor(current with { Brightness = (int)value }));
            paletteViews.Add(() => brightness.Value = current.Brightness);
        }

        var overwrite = Ui.Button("템플릿 덮어쓰기");
        overwrite.AccessibleName = "기본 템플릿 덮어쓰기";
        overwrite.Click += (_, _) =>
        {
            palettes[current.Template] = ReaderPalette.From(current);
            RefreshColors();
        };
        var restore = Ui.Button("기본색 복원");
        restore.AccessibleName = "선택한 템플릿 초기화";
        restore.Click += (_, _) => RestoreTemplate();
        var hint = Ui.Label("");
        Field("템플릿 관리", Ui.Buttons(overwrite, restore));
        Field("", hint);
        paletteViews.Add(() =>
        {
            var slot = current.Template;
            bool builtIn = ReaderPalette.Original(slot) != null;
            overwrite.Visible = builtIn;
            overwrite.Text = TemplateLabel(slot) + " 덮어쓰기";
            overwrite.Enabled = ReaderPalette.From(current) != SavedColors(slot);
            restore.Text = builtIn ? "기본색 복원" : TemplateLabel(slot) + " 비우기";
            restore.Enabled = palettes.ContainsKey(slot) || overwrite.Enabled;
            bool hasSpace = !palettes.ContainsKey(PaperTemplate.User1) || !palettes.ContainsKey(PaperTemplate.User2);
            hint.Text = !builtIn ? "색을 변경한 뒤 적용을 누르면 이 사용자 템플릿에 저장됩니다."
                : overwrite.Enabled ? "적용하면 현재 색을 사용합니다. 템플릿도 바꾸려면 덮어쓰기를 누르세요."
                : hasSpace ? "＋ 사용자 버튼을 누르면 현재 색상으로 새 템플릿을 만듭니다."
                : "사용자 템플릿을 선택하면 저장한 색상을 편집하거나 비울 수 있습니다.";
        });
        RefreshColors();
    }

    private void ColorField(string name, Func<ReaderOptions, string> get, Action<string> set)
    {
        var swatch = Ui.Button("색상 선택…");
        swatch.AccessibleName = name + " 선택";
        swatch.MinimumSize = new Size(LogicalToDeviceUnits(115), swatch.MinimumSize.Height);
        var code = new TextBox { AccessibleName = name + " 코드", Width = LogicalToDeviceUnits(92), MaxLength = 7 };
        swatch.Click += (_, _) =>
        {
            using var picker = new ColorDialog { Color = ColorTranslator.FromHtml(get(current)), FullOpen = true };
            if (picker.ShowDialog(this) == DialogResult.OK)
                set($"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}");
        };
        code.TextChanged += (_, _) =>
        {
            if (syncingPalette || building) return;
            string hex = "#" + code.Text.Trim().TrimStart('#');
            if (ReaderPalette.Hex(hex)) set(hex.ToUpperInvariant());
        };
        code.Leave += (_, _) =>
        {
            if (!building && !Disposing && !IsDisposed) RefreshColors();
        };
        Field(name, Ui.Buttons(swatch, code));
        paletteViews.Add(() =>
        {
            var hex = get(current);
            var color = ColorTranslator.FromHtml(hex);
            swatch.BackColor = color;
            swatch.ForeColor = (color.R * 299 + color.G * 587 + color.B * 114) > 145000 ? Color.Black : Color.White;
            if (!code.Focused || !string.Equals(code.Text.TrimStart('#'), hex[1..], StringComparison.OrdinalIgnoreCase))
                code.Text = hex;
        });
    }
}

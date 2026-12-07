namespace NovelEpub.WinForms;

internal sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

internal static class Ui
{
    internal static Color Ink => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(28, 28, 28);
    internal static Color Muted => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(87, 87, 83);
    internal static Color Canvas => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(248, 248, 247);
    internal static Color Paper => SystemColors.Window;
    internal static Color Line => SystemInformation.HighContrast ? SystemColors.ControlText : Color.FromArgb(222, 222, 220);
    internal static Color TableHeader => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(241, 241, 240);
    internal static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(33, 49, 63);
    internal static Color OnAccent => SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White;
    internal static Color ReaderPaper => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(217, 219, 209);
    internal static Color ReaderInk => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(48, 50, 45);
    internal static readonly Font Strong = new(SystemFonts.MessageBoxFont!.FontFamily, 10.5f, FontStyle.Bold);
    internal static readonly Font Reader = new("Malgun Gothic", 11f);
    internal static readonly Font ReaderBody = new("Malgun Gothic", 14f, FontStyle.Bold);

    internal static Button Button(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(55, 29), Padding = new Padding(7, 0, 7, 0),
            Margin = new Padding(0, 0, 5, 0), FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderColor = Line;
        void ApplyColors()
        {
            button.BackColor = primary && button.Enabled ? Accent : Paper;
            button.ForeColor = primary && button.Enabled ? OnAccent : Ink;
        }
        ApplyColors();
        button.EnabledChanged += (_, _) => ApplyColors();
        return button;
    }

    internal static Label Label(string text, Font? font = null) => new()
    {
        Text = text, AutoSize = true, ForeColor = font is null ? Muted : Ink,
        Font = font ?? SystemFonts.MessageBoxFont, Anchor = AnchorStyles.Left
    };

    internal static ComboBox Choices<T>(string accessibleName, IEnumerable<Choice<T>> choices)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = accessibleName };
        box.Items.AddRange(choices.Cast<object>().ToArray());
        box.SelectedIndex = 0;
        return box;
    }

    internal static T Selected<T>(ComboBox control) => ((Choice<T>)control.SelectedItem!).Value;

    internal static void Select<T>(ComboBox control, T value)
    {
        int index = control.Items.Cast<Choice<T>>().ToList().FindIndex(item => EqualityComparer<T>.Default.Equals(item.Value, value));
        control.SelectedIndex = Math.Max(index, 0);
    }

    internal static TableLayoutPanel Fields(int labelWidth = 93) => new()
    {
        ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top,
        Padding = new Padding(10, 8, 10, 6),
        ColumnStyles = { new ColumnStyle(SizeType.Absolute, labelWidth), new ColumnStyle(SizeType.Percent, 100) }
    };

    internal static void Field(TableLayoutPanel table, string caption, Control field)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (caption.Length == 0)
        {
            table.Controls.Add(field, 0, row);
            table.SetColumnSpan(field, 2);
            return;
        }
        table.Controls.Add(Label(caption), 0, row);
        table.Controls.Add(field, 1, row);
    }

    internal static FlowLayoutPanel Buttons(params Control[] buttons)
    {
        var flow = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            WrapContents = false, Margin = Padding.Empty
        };
        flow.Controls.AddRange(buttons);
        return flow;
    }

    internal static Panel Card(Control content, Color? background = null)
    {
        var card = new CardPanel
        {
            Dock = DockStyle.Fill,
            BackColor = background ?? Paper,
            Margin = Padding.Empty,
            Padding = new Padding(8)
        };
        card.Controls.Add(content);
        return card;
    }

    private sealed class CardPanel : Panel
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 12 || Height < 12)
                return;
            using var pen = new Pen(Line);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawRoundedRectangle(pen, new Rectangle(0, 0, Width - 1, Height - 1), new Size(5, 5));
        }
    }
}

using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

internal sealed class CoverPicker : UserControl
{
    private readonly TextBox path = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AccessibleName = "표지 이미지 경로",
        PlaceholderText = "표지 없음"
    };
    private readonly CheckBox includePage = new() { Text = "본문 앞에 표지 페이지 표시", AutoSize = true, Checked = true };

    internal CoverOptions? Value => path.Text.Length == 0 ? null : new(path.Text, includePage.Checked);
    internal event EventHandler? ImageChanged;

    internal CoverPicker(CoverOptions? cover = null)
    {
        Dock = DockStyle.Fill;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var pick = Ui.Button("선택…");
        var reset = Ui.Button("해제");
        var box = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
        box.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        box.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        box.Controls.Add(path, 0, 0);
        box.Controls.Add(Ui.Buttons(pick, reset), 1, 0);
        box.Controls.Add(includePage, 0, 1);
        box.SetColumnSpan(includePage, 2);
        Controls.Add(box);
        path.Text = cover?.Path ?? string.Empty;
        includePage.Checked = cover?.IncludePage ?? true;
        includePage.Enabled = reset.Enabled = cover is not null;
        path.TextChanged += (_, _) =>
        {
            includePage.Enabled = reset.Enabled = path.Text.Length > 0;
            ImageChanged?.Invoke(this, EventArgs.Empty);
        };
        pick.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = "표지 이미지 선택", Filter = "PNG 및 JPEG (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg",
                RestoreDirectory = true, CheckFileExists = true
            };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
                path.Text = dialog.FileName;
        };
        reset.Click += (_, _) => path.Clear();
    }
}

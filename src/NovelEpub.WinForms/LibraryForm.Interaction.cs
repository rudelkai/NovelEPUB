using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal sealed partial class LibraryForm
{
    private static Color SelectionBackground => SystemInformation.HighContrast
        ? SystemColors.Highlight : Color.FromArgb(222, 236, 248);
    private static Color SelectionText => SystemInformation.HighContrast
        ? SystemColors.HighlightText : Color.FromArgb(20, 57, 91);

    private Control BuildToolbar(Button add, Button addFolder, Button convert, Button options)
    {
        hints.SetToolTip(add, "TXT 또는 EPUB 추가  (Ctrl+O)");
        hints.SetToolTip(convert, "TXT → EPUB, EPUB → TXT, 일괄 변환 및 강제 재변환");
        hints.SetToolTip(cover, "선택한 도서의 표지 이미지 지정 또는 해제");
        hints.SetToolTip(edit, "제목, 저자, 시리즈, 권수, 태그 수정");
        hints.SetToolTip(rename, "도서 제목과 라이브러리의 관리 파일 이름 변경  (F2)");
        hints.SetToolTip(remove, "도서와 변환 기록을 영구 삭제합니다.  (Delete)");
        hints.SetToolTip(restore, "선택 도서를 보관함에서 복원합니다.");
        hints.SetToolTip(read, "TXT 또는 EPUB 읽기  (Enter)");
        hints.SetToolTip(profile, "선택한 도서의 변환 설정과 표지");
        hints.SetToolTip(folder, "도서가 저장된 폴더 열기");
        hints.SetToolTip(libraryPath, "라이브러리 폴더 열기");
        libraryPath.Cursor = Cursors.Hand;
        libraryPath.Click += (_, _) =>
        {
            try { OpenWithSystem(library.Root); }
            catch (Exception ex) when (IsOperationalError(ex)) { ShowError(ex); }
        };

        var toolbar = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8)
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        addFolder.Margin = convert.Margin = new Padding(0, 0, 12, 0);
        var buttons = Ui.Buttons(add, addFolder, convertSelected, restore, convert, edit, read, export, remove);
        toolbar.Controls.Add(buttons, 0, 0);
        toolbar.Controls.Add(options, 1, 0);
        return toolbar;
    }

    private Control BuildSearchBar()
    {
        var bar = new TableLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 5, Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(5, 3, 0, 3), BackColor = Ui.Paper
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var label = Ui.Label("검색");
        label.Click += (_, _) => search.Focus();
        bar.Controls.Add(label, 0, 0);
        bar.Controls.Add(search, 1, 0);
        bar.Controls.Add(resetFilters, 2, 0);
        bar.Controls.Add(listMode, 3, 0);
        bar.Controls.Add(coverMode, 4, 0);
        hints.SetToolTip(listMode, "목록 보기");
        hints.SetToolTip(coverMode, "표지 보기");
        listMode.Click += (_, _) => SwitchView(false);
        coverMode.Click += (_, _) => SwitchView(true);
        hints.SetToolTip(resetFilters, "검색어와 필터 초기화  (Esc)");
        resetFilters.Click += async (_, _) => await ResetFiltersAsync();
        return bar;
    }

    private async Task ResetFiltersAsync()
    {
        debounce.Stop();
        binding = true;
        try
        {
            search.Clear();
            filter = new(BookFilter.All);
            if (filters.Items.Count > 0)
                filters.SelectedIndex = filters.TopIndex = 0;
        }
        finally { binding = false; }
        await RefreshAsync();
        search.Focus();
    }

    private void DrawFilter(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= filters.Items.Count)
            return;
        var option = (Choice<FilterSelection>)filters.Items[e.Index]!;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        var area = e.Bounds;
        using var brush = new SolidBrush(selected ? SelectionBackground : Ui.Paper);
        e.Graphics.FillRectangle(brush, area);
        area.Inflate(-filters.LogicalToDeviceUnits(8), 0);
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        string caption = option.Label;
        if (option.Value is { Author: null, Tag: null, Series: null } && facets is not null)
        {
            caption = caption[..caption.LastIndexOf("  ", StringComparison.Ordinal)];
            string count = facets.Counts[option.Value.Status].ToString("N0");
            TextRenderer.DrawText(e.Graphics, count, e.Font, area, selected ? SelectionText : Ui.Muted,
                flags | TextFormatFlags.Right);
            area.Width = Math.Max(0, area.Width - TextRenderer.MeasureText(count, e.Font).Width - 4);
        }
        TextRenderer.DrawText(e.Graphics, caption, e.Font, area, selected ? SelectionText : Ui.Ink, flags);
        e.DrawFocusRectangle();
    }

    private Task OpenOrPreviewAsync() => ReadAsync();

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            search.Focus();
            search.SelectAll();
            return true;
        }
        if (keyData == Keys.Escape && (search.TextLength != 0 || filter != new FilterSelection(BookFilter.All)))
        {
            resetFilters.PerformClick();
            return true;
        }
        if (active is null)
        {
            if (keyData == (Keys.Control | Keys.O))
            {
                _ = PickFilesAsync();
                return true;
            }
            if (grid.ContainsFocus || shelf.ContainsFocus)
            {
                var button = keyData switch
                {
                    Keys.Enter => read,
                    Keys.Control | Keys.Enter => convertSelected,
                    Keys.F2 => rename,
                    Keys.Delete => remove,
                    _ => null
                };
                if (button is not null)
                {
                    button.PerformClick();
                    return true;
                }
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private Task RenameAsync() => Current is { } row ? WorkAsync("도서 이름 변경", async token =>
    {
        if (ReaderBusy(row.Id)) return null;
        var book = await Task.Run(() => library.GetBook(row.Id), token);
        using var dialog = new Form
        {
            Text = "도서 이름 변경", StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
            ClientSize = new Size(490, 126), Padding = new Padding(14), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false
        };
        var name = new TextBox { Text = row.Title, AccessibleName = "새 도서 이름", Dock = DockStyle.Top };
        var note = Ui.Label("라이브러리 폴더와 관리 파일 이름도 변경합니다. 외부 원본은 유지됩니다.");
        note.Margin = new Padding(0, 8, 0, 9);
        var save = Ui.Button("변경", true);
        var cancelRename = Ui.Button("취소");
        save.DialogResult = DialogResult.OK;
        cancelRename.DialogResult = DialogResult.Cancel;
        dialog.AcceptButton = save;
        dialog.CancelButton = cancelRename;
        name.TextChanged += (_, _) => save.Enabled = !string.IsNullOrWhiteSpace(name.Text);
        var layout = StackLayout();
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(name, 0, 0);
        layout.Controls.Add(note, 0, 1);
        layout.Controls.Add(Ui.Buttons(save, cancelRename), 0, 2);
        dialog.Controls.Add(layout);
        dialog.Shown += (_, _) => { name.Focus(); name.SelectAll(); };
        if (dialog.ShowDialog(this) != DialogResult.OK || name.Text.Trim() == row.Title)
            return null;
        var metadata = book.Metadata with { Title = name.Text.Trim() };
        await Task.Run(() => library.Edit(row.Id, metadata, book.Description, book.Tags), token);
        return "도서 이름을 변경했습니다.";
    }) : Task.CompletedTask;
}

using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal sealed partial class LibraryForm : Form
{
    private const int StatusColumn = 4;
    private BookLibrary library;
    private readonly SettingsStore store;
    private AppSettings settings;
    private readonly TextBox search = new()
    {
        Dock = DockStyle.Fill, PlaceholderText = "제목, 저자, 시리즈, 태그, 파일명 검색  (Ctrl+F)", AccessibleName = "도서 검색",
        BorderStyle = BorderStyle.None, Margin = new Padding(6, 6, 4, 2)
    };
    private readonly ListBox filters = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false,
        DrawMode = DrawMode.OwnerDrawFixed, AccessibleName = "라이브러리 필터"
    };
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, VirtualMode = true, MultiSelect = true, RowHeadersVisible = false,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None,
        BorderStyle = BorderStyle.None, AccessibleName = "도서 목록"
    };
    private readonly Label detailTitle = Ui.Label("도서를 선택하세요", Ui.Strong);
    private readonly Label emptyList = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ui.Muted,
        BackColor = Ui.Paper, Visible = false, AccessibleName = "목록 안내"
    };
    private readonly TextBox detail = new()
    {
        Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None, AccessibleName = "선택 도서 상세"
    };
    private readonly Label summary = Ui.Label("");
    private readonly Label libraryPath = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true,
        ForeColor = Ui.Muted, UseMnemonic = false, AccessibleName = "라이브러리 경로"
    };
    private readonly Label work = Ui.Label("변환 작업 없음");
    private readonly ProgressBar itemProgress = new() { Width = 140, Height = 12, AccessibleName = "파일 진행률" };
    private readonly ProgressBar totalProgress = new() { Width = 140, Height = 12, AccessibleName = "전체 진행률" };
    private readonly System.Windows.Forms.Timer debounce = new() { Interval = 250 };
    private readonly Button cancel = Ui.Button("취소");
    private readonly Button folder = Ui.Button("폴더 열기");
    private readonly Button rename = Ui.Button("이름 변경");
    private readonly Button profile = Ui.Button("변환 설정");
    private readonly Button cover = Ui.Button("표지 설정");
    private readonly ViewButton listMode = new(false);
    private readonly ViewButton coverMode = new(true);
    private readonly CoverShelf shelf;
    private readonly Button history = Ui.Button("변환 기록");
    private readonly Button preview = Ui.Button("원문 미리보기");
    private readonly Button more = Ui.Button("도서 관리 ▾");
    private readonly Button convertSelected;
    private readonly Button read;
    private readonly Button edit;
    private readonly Button export;
    private readonly Button remove;
    private readonly Button restore;
    private readonly Button resetFilters = Ui.Button("초기화");
    private readonly System.ComponentModel.Container menuComponents = new();
    private readonly ToolTip hints;
    private readonly List<Control> operationControls = [];
    private readonly List<Image> toolbarIcons = [];
    private readonly string? initialNotice;
    private readonly Dictionary<string, int> rowIndexes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> conversionStatuses = new(StringComparer.Ordinal);
    private IReadOnlyList<BookRow> books = [];
    private CancellationTokenSource? active;
    private LibraryFacets? facets;
    private FilterSelection filter = new(BookFilter.All);
    private BookSort sort = BookSort.Title;
    private bool descending;
    private bool binding;
    private int queryVersion;
    private int detailVersion;
    private int epoch;

    private sealed record FilterSelection(BookFilter Status, string? Tag = null, string? Author = null, string? Series = null);
    private LibraryProfile Defaults => new(settings.Conversion);
    private BookRow? Current
    {
        get
        {
            int index = grid.CurrentCell is { Selected: true } cell ? cell.RowIndex :
                grid.Rows.GetFirstRow(DataGridViewElementStates.Selected);
            return index >= 0 && index < books.Count ? books[index] : null;
        }
    }
    private bool Archived => filter.Status == BookFilter.Archived;
    private int SelectionCount => grid.Rows.GetRowCount(DataGridViewElementStates.Selected);
    private BookRow[] Selected => SelectedBooks().ToArray();

    private IEnumerable<BookRow> SelectedBooks()
    {
        const DataGridViewElementStates selected = DataGridViewElementStates.Selected;
        for (int index = grid.Rows.GetFirstRow(selected); index >= 0; index = grid.Rows.GetNextRow(index, selected))
            yield return books[index];
    }

    internal LibraryForm(BookLibrary library, SettingsStore store, AppSettings settings, string? notice = null)
    {
        this.library = library;
        this.store = store;
        this.settings = settings;
        shelf = new(this);
        initialNotice = notice;
        hints = new ToolTip(menuComponents);
        libraryPath.Text = library.Root;
        Text = $"{Ui.AppTitle} — Library";
        ClientSize = new Size(1140, 750);
        MinimumSize = new Size(860, 570);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont!;
        ConfigureWindowPlacement();
        using (var icon = typeof(LibraryForm).Assembly.GetManifestResourceStream("NovelEPUB.ico"))
            if (icon is not null)
                Icon = new Icon(icon);
        BackColor = Ui.Canvas;
        AllowDrop = true;

        var add = ToolbarButton("도서 추가", '\uE710', PickFilesAsync);
        var addFolder = ToolbarButton("폴더 추가", '\uE8F4', PickDirectoryAsync);
        convertSelected = ToolbarButton("선택 변환", '\uE768', () => CanConvertText
            ? ConvertAsync(ConversionScope.Selected) : ExtractTextAsync(), primary: true);
        var convert = ToolbarButton("변환 ▾", '\uE72C');
        edit = ToolbarButton("정보 수정", '\uE70F', EditAsync);
        read = ToolbarButton("읽기", '\uE736', OpenOrPreviewAsync);
        export = ToolbarButton("내보내기", '\uE896', ExportAsync);
        remove = ToolbarButton("삭제", '\uE74D', DeleteAsync);
        restore = ToolbarButton("복원", '\uE7A7', ArchiveAsync);
        var options = ToolbarButton("설정 ▾", '\uE713');
        WireMenus(convert, options);
        var toolbar = BuildToolbar(add, addFolder, convert, options);
        var searchBar = BuildSearchBar();

        filters.BackColor = Ui.Paper;
        filters.ForeColor = Ui.Ink;
        filters.DrawItem += DrawFilter;
        filters.ItemHeight = Math.Max(32, Font.Height + 12);
        filters.FontChanged += (_, _) => filters.ItemHeight = Math.Max(filters.ItemHeight, filters.Font.Height + 12);
        filters.DpiChangedAfterParent += (_, _) => filters.ItemHeight = Math.Max(filters.LogicalToDeviceUnits(32), filters.Font.Height + 12);
        grid.BackgroundColor = Ui.Paper;
        grid.GridColor = Ui.Line;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = 36;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Ui.TableHeader;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Ui.Ink;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Ui.TableHeader;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Ui.Ink;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(5, 0, 5, 0);
        grid.DefaultCellStyle.BackColor = Ui.Paper;
        grid.DefaultCellStyle.ForeColor = Ui.Ink;
        grid.DefaultCellStyle.Padding = new Padding(5, 0, 3, 0);
        grid.DefaultCellStyle.SelectionBackColor = SelectionBackground;
        grid.DefaultCellStyle.SelectionForeColor = SelectionText;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.RowTemplate.Height = 33;
        Column("제목", BookSort.Title, 184, true);
        Column("저자", BookSort.Author, 88);
        Column("시리즈·권수", BookSort.Series, 112);
        Column("형식", BookSort.Format, 81);
        Column("상태", BookSort.Status, 122);
        Column("최근 변환", BookSort.Converted, 112);
        Column("등록일", BookSort.Added, 106);
        Column("크기", BookSort.Size, 100);
        UpdateColumnHeaders();
        FitColumnHeaders();
        grid.DpiChangedAfterParent += (_, _) => FitColumnHeaders();
        grid.FontChanged += (_, _) => FitColumnHeaders();

        detail.BackColor = Ui.Paper;
        detail.ForeColor = Ui.Muted;
        detailTitle.AutoSize = false;
        detailTitle.UseMnemonic = false;
        detailTitle.AutoEllipsis = true;
        detailTitle.Dock = DockStyle.Fill;
        detailTitle.TextAlign = ContentAlignment.MiddleLeft;
        var details = StackLayout();
        details.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        details.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        details.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var titleRow = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4) };
        history.Dock = DockStyle.Right;
        titleRow.Controls.Add(detailTitle);
        titleRow.Controls.Add(history);
        details.Controls.Add(titleRow, 0, 0);
        details.Controls.Add(detail, 0, 1);
        var detailButtons = Ui.Buttons(rename, cover, folder, preview, profile, more);
        foreach (Button button in detailButtons.Controls)
        {
            button.Padding = new Padding(3, 0, 3, 0);
            button.Margin = new Padding(0, 0, 3, 0);
        }
        details.Controls.Add(detailButtons, 0, 2);

        var middle = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2,
            Size = new Size(810, 480), Panel1MinSize = 100, Panel2MinSize = 125, SplitterWidth = 8, SplitterDistance = 308,
            Margin = Padding.Empty };
        middle.Panel1.Controls.Add(grid);
        middle.Panel1.Controls.Add(shelf);
        middle.Panel1.Controls.Add(emptyList);
        emptyList.BringToFront();
        middle.Panel2.Controls.Add(Ui.Card(details));
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, Size = new Size(1000, 480),
            Panel1MinSize = 135, Panel2MinSize = 500, SplitterWidth = 9, SplitterDistance = 182, Margin = Padding.Empty };
        var sidebar = Ui.Card(filters);
        sidebar.Padding = new Padding(4);
        split.Panel1.Controls.Add(sidebar);
        split.Panel2.Controls.Add(middle);

        var footer = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        footer.Controls.Add(summary, 0, 0);
        footer.Controls.Add(Ui.Buttons(work, itemProgress, totalProgress, cancel), 1, 0);
        footer.Controls.Add(libraryPath, 0, 1);
        footer.SetColumnSpan(libraryPath, 2);
        itemProgress.Margin = totalProgress.Margin = new Padding(5, 9, 5, 0);

        var layout = StackLayout();
        layout.Padding = new Padding(12, 9, 12, 9);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(searchBar, 0, 1);
        layout.Controls.Add(split, 0, 2);
        layout.Controls.Add(footer, 0, 3);
        Controls.Add(layout);
        ApplyView(settings.CoverView);

        Shown += async (_, _) => await InitializeAsync();
        HandleCreated += (_, _) => WindowCaption.Apply(Handle);
        filters.SelectedIndexChanged += async (_, _) =>
        {
            if (!binding && filters.SelectedItem is Choice<FilterSelection> item && item.Value != filter)
            {
                filter = item.Value;
                await RefreshAsync();
            }
        };
        search.TextChanged += (_, _) => { if (!binding) { debounce.Stop(); debounce.Start(); } };
        debounce.Tick += async (_, _) => { debounce.Stop(); await RefreshAsync(); };
        grid.CellValueNeeded += ReadBookCell;
        grid.CellFormatting += FormatBookStatus;
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.ColumnIndex == StatusColumn && e.RowIndex >= 0 && e.RowIndex < books.Count && books[e.RowIndex].RecentFailure)
                e.ToolTipText = "최근 작업이 실패했거나 취소되었습니다. 변환 기록에서 확인할 수 있습니다.";
        };
        grid.SelectionChanged += async (_, _) => { if (!binding) await ShowDetailsAsync(); };
        grid.CellDoubleClick += async (_, e) => { if (e.RowIndex >= 0 && active is null) await OpenOrPreviewAsync(); };
        grid.ColumnHeaderMouseClick += async (_, e) =>
        {
            var requested = (BookSort)grid.Columns[e.ColumnIndex].Tag!;
            descending = sort == requested && !descending;
            sort = requested;
            await RefreshAsync();
        };
        rename.Click += async (_, _) => await RenameAsync();
        cover.Click += async (_, _) => await EditCoverAsync();
        folder.Click += async (_, _) => await OpenFolderAsync();
        profile.Click += async (_, _) => await EditProfileAsync();
        preview.Click += async (_, _) => await PreviewAsync();
        history.Click += async (_, _) => await HistoryAsync();
        cancel.Click += (_, _) => active?.Cancel();
        DragEnter += (_, e) =>
        {
            e.Effect = active is null && e.Data?.GetDataPresent(DataFormats.FileDrop) == true
                ? DragDropEffects.Copy : DragDropEffects.None;
        };
        DragDrop += async (_, e) =>
        {
            if (active is null && e.Data?.GetData(DataFormats.FileDrop) is string[] paths)
                await AddPathsAsync(paths);
        };
        FormClosing += (_, e) =>
        {
            if (active is null)
            {
                reader?.Close();
                return;
            }
            active.Cancel();
            e.Cancel = true;
            work.Text = "작업을 취소하는 중…";
        };
        SetActions();
    }

    private void ConfigureWindowPlacement()
    {
        if (settings.LibraryWindow is { Width: > 0, Height: > 0 } saved)
        {
            var target = saved.Target(Screen.FromPoint(Cursor.Position));
            StartPosition = FormStartPosition.Manual;
            Location = target.WorkingArea.Location;
            Load += (_, _) => saved.Restore(this, target);
        }
        else StartPosition = FormStartPosition.CenterScreen;

        bool maximized = false;
        Resize += (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized)
                maximized = WindowState == FormWindowState.Maximized;
        };
        // Ignore cancelled closes and let the reader save its own state first.
        FormClosed += (_, _) =>
        {
            var window = WindowPlacement.Capture(this, maximized);
            if (settings.LibraryWindow == window) return;
            try { store.Save(settings with { LibraryWindow = window }); }
            catch (Exception ex) when (IsOperationalError(ex))
            {
                MessageBox.Show(this, "라이브러리 창 위치를 저장하지 못했습니다. " + ex.Message,
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
    }

    private static TableLayoutPanel StackLayout() => new()
    {
        Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty,
        ColumnStyles = { new ColumnStyle(SizeType.Percent, 100) }
    };

    private Button ToolbarButton(string caption, char glyph, Func<Task>? action = null, bool primary = false)
    {
        var button = Ui.Button(caption, primary);
        button.MinimumSize = new Size(72, 56);
        button.Padding = new Padding(4, 0, 4, 0);
        button.Margin = new Padding(0, 0, 3, 0);
        button.FlatAppearance.BorderColor = primary ? Ui.Accent : Ui.Paper;
        button.TextImageRelation = TextImageRelation.ImageAboveText;
        var image = new Bitmap(20, 20);
        using (var graphics = Graphics.FromImage(image))
        using (var font = new Font("Segoe MDL2 Assets", 15, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(primary ? Ui.OnAccent : Ui.Ink))
        {
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            graphics.DrawString(glyph.ToString(), font, brush, 1, 1);
        }
        toolbarIcons.Add(image);
        button.Image = image;
        if (action is not null)
            button.Click += async (_, _) => await action();
        operationControls.Add(button);
        return button;
    }

    private void Column(string caption, BookSort value, int width, bool fill = false)
    {
        var column = new DataGridViewTextBoxColumn
        {
            HeaderText = caption, Width = width, MinimumWidth = fill ? 144 : 55, Tag = value,
            AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
            SortMode = DataGridViewColumnSortMode.Programmatic
        };
        column.HeaderCell.Tag = caption;
        grid.Columns.Add(column);
    }

    private void UpdateColumnHeaders()
    {
        foreach (DataGridViewColumn column in grid.Columns)
        {
            string caption = (string)column.HeaderCell.Tag!;
            column.HeaderText = (BookSort)column.Tag! == sort ? caption + (descending ? " ▼" : " ▲") : caption;
        }
    }

    private void FitColumnHeaders()
    {
        grid.ColumnHeadersDefaultCellStyle.Font = grid.Font;
        grid.ColumnHeadersHeight = Math.Max(grid.ColumnHeadersHeight, grid.Font.Height + 12);
        foreach (DataGridViewColumn column in grid.Columns)
        {
            string label = column.HeaderText;
            column.HeaderText = $"{column.HeaderCell.Tag} ▼";
            int preferred = column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, fixedHeight: false);
            column.HeaderText = label;
            column.MinimumWidth = Math.Max(column.MinimumWidth, preferred);
        }
    }

    private async Task InitializeAsync()
    {
        await RefreshAsync(reloadFacets: true);
        if (IsDisposed)
            return;
        await WorkAsync("도서 폴더와 파일 상태를 확인하는 중…", async token =>
        {
            var notices = await Task.Run(() => library.RecoverAsync(token), token);
            await Task.Run(() => library.ReconcileAsync(token: token), token);
            return ReportRecovery(notices, initialNotice);
        });
    }

    private string? ReportRecovery(IReadOnlyList<string> notices, string? message)
    {
        var lines = notices.Prepend(message).OfType<string>().Where(s => s.Length > 0).ToArray();
        if (lines.Length == 0)
            return null;
        if (!library.RecoveryRequired && lines.Length == 1 && lines[0].Length <= 45)
            return lines[0];
        ShowText("라이브러리 확인 결과", lines);
        return library.RecoveryRequired ? "작업 보류 · 파일 확인 후 전체 무결성 검사를 실행하세요." : "라이브러리 확인 완료";
    }

    private async Task RefreshAsync(bool reloadFacets = false, string? select = null)
    {
        int version = ++queryVersion;
        var target = library;
        var profile = Defaults;
        var chosen = filter;
        string query = search.Text;
        var order = sort;
        bool reverse = descending;
        try
        {
            var result = await Task.Run(() =>
            {
                var group = reloadFacets ? target.Facets(profile) : null;
                var matching = target.Search(profile, query, chosen.Status, chosen.Tag, chosen.Author, chosen.Series,
                    order, reverse, limit: null);
                return (Group: group, Books: matching);
            });
            if (IsDisposed || version != queryVersion)
                return;
            binding = true;
            try
            {
                if (result.Group is { } groups)
                {
                    facets = groups;
                    BindFilters(groups);
                }
                BindRows(result.Books.Rows, select);
                shelf.RefreshBooks(reloadFacets);
            }
            finally { binding = false; }
            await ShowDetailsAsync();
        }
        catch (Exception ex) when (IsOperationalError(ex))
        {
            if (!IsDisposed && version == queryVersion)
                ShowError(ex);
        }
    }

    private void BindRows(IReadOnlyList<BookRow> rows, string? selected)
    {
        string? current = selected ?? Current?.Id;
        var keep = selected is null && SelectionCount > 1 ? Selected : [];
        books = rows;
        rowIndexes.Clear();
        for (int index = 0; index < rows.Count; index++)
            rowIndexes[rows[index].Id] = index;
        grid.RowCount = rows.Count;
        grid.ClearSelection();
        if (rows.Count > 0)
        {
            int index = current is not null && rowIndexes.TryGetValue(current, out int found) ? found :
                keep.Where(b => rowIndexes.ContainsKey(b.Id)).Select(b => rowIndexes[b.Id]).FirstOrDefault();
            grid.CurrentCell = grid[0, index];
            grid.Rows[index].Selected = true;
            foreach (var row in keep)
                if (rowIndexes.TryGetValue(row.Id, out int other))
                    grid.Rows[other].Selected = true;
        }
        emptyList.Visible = rows.Count == 0;
        emptyList.Text = filter == new FilterSelection(BookFilter.All) && string.IsNullOrWhiteSpace(search.Text)
            ? "아직 등록한 도서가 없습니다.\r\n\r\nTXT나 EPUB 파일을 이곳에 끌어 놓거나 위에서 도서 추가를 누르세요."
            : "조건에 맞는 도서가 없습니다.\r\n\r\n검색어를 바꾸거나 초기화를 누르세요.";
        UpdateColumnHeaders();
        grid.Invalidate();
    }

    private void ReadBookCell(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= books.Count)
            return;
        var book = books[e.RowIndex];
        e.Value = (BookSort)grid.Columns[e.ColumnIndex].Tag! switch
        {
            BookSort.Title => book.Title,
            BookSort.Author => book.Author,
            BookSort.Series => book.Volume is { } volume ? $"{book.Series} · {volume:G}권" : book.Series,
            BookSort.Format => book.HasTxt && book.HasEpub ? "TXT, EPUB" : book.HasTxt ? "TXT" : "EPUB",
            BookSort.Status => conversionStatuses.TryGetValue(book.Id, out string? status) ? status : StatusLabel(book.Status),
            BookSort.Converted => DateOnlyText(book.LastConvertedUtc),
            BookSort.Added => DateOnlyText(book.AddedUtc),
            BookSort.Size => SizeText(book.SourceBytes + book.EpubBytes),
            _ => null
        };
    }

    private void FormatBookStatus(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.ColumnIndex != StatusColumn || e.RowIndex < 0 || e.RowIndex >= books.Count || SystemInformation.HighContrast)
            return;
        var book = books[e.RowIndex];
        if (conversionStatuses.ContainsKey(book.Id))
            return;
        e.CellStyle!.ForeColor = book.Status switch
        {
            BookStatus.Complete => Color.FromArgb(18, 112, 61),
            BookStatus.SettingsChanged or BookStatus.SourceChanged => Color.FromArgb(153, 68, 21),
            BookStatus.Failed or BookStatus.SourceMissing or BookStatus.EpubMissing => Color.FromArgb(163, 42, 42),
            _ => Ui.Muted
        };
    }

    private void SetConversionStatus(string id, string status)
    {
        conversionStatuses[id] = status;
        if (rowIndexes.TryGetValue(id, out int index))
            grid.InvalidateCell(StatusColumn, index);
        if (shelf.Visible)
            shelf.Invalidate();
    }

    private void BindFilters(LibraryFacets values)
    {
        var items = new List<Choice<FilterSelection>>();
        foreach (var (value, label) in new (BookFilter, string)[]
        {
            (BookFilter.All,"전체 도서"), (BookFilter.Complete,"변환 완료"), (BookFilter.Unconverted,"미변환"),
            (BookFilter.Stale,"재변환 필요"), (BookFilter.Errors,"오류"), (BookFilter.EpubMissing,"EPUB 누락·손상"),
            (BookFilter.SourceMissing,"원본 누락"), (BookFilter.Review,"연결 확인 필요"),
            (BookFilter.EpubOnly,"EPUB 전용"), (BookFilter.Archived,"보관함")
        })
            items.Add(new(new(value), $"{label}  {values.Counts[value]:N0}"));
        items.AddRange(values.Tags.Select(tag => new Choice<FilterSelection>(new(BookFilter.All, Tag: tag), $"태그 · {tag}")));
        items.AddRange(values.Authors.Select(author => new Choice<FilterSelection>(new(BookFilter.All, Author: author), $"저자 · {author}")));
        items.AddRange(values.Series.Select(series => new Choice<FilterSelection>(new(BookFilter.All, Series: series), $"시리즈 · {series}")));

        int topIndex = filters.TopIndex;
        filters.BeginUpdate();
        try
        {
            filters.Items.Clear();
            filters.Items.AddRange(items.ToArray());
            filters.SelectedIndex = items.FindIndex(item => item.Value == filter);
            filters.TopIndex = Math.Clamp(topIndex, 0, items.Count - 1);
        }
        finally { filters.EndUpdate(); }
    }

    private async Task ShowDetailsAsync()
    {
        int version = ++detailVersion;
        if (shelf.Visible)
            shelf.Invalidate();
        SetActions();
        int count = SelectionCount;
        summary.Text = $"전체 {facets?.Counts[BookFilter.All] ?? books.Count:N0}권 · 표시 {books.Count:N0}권" +
            (count > 0 ? $" · 선택 {count:N0}권" : "");
        if (count > 1)
        {
            detailTitle.Text = $"{count:N0}권 선택";
            detail.Text = (CanConvertText
                ? "선택 변환은 TXT가 있는 책에 적용됩니다. 이미 같은 설정으로 변환한 책은 건너뜁니다.\r\n"
                : "") + "EPUB이 있는 책은 우클릭으로 TXT 변환이나 EPUB 내보내기를 할 수 있습니다.";
            return;
        }
        if (Current is not { } row)
        {
            detailTitle.Text = "도서를 선택하세요";
            detail.Text = "도서 우클릭으로 작업 메뉴를 열 수 있습니다.    F2  이름 변경    ·    Delete  삭제";
            return;
        }
        detailTitle.Text = $"{row.Title}    ·    {StatusLabel(row.Status)}";
        detail.Text = StatusLabel(row.Status);
        var target = library;
        try
        {
            var book = await Task.Run(() => target.GetBook(row.Id));
            if (IsDisposed || version != detailVersion)
                return;
            var edition = book.Editions.FirstOrDefault();
            var lines = new List<string>
            {
                $"저자 {Display(book.Metadata.Author)}   ·   태그 {(book.Tags.Count == 0 ? "미분류" : string.Join(", ", book.Tags))}   ·   등록 {LocalDate(book.AddedUtc)}"
            };
            if (row.RecentFailure)
                lines.Add("최근 작업이 실패하거나 취소되었습니다. 변환 기록을 확인하세요.");
            if (edition is not null)
                lines.Add($"최근 변환 {LocalDate(row.LastConvertedUtc)}   ·   프리셋 {Display(edition.Preset)}   ·   인코딩 {Display(edition.Encoding)}");
            if (book.Source is { } source)
                foreach (var location in source.Locations)
                    lines.Add($"TXT  {SizeText(source.Bytes)}  ·  {FileLabel(location.Availability)}  ·  {target.Resolve(location)}");
            foreach (var item in book.Editions.Take(5))
                lines.Add($"EPUB  {SizeText(item.Bytes)}  ·  {FileLabel(item.Availability)}  ·  {target.Resolve(item)}");
            if (!string.IsNullOrWhiteSpace(book.Description))
                lines.Add(book.Description);
            if (edition?.Provenance == "manual_link")
                lines.Add("기존 EPUB 연결 · 과거 변환 설정 미확인");
            if (!string.IsNullOrWhiteSpace(edition?.Warnings))
                lines.Add(edition.Warnings);
            detail.Lines = lines.ToArray();
        }
        catch (Exception ex) when (IsOperationalError(ex))
        {
            if (!IsDisposed && version == detailVersion)
                detail.Text = ex.Message;
        }
    }

    private bool CanConvertText => !Archived && SelectedBooks().Any(item => item.HasTxt);

    private void SetActions()
    {
        bool idle = active is null;
        foreach (Control button in operationControls)
            button.Enabled = idle;
        int count = SelectionCount;
        bool one = idle && count == 1;
        var row = Current;
        edit.Enabled = rename.Enabled = history.Enabled = folder.Enabled = cover.Enabled = one;
        read.Enabled = one && row is { HasEpub: true } or { HasTxt: true };
        profile.Enabled = preview.Enabled = one && row?.HasTxt == true;
        remove.Enabled = more.Enabled = idle && count > 0;
        restore.Visible = Archived;
        restore.Enabled = idle && Archived && count > 0;
        convertSelected.Visible = !Archived;
        export.Enabled = idle && SelectedBooks().Any(item => item.HasEpub);
        bool toEpub = CanConvertText;
        convertSelected.Text = toEpub || count == 0 ? "선택 변환" : "TXT 변환";
        convertSelected.Enabled = idle && !Archived && (toEpub || export.Enabled);
        hints.SetToolTip(convertSelected, toEpub || count == 0 ? "선택한 TXT를 EPUB으로 변환  (Ctrl+Enter)" :
            "선택한 EPUB을 TXT로 저장  (Ctrl+Enter)");
        cancel.Visible = !idle;
        itemProgress.Visible = totalProgress.Visible = !idle;
    }

    private async Task WorkAsync(string label, Func<CancellationToken, Task<string?>> action, bool refresh = true)
    {
        if (active is not null)
            return;
        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        epoch++;
        work.Text = label;
        itemProgress.Value = totalProgress.Value = 0;
        SetActions();
        try
        {
            string? result = await action(cancellation.Token);
            work.Text = string.IsNullOrWhiteSpace(result) ? "변환 작업 없음" : result;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            work.Text = "작업 취소";
        }
        catch (Exception ex) when (IsOperationalError(ex))
        {
            work.Text = "작업 오류";
            ShowError(ex);
        }
        finally
        {
            epoch++;
            conversionStatuses.Clear();
            if (refresh)
                await RefreshAsync(reloadFacets: true);
            active = null;
            SetActions();
        }
    }

    private static bool IsOperationalError(Exception ex) => ex is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or InvalidOperationException or TimeoutException or
        Microsoft.Data.Sqlite.SqliteException or System.ComponentModel.Win32Exception or System.Xml.XmlException;

    private void ShowError(Exception ex) =>
        MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static string StatusLabel(BookStatus value) => value switch
    {
        BookStatus.Complete => "완료", BookStatus.SourceChanged => "원본 변경", BookStatus.SettingsChanged => "설정 변경",
        BookStatus.EpubMissing => "EPUB 누락·손상", BookStatus.SourceMissing => "원본 누락·접근 불가",
        BookStatus.ExistingEpub => "기존 EPUB", BookStatus.LinkedEpub => "기존 EPUB 연결", BookStatus.ReviewLink => "연결 확인 필요",
        BookStatus.Running => "변환 중",
        BookStatus.Failed => "실패", BookStatus.Cancelled => "취소", _ => "미변환"
    };

    private static string FileLabel(Availability value) => value switch
    {
        Availability.Available => "확인됨", Availability.Changed => "변경됨", Availability.Inaccessible => "접근 불가",
        Availability.Damaged => "손상", Availability.Removed => "이전 판본 정리됨", _ => "누락"
    };
    private static string LocalDate(string? iso) =>
        DateTimeOffset.TryParse(iso, null, System.Globalization.DateTimeStyles.RoundtripKind, out var date)
            ? date.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";
    private static string DateOnlyText(string? iso) =>
        DateTimeOffset.TryParse(iso, out var date) ? date.ToLocalTime().ToString("yyyy-MM-dd") : "—";
    private static string SizeText(long bytes) => bytes switch
    {
        <= 0 => "—", < 1024 => $"{bytes:N0} B", < 1048576 => $"{bytes / 1024d:N1} KiB",
        _ => $"{bytes / 1048576d:N2} MiB"
    };
    private static string Display(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            reader?.Dispose();
            menuComponents.Dispose();
            debounce.Dispose();
            library.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            foreach (var image in toolbarIcons)
                image.Dispose();
            toolbarIcons.Clear();
        }
    }
}

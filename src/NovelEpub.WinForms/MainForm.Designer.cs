#nullable enable

namespace NovelEpub.WinForms;

partial class MainForm
{
    private readonly Button addFiles = Ui.Button("파일 추가(&O)");
    private readonly Button addFolder = Ui.Button("폴더 추가(&D)");
    private readonly Button remove = Ui.Button("선택 삭제");
    private readonly Button clear = Ui.Button("목록 초기화");
    private readonly Button metadata = Ui.Button("파일 설정(&M)");
    private readonly Button saveSettings = Ui.Button("설정 저장(&S)");
    private readonly Button openBook = Ui.Button("EPUB 열기");
    private readonly Button cleanup = Ui.Button("임시 파일 정리");
    private readonly Button extraFunctions = Ui.Button("추가 기능 ▾");
    private readonly Button chooseOutput = Ui.Button("찾아보기…");
    private readonly Button openOutput = Ui.Button("폴더 열기");
    private readonly Button convert = Ui.Button("일괄 변환 시작(&R)", true);
    private readonly Button cancel = Ui.Button("취소");
    private readonly Button editChapter = Ui.Button("챕터 줄 지정…");
    private readonly OptionPanel options = new();
    private readonly DataGridView files = new();
    private readonly ListView chapterList = new();
    private readonly TabControl previewTabs = new() { Dock = DockStyle.Fill, AccessibleName = "미리보기 및 처리 로그" };
    private readonly RichTextBox raw = ReaderBox("원문 미리보기");
    private readonly RichTextBox structure = ReaderBox("변환 구조 미리보기");
    private readonly RichTextBox log = ReaderBox("처리 로그");
    private readonly RichTextBox compareOriginal = ReaderBox("정리 비교 원문");
    private readonly RichTextBox compareResult = ReaderBox("정리 비교 결과");
    private readonly TabPage cleanupCompare = new("정리 비교");
    private readonly Label previewInfo = Ui.Label("파일을 선택하면 미리보기가 표시됩니다.");
    private readonly Label status = Ui.Label("0개 파일 · TXT 파일 또는 폴더를 추가하세요.");
    private readonly Label itemLabel = Ui.Label("파일  0%");
    private readonly Label totalLabel = Ui.Label("전체  0%");
    private readonly TextBox output = new()
    {
        Dock = DockStyle.Fill, PlaceholderText = "출력 폴더를 선택하거나 경로를 입력하세요.", AccessibleName = "출력 폴더"
    };
    private readonly ProgressBar itemProgress = new() { Dock = DockStyle.Fill, Height = 10, AccessibleName = "파일 진행률" };
    private readonly ProgressBar totalProgress = new() { Dock = DockStyle.Fill, Height = 10, AccessibleName = "전체 진행률" };
    private SplitContainer workspace = null!;
    private SplitContainer details = null!;
    private Icon? appIcon;

    private void InitializeComponent()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Ui.Paper;
        ForeColor = Ui.Ink;
        ClientSize = new Size(1100, 760);
        MinimumSize = new Size(850, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Text = "NovelEPUB";
        using (var stream = typeof(MainForm).Assembly.GetManifestResourceStream("NovelEPUB.ico"))
        {
            if (stream is not null)
                Icon = appIcon = new Icon(stream);
        }
        AllowDrop = true;

        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(11, 9, 11, 8)
        };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(0, 0, 0, 7), Margin = Padding.Empty, WrapContents = true
        };
        bar.Controls.AddRange([addFiles, addFolder, remove, clear, metadata, saveSettings, openBook, extraFunctions, cleanup]);
        cleanup.Visible = false;
        shell.Controls.Add(bar, 0, 0);

        workspace = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 7, Margin = Padding.Empty,
            AccessibleName = "파일 목록과 상세 영역"
        };
        details = new SplitContainer
        {
            Dock = DockStyle.Fill, SplitterWidth = 8, AccessibleName = "옵션과 미리보기 영역"
        };
        ConfigureGrid();
        var fileCard = Ui.Card(files);
        fileCard.Padding = new Padding(2);
        workspace.Panel1.Controls.Add(fileCard);
        workspace.Panel2.Controls.Add(details);
        details.Panel1.Controls.Add(Ui.Card(options));
        details.Panel2.Controls.Add(Ui.Card(BuildPreview()));
        shell.Controls.Add(workspace, 0, 1);
        shell.Controls.Add(BuildFooter(), 0, 2);
        Controls.Add(shell);
        ResumeLayout(true);
    }

    private Control BuildPreview()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.Controls.Add(Ui.Label("본문 미리보기", Ui.Strong), 0, 0);
        previewInfo.AutoSize = false;
        previewInfo.AutoEllipsis = true;
        previewInfo.Dock = DockStyle.Fill;
        previewInfo.TextAlign = ContentAlignment.MiddleLeft;
        layout.Controls.Add(previewInfo, 0, 2);

        var chapterTab = new TabPage("목차");
        var chapterLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Padding = new Padding(4) };
        chapterLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        chapterLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        chapterList.View = View.Details;
        chapterList.FullRowSelect = true;
        chapterList.MultiSelect = false;
        chapterList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        chapterList.Dock = DockStyle.Fill;
        chapterList.AccessibleName = "챕터 후보";
        chapterList.Columns.Add("원문 줄", 74);
        chapterList.Columns.Add("목차 제목", 350);
        chapterLayout.Controls.Add(chapterList, 0, 0);
        chapterLayout.Controls.Add(Ui.Buttons(editChapter), 0, 1);
        chapterTab.Controls.Add(chapterLayout);
        log.Font = SystemFonts.MessageBoxFont;
        structure.BackColor = Ui.ReaderPaper;
        structure.ForeColor = Ui.ReaderInk;
        structure.Font = Ui.ReaderBody;
        var rendered = Wrap("변환 구조", structure);
        rendered.BackColor = Ui.ReaderPaper;
        rendered.Padding = new Padding(12, 10, 12, 8);
        var comparison = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(5) };
        comparison.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        comparison.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        comparison.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        comparison.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        comparison.Controls.Add(Ui.Label("원문"), 0, 0);
        comparison.Controls.Add(Ui.Label("정리 결과"), 1, 0);
        compareOriginal.BorderStyle = compareResult.BorderStyle = BorderStyle.FixedSingle;
        comparison.Controls.Add(compareOriginal, 0, 1);
        comparison.Controls.Add(compareResult, 1, 1);
        cleanupCompare.Controls.Add(comparison);
        previewTabs.TabPages.AddRange([rendered, Wrap("원문", raw), chapterTab, Wrap("처리 로그", log), cleanupCompare]);
        layout.Controls.Add(previewTabs, 0, 1);
        return layout;
    }

    private Control BuildFooter()
    {
        var bottom = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty, Padding = new Padding(0, 7, 0, 0), RowCount = 3, ColumnCount = 1
        };
        var pathLine = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = Padding.Empty };
        pathLine.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathLine.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathLine.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathLine.Controls.Add(Ui.Label("저장 위치"), 0, 0);
        pathLine.Controls.Add(output, 1, 0);
        pathLine.Controls.Add(Ui.Buttons(chooseOutput, openOutput), 2, 0);
        bottom.Controls.Add(pathLine, 0, 0);

        var progress = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 4, 0, 1)
        };
        progress.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 67));
        progress.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        progress.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        progress.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        itemProgress.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        totalProgress.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        progress.Controls.Add(itemLabel, 0, 0);
        progress.Controls.Add(itemProgress, 1, 0);
        progress.Controls.Add(totalLabel, 2, 0);
        progress.Controls.Add(totalProgress, 3, 0);
        bottom.Controls.Add(progress, 0, 1);
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status.AutoSize = false;
        status.Dock = DockStyle.Fill;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.AutoEllipsis = true;
        status.Margin = new Padding(2, 3, 0, 0);
        actions.Controls.Add(status, 0, 0);
        actions.Controls.Add(Ui.Buttons(cancel, convert), 1, 0);
        bottom.Controls.Add(actions, 0, 2);
        return bottom;
    }

    private void ConfigureGrid()
    {
        files.Dock = DockStyle.Fill;
        files.BackgroundColor = Ui.Paper;
        files.GridColor = Ui.Line;
        files.BorderStyle = BorderStyle.None;
        files.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        files.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        files.EnableHeadersVisualStyles = false;
        files.ColumnHeadersDefaultCellStyle.BackColor = Ui.TableHeader;
        files.ColumnHeadersDefaultCellStyle.ForeColor = Ui.Ink;
        files.ColumnHeadersDefaultCellStyle.Font = Ui.Strong;
        files.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        files.DefaultCellStyle.Padding = new Padding(4, 2, 4, 2);
        files.DefaultCellStyle.SelectionBackColor = Ui.Accent;
        files.DefaultCellStyle.SelectionForeColor = Ui.OnAccent;
        files.AlternatingRowsDefaultCellStyle.BackColor = Ui.Paper;
        files.AllowUserToAddRows = false;
        files.AllowUserToDeleteRows = false;
        files.AllowUserToResizeRows = false;
        files.RowHeadersVisible = false;
        files.RowTemplate.Height = 28;
        files.ReadOnly = true;
        files.MultiSelect = true;
        files.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        files.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        files.AllowDrop = true;
        files.AccessibleName = "TXT 변환 목록";
        AddColumn("파일명", 21, 125);
        AddColumn("인코딩", 14, 100);
        AddColumn("크기", 9, 65);
        AddColumn("제목", 17, 110);
        AddColumn("저자", 10, 65);
        AddColumn("상태", 10, 66);
        AddColumn("경고 / 오류", 19, 110);
        files.Columns[5].DisplayIndex = 3;
    }

    private void AddColumn(string title, int weight, int minimum) => files.Columns.Add(new DataGridViewTextBoxColumn
    {
        HeaderText = title, FillWeight = weight, MinimumWidth = minimum, SortMode = DataGridViewColumnSortMode.NotSortable
    });

    private static RichTextBox ReaderBox(string name) => new()
    {
        Dock = DockStyle.Fill, BackColor = Ui.Paper, ForeColor = Ui.Ink, Font = Ui.Reader, ReadOnly = true,
        BorderStyle = BorderStyle.None, HideSelection = false, DetectUrls = false, AccessibleName = name
    };

    private static TabPage Wrap(string title, Control control)
    {
        var page = new TabPage(title) { BackColor = Ui.Paper, Padding = new Padding(6) };
        page.Controls.Add(control);
        return page;
    }
}

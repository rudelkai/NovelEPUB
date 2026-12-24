using NovelEpub.Core.Models;
using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal sealed class LibraryOptionsDialog : Form
{
    private readonly OptionPanel options = new() { Dock = DockStyle.Top, Height = 420 };
    private readonly CheckBox inherit = new() { Text = "라이브러리 기본 변환 설정 사용", AutoSize = true };
    private readonly AppSettings original;
    private readonly CoverPicker? cover;
    private readonly LibraryProfile? existing;

    internal AppSettings Settings => original with
    {
        Conversion = options.Read(), UseSourceFolder = options.UseSourceFolder,
        RecursiveFolders = options.RecursiveFolders, Parallelism = options.Parallelism
    };
    internal LibraryProfile? Profile => inherit.Checked && cover?.Value is null && existing?.ChapterEdits is not { Count: > 0 } ? null :
        new(inherit.Checked ? original.Conversion : options.Read(), cover?.Value?.Path, cover?.Value?.IncludePage ?? true,
            ChapterEdits: existing?.ChapterEdits, ChapterSourceSha256: existing?.ChapterSourceSha256,
            UseDefaultOptions: inherit.Checked);

    internal LibraryOptionsDialog(AppSettings defaults, BookDetails? book = null, string? coverPath = null)
    {
        original = defaults;
        existing = book?.Override;
        Text = book is null ? "기본 변환 설정" : "도서별 변환 설정";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, book is null ? 500 : 570);
        MinimumSize = new Size(450, 430);
        ShowInTaskbar = false;
        var save = Ui.Button("저장", true);
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = save;
        CancelButton = cancel;
        var footer = Ui.Buttons(save, cancel);
        footer.Dock = DockStyle.Bottom;
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(options);
        if (book is not null)
        {
            var extras = Ui.Fields(85);
            cover = new(coverPath is null ? null : new CoverOptions(coverPath, book.Override!.IncludeCoverPage));
            inherit.Checked = book.Override is null or { UseDefaultOptions: true };
            Ui.Field(extras, "", inherit);
            Ui.Field(extras, "표지", cover);
            scroll.Controls.Add(extras);
            extras.BringToFront();
            inherit.CheckedChanged += (_, _) => options.Enabled = !inherit.Checked;
            options.Enabled = !inherit.Checked;
        }
        options.Apply(defaults with { Conversion = book?.Override is { UseDefaultOptions: false } custom
            ? custom.Options : defaults.Conversion });
        Padding = new Padding(12);
        Controls.Add(scroll);
        Controls.Add(footer);
        save.Click += (_, _) =>
        {
            try
            {
                if (!inherit.Checked)
                    SettingsStore.Validate(Settings);
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
    }
}

internal sealed class LibraryBookDialog : Form
{
    private readonly TextBox title = Field("제목");
    private readonly TextBox author = Field("저자");
    private readonly TextBox series = Field("시리즈");
    private readonly TextBox volume = Field("권수");
    private readonly TextBox language = Field("언어");
    private readonly TextBox tags = Field("태그");
    private readonly TextBox description = Field("설명");
    internal BookMetadata Metadata { get; private set; }
    internal string Description => description.Text;
    internal string[] Tags => tags.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    internal LibraryBookDialog(BookDetails book)
    {
        Metadata = book.Metadata;
        Text = "도서 정보 수정";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(510, 350);
        title.Text = Metadata.Title;
        author.Text = Metadata.Author;
        series.Text = Metadata.Series;
        volume.Text = Metadata.Volume?.ToString("G");
        language.Text = Metadata.Language;
        tags.Text = string.Join(", ", book.Tags);
        description.Multiline = true;
        description.Height = 72;
        description.Text = book.Description;
        var fields = Ui.Fields(120);
        Ui.Field(fields, "제목", title);
        Ui.Field(fields, "저자", author);
        Ui.Field(fields, "시리즈", series);
        Ui.Field(fields, "권수", volume);
        Ui.Field(fields, "언어 (예: ko)", language);
        Ui.Field(fields, "태그 (쉼표 구분)", tags);
        Ui.Field(fields, "설명", description);
        var save = Ui.Button("저장", true);
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = save;
        CancelButton = cancel;
        Ui.Field(fields, "", Ui.Buttons(save, cancel));
        Controls.Add(fields);
        save.Click += (_, _) =>
        {
            decimal? index = null;
            if (!string.IsNullOrWhiteSpace(volume.Text) && decimal.TryParse(volume.Text, out decimal number))
                index = number;
            if (string.IsNullOrWhiteSpace(title.Text) || string.IsNullOrWhiteSpace(language.Text) ||
                (!string.IsNullOrWhiteSpace(volume.Text) && (index is null or <= 0 || string.IsNullOrWhiteSpace(series.Text))))
            {
                MessageBox.Show(this, "제목과 언어를 입력하세요. 권수는 시리즈 이름과 양수로 지정하세요.", Text);
                return;
            }
            Metadata = new(title.Text, author.Text, language.Text.Trim(), series.Text, index);
            DialogResult = DialogResult.OK;
        };
    }

    private static TextBox Field(string name) => new() { Dock = DockStyle.Fill, AccessibleName = name, MaxLength = 4096 };
}

internal sealed class LibraryCoverDialog : Form
{
    private readonly CoverPicker picker;
    private readonly PictureBox preview = new() { SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill,
        BackColor = Ui.TableHeader, AccessibleName = "표지 미리보기" };
    internal CoverOptions? Value => picker.Value;

    internal LibraryCoverDialog(BookRow book, string? path, bool includePage, byte[]? embedded)
    {
        Text = $"표지 설정 — {book.Title}";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(665, 225);
        MinimumSize = new Size(620, 260);
        var layout = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var controls = Ui.Fields();
        picker = new(path is null ? null : new CoverOptions(path, includePage));
        var save = Ui.Button("저장", true);
        var cancel = Ui.Button("취소");
        save.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = save;
        CancelButton = cancel;
        Ui.Field(controls, "", Ui.Label("PNG 또는 JPEG 이미지 · 최대 16 MiB"));
        Ui.Field(controls, "", picker);
        Ui.Field(controls, "", Ui.Label("라이브러리와 다음 변환에 적용됩니다. 기존 EPUB은 유지됩니다.\n지정한 표지를 해제하면 EPUB 내장 표지를 사용합니다."));
        Ui.Field(controls, "", Ui.Buttons(save, cancel));
        layout.Controls.Add(preview, 0, 0);
        layout.Controls.Add(controls, 1, 0);
        Controls.Add(layout);
        picker.ImageChanged += (_, _) => RefreshImage();
        Shown += (_, _) => RefreshImage();

        void RefreshImage()
        {
            preview.Image?.Dispose();
            preview.Image = null;
            save.Enabled = true;
            try
            {
                byte[]? bytes = picker.Value is { } value
                    ? NovelEpub.Core.Epub.EpubMetadataReader.ReadCoverFile(value.Path) : embedded;
                if (bytes is null)
                    return;
                using var stream = new MemoryStream(bytes);
                using var image = Image.FromStream(stream);
                double scale = Math.Min(260d / image.Width, 370d / image.Height);
                preview.Image = new Bitmap(image, Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
                or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
            {
                save.Enabled = false;
                MessageBox.Show(this, $"표지 이미지를 확인하세요.\n{ex.Message}", "표지 설정", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            preview.Image?.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class LibraryDeleteDialog : Form
{
    internal bool DeleteManagedFiles { get; private set; }

    internal LibraryDeleteDialog(IReadOnlyList<BookRow> selected, BookDeletionMode mode)
    {
        Text = "도서 삭제";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var body = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
            Padding = new Padding(18), Margin = Padding.Empty
        };
        var title = Ui.Label(selected.Count == 1 ? $"「{selected[0].Title}」" : $"선택한 도서 {selected.Count:N0}권", Ui.Strong);
        title.UseMnemonic = false;
        title.AutoSize = false;
        title.AutoEllipsis = true;
        title.Size = new Size(475, 28);
        body.Controls.Add(title);
        var message = Ui.Label("도서 정보와 변환 기록을 영구 삭제합니다. 보관함에서 복원할 수 없습니다.");
        message.MaximumSize = new Size(475, 0);
        body.Controls.Add(message);
        var description = Ui.Label(mode switch
        {
            BookDeletionMode.RecordsOnly => "라이브러리 안의 파일과 외부 원본은 모두 유지됩니다.",
            BookDeletionMode.RecordsAndFiles => "관리 중인 TXT 사본, 모든 EPUB 판본과 표지도 삭제합니다.\n외부 원본은 유지됩니다.",
            _ => "관리 파일에는 TXT 사본, 모든 EPUB 판본과 표지가 포함됩니다.\n어느 쪽을 선택해도 외부 원본은 유지됩니다."
        });
        description.MaximumSize = new Size(475, 0);
        description.Margin = new Padding(3, 10, 3, 18);
        body.Controls.Add(description);
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        var buttons = Ui.Buttons();
        buttons.Anchor = AnchorStyles.Right;
        if (mode != BookDeletionMode.RecordsAndFiles)
            buttons.Controls.Add(DeleteButton("기록만 삭제", false));
        if (mode != BookDeletionMode.RecordsOnly)
            buttons.Controls.Add(DeleteButton("기록과 관리 파일 삭제", true));
        buttons.Controls.Add(cancel);
        body.Controls.Add(buttons);
        Controls.Add(body);
        ActiveControl = cancel;

        Button DeleteButton(string label, bool files)
        {
            var button = Ui.Button(label);
            button.Click += (_, _) =>
            {
                DeleteManagedFiles = files;
                DialogResult = DialogResult.OK;
            };
            return button;
        }
    }
}

internal sealed class LibraryChoiceDialog<T> : Form
{
    private readonly ListBox choices = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    internal T Value => ((Choice<T>)choices.SelectedItem!).Value;

    internal LibraryChoiceDialog(string caption, string prompt, IEnumerable<Choice<T>> items, string apply = "선택",
        int selectedIndex = 0)
    {
        Text = caption;
        ClientSize = new Size(540, 340);
        MinimumSize = new Size(410, 250);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        choices.Items.AddRange(items.Cast<object>().ToArray());
        if (choices.Items.Count > 0)
            choices.SelectedIndex = selectedIndex;
        var accept = Ui.Button(apply, true);
        accept.DialogResult = DialogResult.OK;
        accept.Enabled = choices.Items.Count > 0;
        var cancel = Ui.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = accept;
        CancelButton = cancel;
        choices.DoubleClick += (_, _) => { if (choices.SelectedIndex >= 0) DialogResult = DialogResult.OK; };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Ui.Label(prompt), 0, 0);
        layout.Controls.Add(choices, 0, 1);
        layout.Controls.Add(Ui.Buttons(accept, cancel), 0, 2);
        Controls.Add(layout);
    }
}

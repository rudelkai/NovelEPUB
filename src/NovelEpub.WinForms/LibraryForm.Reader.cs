using NovelEpub.Core.Input;
using NovelEpub.Core.Reading;
using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal sealed partial class LibraryForm
{
    private ReaderForm? reader;

    private bool ReaderBusy(string? id = null)
    {
        if (reader == null || reader.IsDisposed || id != null && reader.BookId != id) return false;
        MessageBox.Show(this, "읽기 창을 닫은 후 다시 시도하세요. 읽던 위치는 자동으로 저장됩니다.",
            "도서를 읽는 중입니다", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    private void StoreReading(ReaderPreferences value)
    {
        var updated = settings with { Reader = value };
        store.Save(updated);
        settings = updated;
    }

    private Task EditReadingDefaultsAsync()
    {
        var monitor = Screen.FromControl(this).DeviceName;
        using var dialog = new ReadingSettingsDialog(settings.Reader, settings.Reader.Resolve(null, monitor), monitor);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            StoreReading(dialog.Result);
            reader?.ReloadOptions();
        }
        return Task.CompletedTask;
    }

    private string? PickEncoding(string path, string? message)
    {
        using var dialog = new Form
        {
            Text = "읽기 인코딩 선택",
            ClientSize = new Size(580, 350),
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false,
            Padding = new Padding(12)
        };
        var choices = Ui.Choices("인코딩", OptionPanel.Encodings.Where(c => c.Value != "auto"));
        choices.Dock = DockStyle.Top;
        var sample = ReadonlyText("");
        var ok = Ui.Button("읽기", true); ok.DialogResult = DialogResult.OK;
        var cancel = Ui.Button("취소"); cancel.DialogResult = DialogResult.Cancel;
        var footer = Ui.Buttons(ok, cancel); footer.Dock = DockStyle.Bottom;
        var note = Ui.Label(message ?? "미리보기를 확인하세요. 변환 설정에는 영향을 주지 않습니다.");
        note.Dock = DockStyle.Top;
        dialog.Controls.AddRange([sample, choices, note, footer]);
        dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        void Update()
        {
            try
            {
                var preview = TextPreviewReader.Read(path, Defaults.Options with { EncodingName = Ui.Selected<string>(choices) });
                sample.Text = preview.Error ?? preview.Source;
                ok.Enabled = preview.Error == null;
            }
            catch (Exception ex) when (IsOperationalError(ex)) { sample.Text = ex.Message; ok.Enabled = false; }
        }
        choices.SelectedIndexChanged += (_, _) => Update();
        if (message?.Contains("CP949") == true) Ui.Select(choices, "cp949");
        Update();
        return dialog.ShowDialog(this) == DialogResult.OK ? Ui.Selected<string>(choices) : null;
    }

    private Task ReadAsync(string? requested = null)
    {
        if (Current is not { } row) return Task.CompletedTask;
        bool external = requested == "external" || requested == null && settings.Reader.External;
        if (!external && requested == null && reader?.BookId == row.Id)
        {
            if (reader.WindowState == FormWindowState.Minimized) reader.WindowState = FormWindowState.Normal;
            reader.Activate(); return Task.CompletedTask;
        }
        return WorkAsync("읽을 파일을 확인하는 중…", async token =>
        {
            var book = await Task.Run(() => library.GetBook(row.Id), token);
            var source = book.Source;
            var txt = source?.Locations.FirstOrDefault(l => l.Availability == Availability.Available);
            var editions = book.Editions.Where(e => e.Availability != Availability.Removed).ToArray();
            var last = library.ReadPosition(row.Id);
            Edition? edition = null;
            if (requested == "EPUB" || requested == "external")
            {
                var choices = editions.Select(e => new Choice<Edition?>(e,
                    $"EPUB · {LocalDate(e.CreatedUtc)} · {FileLabel(e.Availability)} · {Path.GetFileName(e.Path)}")).ToList();
                if (requested == "external" && txt != null) choices.Insert(0, new(null, "원본 TXT"));
                using var dialog = new LibraryChoiceDialog<Edition?>("판본 선택", "읽을 파일을 선택하세요.", choices, "열기");
                if (dialog.ShowDialog(this) != DialogResult.OK) return null;
                edition = dialog.Value;
            }
            else if (requested == null && !(last?.Format == "TXT" && source?.Sha256 == last.Hash && txt != null))
            {
                edition = external ? await Task.Run(() => library.FindReadableAsync(book, Defaults, token), token)
                    : library.FindReaderCandidate(book, Defaults);
                var previous = editions.FirstOrDefault(e => e.Sha256 == last?.Hash && e.Availability == Availability.Available);
                if (previous != null && edition != null && previous.Sha256 != edition.Sha256)
                {
                    using var choose = new LibraryChoiceDialog<Edition>("읽던 판본 선택", "읽던 EPUB과 현재 대표 판본이 다릅니다.",
                        [new(previous, "읽던 판본 계속"), new(edition, "현재 대표 판본 열기")], "읽기");
                    if (choose.ShowDialog(this) != DialogResult.OK) return null;
                    edition = choose.Value;
                }
                if (last != null && previous == null && last.Hash != source?.Sha256 &&
                    MessageBox.Show(this, "읽던 파일이 없거나 변경되었습니다. 사용 가능한 다른 파일을 열까요?", Text,
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return null;
            }
            return await OpenReaderAsync(row, book, edition, txt, requested, external, token);
        }, refresh: false);
    }

    private async Task<string?> OpenReaderAsync(BookRow row, BookDetails book, Edition? edition, SourceLocation? txt,
        string? requested, bool external, CancellationToken token)
    {
        var source = book.Source;
        if (edition == null && txt == null) throw new IOException("사용할 수 있는 TXT 또는 EPUB을 찾지 못했습니다. 파일 연결을 확인하세요.");
        var hash = edition?.Sha256 ?? source!.Sha256;
        string path = edition != null ? library.Resolve(edition) : library.Resolve(txt!);
        string format = edition == null ? "TXT" : "EPUB";
        if (!Path.GetExtension(path).Equals("." + format, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("선택한 파일의 확장자를 확인하세요.");
        if (external) { OpenWithSystem(path); return null; }
        if (reader?.BookId == row.Id && reader.Hash == hash && requested != "encoding") { reader.Activate(); return null; }
        var defaults = Defaults;
        var saved = library.ReadPosition(row.Id, format, hash)?.Place;
        string? encoding = requested == "encoding" ? PickEncoding(path, null) : saved?.Encoding ?? "auto";
        ReadingDocument? document = null;
        try
        {
            while (encoding != null)
            {
                try
                {
                    document = await Task.Run(() => library.OpenReader(book, edition, txt, defaults, encoding, saved, token), token);
                    break;
                }
                catch (EncodingChoiceRequired ex) { encoding = PickEncoding(path, ex.Message); }
                catch (System.Text.DecoderFallbackException ex) { encoding = PickEncoding(path, ex.Message); }
                catch (ReadingFileChangedException) when (requested == null && edition != null)
                {
                    var updated = library.GetBook(row.Id);
                    var alternate = library.FindReaderCandidate(updated, defaults);
                    if (alternate == null && txt == null) throw;
                    if (MessageBox.Show(this, "EPUB 파일이 변경되었습니다. 사용 가능한 다른 파일을 열까요?", Text,
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return null;
                    return await OpenReaderAsync(row, updated, alternate, txt, requested, external, token);
                }
                catch (InvalidDataException ex) when (edition != null)
                {
                    if (MessageBox.Show(this, ex.Message + "\n외부 앱으로 열까요?", Text, MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning) == DialogResult.Yes) OpenWithSystem(path);
                    return null;
                }
            }
            if (document == null) return null;
            token.ThrowIfCancellationRequested();
            if (reader?.BookId == row.Id && reader.Hash == hash)
            {
                reader.SavePosition();
                saved = library.ReadPosition(row.Id, format, hash)?.Place;
            }
            byte[]? cover = null;
            if (book.Override?.CoverPath != null)
            {
                try { cover = await Task.Run(() => library.ReadCover(row.Id, token), token); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                { System.Diagnostics.Debug.WriteLine(ex.Message); }
            }
            token.ThrowIfCancellationRequested();
            var opened = new ReaderForm(new(row.Id, row.Title, format, hash, document, saved, library, cover, () => OpenWithSystem(path)),
                Screen.FromControl(this), () => settings.Reader, StoreReading, reader?.CaptureWindow());
            var previousWindow = reader;
            opened.FormClosed += async (_, _) =>
            {
                if (reader == opened) reader = null;
                if (!opened.SourceChanged || IsDisposed || Disposing) return;
                try
                {
                    library.MarkReaderChanged(book, edition, txt);
                    await RefreshAsync(reloadFacets: true);
                }
                catch (Exception ex) when (IsOperationalError(ex)) { MessageBox.Show(this, ex.Message, Text); }
            };
            try { opened.Show(); }
            catch { opened.Dispose(); throw; }
            reader = opened;
            document = null;
            previousWindow?.Close();
            return "읽기 · " + row.Title;
        }
        finally { document?.Dispose(); }
    }
}

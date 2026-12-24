using System.Diagnostics;
using NovelEpub.Core.Input;
using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal sealed partial class LibraryForm
{
    private enum ConversionScope { Selected, Search, Unconverted }

    private void WireMenus(Button convert, Button options)
    {
        var conversion = CreateMenu(convert);
        AddMenuItem(conversion, "TXT → EPUB 변환", () => ConvertAsync(ConversionScope.Selected), () => CanConvertText);
        AddMenuItem(conversion, "EPUB → TXT 변환…", ExtractTextAsync, () => export.Enabled);
        conversion.Items.Add(new ToolStripSeparator());
        AddMenuItem(conversion, "검색·필터 결과 전체 변환", () => ConvertAsync(ConversionScope.Search), () => !Archived && books.Count > 0);
        AddMenuItem(conversion, "미변환 전체 변환", () => ConvertAsync(ConversionScope.Unconverted));
        AddMenuItem(conversion, "선택 도서 강제 재변환", () => ConvertAsync(ConversionScope.Selected, true),
            () => CanConvertText);
        conversion.Items.Add(new ToolStripSeparator());
        AddMenuItem(conversion, "기본 변환 설정…", EditDefaultsAsync);
        AddMenuItem(conversion, "도서별 변환 설정…", EditProfileAsync, () => profile.Enabled);

        var settingsMenu = CreateMenu(options);
        AddMenuItem(settingsMenu, "읽기 설정…", EditReadingDefaultsAsync);
        AddMenuItem(settingsMenu, "기본 변환 설정…", EditDefaultsAsync);
        AddMenuItem(settingsMenu, "원본 보관 방식…", EditStorageAsync);
        AddMenuItem(settingsMenu, "도서 삭제 방식…", EditDeletionModeAsync);
        settingsMenu.Items.Add(new ToolStripSeparator());
        AddMenuItem(settingsMenu, "라이브러리 폴더 변경…", ChangeLibraryFolderAsync);
        AddMenuItem(settingsMenu, "라이브러리 백업…", BackupAsync);
        AddMenuItem(settingsMenu, "전체 백업 복원…", RestoreAsync);
        AddMenuItem(settingsMenu, "전체 무결성 검사", () => WorkAsync("원본과 EPUB 해시를 확인하는 중…", async token =>
        {
            var notices = await Task.Run(() => library.RecoverAsync(token), token);
            await Task.Run(() => library.ReconcileAsync(true, token: token), token);
            return ReportRecovery(notices, "무결성 검사 완료");
        }));
        settingsMenu.Items.Add(new ToolStripSeparator());
        AddMenuItem(settingsMenu, "독립 TXT → EPUB 변환…", OpenIndependentAsync);

        var bookMenu = CreateMenu(more);
        grid.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right)
                return;
            var hit = grid.HitTest(e.X, e.Y);
            if (hit.Type != DataGridViewHitTestType.Cell)
                grid.ClearSelection();
            else if (!grid.Rows[hit.RowIndex].Selected)
            {
                grid.ClearSelection();
                grid.CurrentCell = grid[hit.ColumnIndex, hit.RowIndex];
                grid.Rows[hit.RowIndex].Selected = true;
            }
        };
        var open = AddMenuItem(bookMenu, "읽기", OpenOrPreviewAsync, () => read.Enabled);
        open.ShortcutKeyDisplayString = "Enter";
        var alternate = new ToolStripMenuItem("다른 형식으로 읽기");
        bookMenu.Items.Add(alternate);
        AddMenuItem(alternate.DropDown, "원본 TXT 읽기", () => ReadAsync("TXT"), () => preview.Enabled);
        AddMenuItem(alternate.DropDown, "TXT 인코딩 선택…", () => ReadAsync("encoding"), () => preview.Enabled);
        AddMenuItem(alternate.DropDown, "EPUB 판본 선택…", () => ReadAsync("EPUB"), () => Current?.HasEpub == true);
        AddMenuItem(alternate.DropDown, "외부 앱으로 열기…", () => ReadAsync("external"), () => read.Enabled);
        Ui.KeepSubmenuOnScreen(alternate);
        var sourcePreview = AddMenuItem(bookMenu, "원문 미리보기", PreviewAsync, () => preview.Enabled);
        AddMenuItem(bookMenu, "폴더 열기", () => OpenFolderAsync(), () => folder.Enabled);
        AddMenuItem(bookMenu, "원본 TXT 폴더 열기", () => OpenFolderAsync(sourceOnly: true), () => preview.Enabled);
        bookMenu.Items.Add(new ToolStripSeparator());
        var toEpub = AddMenuItem(bookMenu, "TXT → EPUB 변환", () => ConvertAsync(ConversionScope.Selected), () => CanConvertText);
        var toTxt = AddMenuItem(bookMenu, "EPUB → TXT 변환…", ExtractTextAsync, () => export.Enabled);
        AddMenuItem(bookMenu, "강제 재변환…", () => ConvertAsync(ConversionScope.Selected, true), () => CanConvertText);
        AddMenuItem(bookMenu, "도서별 변환 설정…", EditProfileAsync, () => profile.Enabled);
        AddMenuItem(bookMenu, "변환 기록", HistoryAsync, () => history.Enabled);
        AddMenuItem(bookMenu, "EPUB 내보내기…", ExportAsync, () => export.Enabled);
        bookMenu.Items.Add(new ToolStripSeparator());
        AddMenuItem(bookMenu, "이름 변경…", RenameAsync, () => rename.Enabled).ShortcutKeyDisplayString = "F2";
        AddMenuItem(bookMenu, "도서 정보 수정…", EditAsync, () => edit.Enabled);
        AddMenuItem(bookMenu, "표지 설정…", EditCoverAsync, () => cover.Enabled);
        var links = new ToolStripMenuItem("파일 연결 및 관리");
        bookMenu.Items.Add(links);
        var files = links.DropDown;
        AddMenuItem(files, "동일 원본 다시 연결…", () => ReplaceSourceAsync(relink: true), () => preview.Enabled);
        AddMenuItem(files, "TXT 연결 또는 새 버전 등록…", () => ReplaceSourceAsync(relink: false));
        AddMenuItem(files, "기존 EPUB과 TXT 연결…", LinkExistingAsync);
        AddMenuItem(files, "EPUB 파일을 이 TXT에 연결…", LinkFromFileAsync, () => preview.Enabled);
        var existing = AddMenuItem(files, "기존 EPUB 사용", ToggleAcceptedAsync,
            () => Current is { HasTxt: true, HasEpub: true });
        AddMenuItem(files, "이전 EPUB 버전 정리…", PruneAsync, () => Current?.HasEpub == true);
        bookMenu.Items.Add(new ToolStripSeparator());
        var archive = AddMenuItem(bookMenu, "보관함으로 이동…", ArchiveAsync, () => remove.Enabled);
        AddMenuItem(bookMenu, "삭제…", DeleteAsync, () => remove.Enabled).ShortcutKeyDisplayString = "Delete";
        bookMenu.Opening += (_, e) =>
        {
            if (active is not null || SelectionCount == 0)
            {
                e.Cancel = true;
                return;
            }
            links.Enabled = SelectionCount == 1;
            toEpub.ShortcutKeyDisplayString = CanConvertText ? "Ctrl+Enter" : "";
            toTxt.ShortcutKeyDisplayString = !CanConvertText && !Archived ? "Ctrl+Enter" : "";
            alternate.Enabled = read.Enabled;
            alternate.ToolTipText = Current?.HasTxt != true ? "연결된 TXT가 없습니다." :
                Current.HasEpub ? "" : "EPUB 판본이 없습니다.";
            sourcePreview.Visible = Current?.HasTxt == true;
            existing.Text = Current?.AcceptedExisting == true ? "일반 변환에 다시 포함" : "기존 EPUB 사용";
            archive.Text = Archived ? "보관함에서 복원…" : "보관함으로 이동…";
        };
        Ui.BindContextMenu(bookMenu, grid, shelf);
        Ui.KeepSubmenuOnScreen(links);
    }

    private ContextMenuStrip CreateMenu(Button anchor)
    {
        var menu = new ContextMenuStrip(menuComponents);
        anchor.ContextMenuStrip = menu;
        anchor.Click += (_, _) => Ui.ShowButtonMenu(anchor, menu);
        return menu;
    }

    private ToolStripMenuItem AddMenuItem(ToolStripDropDown menu, string caption, Func<Task> run, Func<bool>? canRun = null)
    {
        var item = new ToolStripMenuItem(caption);
        menu.Items.Add(item);
        if (canRun is not null)
            menu.Opening += (_, _) => item.Enabled = canRun();
        item.Click += async (_, _) =>
        {
            if (active is not null || IsDisposed)
                return;
            try { await run(); }
            catch (Exception ex) when (IsOperationalError(ex))
            {
                if (!IsDisposed)
                    ShowError(ex);
            }
        };
        return item;
    }

    private async Task PickFilesAsync()
    {
        using var picker = new OpenFileDialog { Filter = "도서 파일 (*.txt;*.epub)|*.txt;*.epub|TXT (*.txt)|*.txt|EPUB (*.epub)|*.epub",
            Multiselect = true, CheckFileExists = true };
        if (picker.ShowDialog(this) == DialogResult.OK)
            await AddPathsAsync(picker.FileNames);
    }

    private async Task PickDirectoryAsync()
    {
        using var picker = new FolderBrowserDialog { Description = "TXT 또는 EPUB가 있는 폴더를 선택하세요." };
        if (picker.ShowDialog(this) == DialogResult.OK)
            await AddPathsAsync([picker.SelectedPath]);
    }

    private async Task AddPathsAsync(string[] paths)
    {
        var snapshot = settings;
        await WorkAsync("도서 파일을 찾는 중…", async token =>
        {
            var scan = await Task.Run(() => BookLibrary.Scan(paths, snapshot.RecursiveFolders, token), token);
            var errors = new List<string>(scan.Errors);
            int added = 0, duplicates = 0, revisions = 0, candidates = 0, changed = 0, skipped = 0;
            string? selected = null;
            var files = scan.Files.Where(path => !library.IsManagedPath(path))
                .OrderBy(path => Path.GetExtension(path).Equals(".epub", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var reviewTitles = new List<string>();
            var archivedDuplicates = new HashSet<string>();
            for (int i = 0; i < files.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                string path = files[i];
                work.Text = $"도서 등록 {i + 1:N0}/{files.Length:N0}";
                totalProgress.Value = i * 100 / files.Length;
                try
                {
                    var result = Path.GetExtension(path).Equals(".epub", StringComparison.OrdinalIgnoreCase)
                        ? await Task.Run(() => library.ImportEpubAsync(path, token: token), token)
                        : await ImportTextAsync(path, snapshot, files.Length > 1, token);
                    if (result is null)
                    {
                        skipped++;
                        continue;
                    }
                    selected = result.BookId;
                    switch (result.Outcome)
                    {
                        case ImportOutcome.Added: added++; break;
                        case ImportOutcome.Duplicate:
                            duplicates++;
                            if (facets?.Counts[BookFilter.Archived] > 0 &&
                                await Task.Run(() => library.GetBook(result.BookId).Archived, token))
                                archivedDuplicates.Add(result.BookId);
                            break;
                        case ImportOutcome.Revision: revisions++; break;
                        case ImportOutcome.ChangedCandidate: break;
                    }
                    if (result.ChangedAtKnownPath)
                        changed++;
                    if (result.Candidates?.Count > 0)
                    {
                        candidates++;
                        if (reviewTitles.Count < 100)
                            reviewTitles.Add("이름 일치 후보 · " + Path.GetFileName(path));
                    }
                }
                catch (Exception ex) when (IsOperationalError(ex))
                {
                    errors.Add($"{path} · {ex.Message}");
                }
            }
            if (archivedDuplicates.Count > 0 && MessageBox.Show(this,
                $"같은 파일이 보관함에 {archivedDuplicates.Count:N0}권 있습니다. 기존 변환 기록과 함께 복원할까요?",
                "보관함 도서 복원", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await Task.Run(() => library.SetArchived(archivedDuplicates, false, token), token);
            string report = $"신규 {added:N0} · 이미 등록 {duplicates:N0} · 새 버전 {revisions:N0} · 원본 변경 후보 {changed:N0}"
                + $" · 이름 일치 후보 {candidates:N0} · 건너뜀 {skipped:N0} · 오류 {errors.Count:N0}";
            if (errors.Count > 0 || candidates > 0 || changed > 0 || added == 0 && duplicates == 0 && revisions == 0)
                ShowText("도서 등록 결과", new[] { report }.Concat(errors).Concat(reviewTitles));
            if (selected is not null)
                await RefreshAsync(reloadFacets: true, select: selected);
            return $"신규 {added:N0} · 중복 {duplicates:N0} · 오류 {errors.Count:N0}";
        });
    }

    private async Task<ImportResult?> ImportTextAsync(string path, AppSettings snapshot, bool batch, CancellationToken token)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        var suggested = snapshot.FilenamePattern is { Length: > 0 } pattern
            ? new FilenameMetadataPattern(pattern).Match(path) : null;
        var result = await Task.Run(() => library.ImportTextAsync(path, snapshot.SourceStorageMode,
            allowSeparate: batch, suggested: suggested, token: token), token);
        if (result.Outcome != ImportOutcome.ChangedCandidate || batch)
            return result;
        var options = new List<Choice<string?>> { new(null, "별도 도서로 등록") };
        foreach (string candidate in result.Candidates ?? [])
        {
            var book = await Task.Run(() => library.GetBook(candidate), token);
            string? current = book.Source?.Locations.FirstOrDefault()?.Path;
            options.Add(new(candidate, $"원본을 새 버전으로 교체 · {book.Metadata.Title} · {current}"));
        }
        using var review = new LibraryChoiceDialog<string?>("TXT 등록 확인",
            "같은 이름이나 경로에서 다른 내용의 원본을 찾았습니다.", options);
        if (review.ShowDialog(this) != DialogResult.OK)
            return null;
        string? target = review.Value;
        return await Task.Run(() => library.ImportTextAsync(path, snapshot.SourceStorageMode, replaceBook: target,
            allowSeparate: true, suggested: suggested, token: token), token);
    }

    private async Task ConvertAsync(ConversionScope scope, bool force = false)
    {
        var selection = Selected;
        if (scope == ConversionScope.Selected && selection.Length == 0)
            return;
        if (force && MessageBox.Show(this, "선택 도서의 EPUB을 새 버전으로 변환할까요?", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        var defaults = Defaults;
        var chosen = scope == ConversionScope.Unconverted ? new FilterSelection(BookFilter.Unconverted) : filter;
        string query = scope == ConversionScope.Unconverted ? "" : search.Text;
        await WorkAsync("변환 대상을 확인하는 중…", async token =>
        {
            string[] ids = await Task.Run(() =>
            {
                var target = scope == ConversionScope.Selected ? selection : library.Search(defaults, query, chosen.Status,
                    chosen.Tag, chosen.Author, chosen.Series, limit: null).Rows;
                token.ThrowIfCancellationRequested();
                return target.Where(row => row.HasTxt).Select(row => row.Id).ToArray();
            }, token);
            int done = 0, skipped = 0, failed = 0, cancelled = 0, recovery = 0;
            foreach (string id in ids)
                conversionStatuses[id] = "변환 대기";
            grid.InvalidateColumn(4);
            var errors = new List<string>();
            int version = epoch;
            var updates = new Progress<LibraryProgress>(update =>
            {
                if (version != epoch || active is null)
                    return;
                SetConversionStatus(update.BookId, "변환 중");
                if (update.Progress is { } file)
                    itemProgress.Value = file.InputBytes > 0
                        ? (int)Math.Clamp(file.InputBytesRead * 100.0 / file.InputBytes, 0, 100) : 0;
            });
            await ConversionQueue.RunAsync(ids.Length, 1, async index =>
            {
                string id = ids[index];
                itemProgress.Value = 0;
                LibraryConversionResult result;
                try { result = await Task.Run(() => library.ConvertAsync(id, defaults, force, updates, token)); }
                catch (Exception ex) when (IsOperationalError(ex)) { result = new("failed", ex.Message); }
                SetConversionStatus(id, JobLabel(result.State));
                switch (result.State)
                {
                    case "succeeded": done++; break;
                    case "skipped": skipped++; break;
                    case "cancelled": cancelled++; break;
                    case "commit_pending": recovery++; break;
                    default: failed++; break;
                }
                if (result.State is "failed" or "commit_pending")
                {
                    var book = await Task.Run(() => library.GetBook(id));
                    errors.Add($"{book.Metadata.Title} · {result.Message}");
                }
                totalProgress.Value = (index + 1) * 100 / ids.Length;
                work.Text = $"성공 {done:N0} · 건너뜀 {skipped:N0} · 실패 {failed:N0}";
            }, index =>
            {
                cancelled++;
                SetConversionStatus(ids[index], "취소");
            }, token);
            string report = $"성공 {done:N0} · 건너뜀 {skipped:N0} · 실패 {failed:N0} · 취소 {cancelled:N0} · 복구 대기 {recovery:N0}";
            if (errors.Count > 0 || ids.Length == 0)
                ShowText("변환 결과", new[] { ids.Length == 0 ? "선택 범위에 변환할 TXT 원본이 없습니다." : report }.Concat(errors));
            return report;
        });
    }

    private async Task EditAsync()
    {
        if (ReaderBusy(Current?.Id)) return;
        if (Current is not { } row)
            return;
        await WorkAsync("도서 정보", async token =>
        {
            var book = await Task.Run(() => library.GetBook(row.Id), token);
            using var form = new LibraryBookDialog(book);
            if (form.ShowDialog(this) != DialogResult.OK)
                return null;
            var metadata = form.Metadata;
            string description = form.Description;
            var tags = form.Tags;
            await Task.Run(() => library.Edit(book.Id, metadata, description, tags), token);
            return "도서 정보를 저장했습니다.";
        });
    }

    private async Task EditDefaultsAsync()
    {
        using var dialog = new LibraryOptionsDialog(settings);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await SaveSettingsAsync(dialog.Settings);
    }

    private async Task EditStorageAsync()
    {
        using var dialog = new LibraryChoiceDialog<SourceStorage>("원본 보관 방식",
            "새로 등록하는 TXT에 적용합니다.", [
                new(SourceStorage.Reference, "외부 원본 참조"),
                new(SourceStorage.ManagedCopy, "라이브러리에 원본 복사")
            ]);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await SaveSettingsAsync(settings with { SourceStorageMode = dialog.Value });
    }

    private async Task EditDeletionModeAsync()
    {
        using var dialog = new LibraryChoiceDialog<BookDeletionMode>("도서 삭제 방식",
            "삭제 전에 항상 확인합니다. 외부 원본은 그대로 유지됩니다.", [
                new(BookDeletionMode.Ask, "삭제할 때마다 선택"),
                new(BookDeletionMode.RecordsOnly, "기록만 삭제 · 라이브러리 파일 유지"),
                new(BookDeletionMode.RecordsAndFiles, "기록과 관리 파일 삭제 · TXT 사본, EPUB 전체 판본, 표지 포함")
            ], "저장", (int)settings.DeletionMode);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await SaveSettingsAsync(settings with { DeletionMode = dialog.Value });
    }

    private Task SaveSettingsAsync(AppSettings value) => WorkAsync("설정을 저장하는 중…", async token =>
    {
        await Task.Run(() => store.Save(value), token);
        settings = value;
        return "설정을 저장했습니다.";
    });

    private async Task EditProfileAsync()
    {
        if (Current is not { } row)
            return;
        await WorkAsync("도서별 변환 설정", async token =>
        {
            var book = await Task.Run(() => library.GetBook(row.Id), token);
            string? cover = book.Override?.CoverPath is { } relative ? Path.Combine(library.Root, relative) : null;
            using var dialog = new LibraryOptionsDialog(settings, book, cover);
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return null;
            var profile = dialog.Profile;
            await Task.Run(() => library.SetProfileAsync(row.Id, profile, token), token);
            return "도서별 변환 설정을 저장했습니다.";
        });
    }

    private async Task ReplaceSourceAsync(bool relink)
    {
        if (ReaderBusy(Current?.Id)) return;
        if (Current is not { } row)
            return;
        using var picker = new OpenFileDialog { Filter = "TXT 도서 (*.txt)|*.txt", CheckFileExists = true };
        if (picker.ShowDialog(this) != DialogResult.OK)
            return;
        string input = picker.FileName;
        await WorkAsync("원본 해시를 확인하는 중…", async token =>
        {
            if (relink)
                await Task.Run(() => library.RelinkTextAsync(row.Id, input, token), token);
            else
                await Task.Run(() => library.ImportTextAsync(input, settings.SourceStorageMode,
                    replaceBook: row.Id, token: token), token);
            return relink ? "원본 경로를 연결했습니다." : "TXT를 도서에 등록했습니다.";
        });
    }

    private async Task DeleteAsync()
    {
        if (Selected.Any(r => ReaderBusy(r.Id))) return;
        var selected = Selected;
        if (selected.Length == 0 || active is not null)
            return;
        using var dialog = new LibraryDeleteDialog(selected, settings.DeletionMode);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        bool files = dialog.DeleteManagedFiles;
        await WorkAsync(files ? "도서 기록과 관리 파일을 삭제하는 중…" : "도서 기록을 삭제하는 중…", async token =>
        {
            await Task.Run(() => library.DeleteBooksAsync(selected.Select(row => row.Id), files, token), token);
            return files ? $"{selected.Length:N0}권의 기록과 관리 파일을 삭제했습니다." :
                $"{selected.Length:N0}권의 기록을 삭제했습니다. 파일은 유지했습니다.";
        });
    }

    private async Task ArchiveAsync()
    {
        var selected = Selected;
        if (selected.Length == 0)
            return;
        bool archive = !Archived;
        string target = selected.Length == 1 ? $"「{selected[0].Title}」" : $"선택한 도서 {selected.Length:N0}권";
        string caption = archive
            ? $"{target}을 보관함으로 이동할까요?\n\n파일과 변환 기록은 유지되며 보관함에서 복원할 수 있습니다."
            : $"{target}을 복원할까요?";
        if (MessageBox.Show(this, caption, archive ? "보관함으로 이동" : "도서 복원", MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;
        await WorkAsync(archive ? "보관함으로 이동하는 중…" : "도서 복원 중…", token => Task.Run<string?>(() =>
        {
            library.SetArchived(selected.Select(book => book.Id), archive, token);
            return archive ? "선택 도서를 보관함으로 이동했습니다." : "선택 도서를 복원했습니다.";
        }, token));
    }



    private async Task OpenFolderAsync(bool sourceOnly = false)
    {
        if (Current is not { } row)
            return;
        await WorkAsync("파일 경로를 확인하는 중…", async token =>
        {
            var book = await Task.Run(() => library.GetBook(row.Id), token);
            string? source = book.Source?.Locations.FirstOrDefault(location => location.Availability == Availability.Available)
                is { } location ? library.Resolve(location) : null;
            string? result = book.Editions.FirstOrDefault(edition => edition.Availability == Availability.Available)
                is { } edition ? library.Resolve(edition) : null;
            string path = (sourceOnly ? source : result ?? source) ?? throw new IOException("열 수 있는 파일의 경로가 없습니다.");
            OpenWithSystem(Path.GetDirectoryName(path)!);
            return null;
        }, refresh: false);
    }

    private Task PreviewAsync() => Current is { } row ? WorkAsync("원문 미리보기", async token =>
    {
        var book = await Task.Run(() => library.GetBook(row.Id), token);
        var source = book.Source ?? throw new IOException("미리 볼 TXT가 없습니다.");
        var location = source.Locations.FirstOrDefault(item => item.Availability == Availability.Available)
            ?? throw new IOException("미리 볼 수 있는 TXT 경로가 없습니다.");
        var profile = book.Override?.Effective(Defaults) ?? Defaults;
        var path = library.Resolve(location);
        var result = await PreviewService.ReadAsync(path, profile.Options, profile.ChaptersFor(source.Sha256), token);
        if (result.Error is not null)
            throw new InvalidDataException(result.Error);
        using var dialog = new Form { Text = book.Metadata.Title + " — 원문 미리보기", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(900, 555), MinimumSize = new Size(660, 400), ShowInTaskbar = false };
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(new TabPage("변환 구조"));
        tabs.TabPages.Add(new TabPage("원문"));
        tabs.TabPages.Add(new TabPage("목차"));
        tabs.TabPages[0].Controls.Add(ReadonlyText(string.Join(Environment.NewLine, result.Blocks.Select(block => block.Text))));
        tabs.TabPages[1].Controls.Add(ReadonlyText(result.Source.ReplaceLineEndings(Environment.NewLine)));
        var decisions = profile.ChapterSourceSha256 == source.Sha256 && profile.ChapterEdits is not null
            ? new Dictionary<long, bool>(profile.ChapterEdits) : [];
        var review = new ChapterReviewPanel(path, profile.Options, decisions, token);
        tabs.TabPages[2].Controls.Add(review);
        bool started = false;
        tabs.SelectedIndexChanged += async (_, _) =>
        {
            if (started || tabs.SelectedIndex != 2) return;
            started = true;
            await review.InspectAsync();
        };
        dialog.Controls.Add(tabs);
        string label = PreviewService.EncodingText(result.Encoding, preview: true) + (result.Truncated ? " · 변환 구조와 원문은 앞부분만 표시" : "");
        dialog.Controls.Add(new Label { Text = label, Dock = DockStyle.Bottom, Height = 27 });
        dialog.ShowDialog(this);
        if (!review.Edited)
            return null;
        if (book.Override is null && MessageBox.Show(this,
            "현재 변환 옵션과 챕터 지정을 이 도서의 별도 설정으로 저장할까요?", Text,
            MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return null;
        await Task.Run(() => library.SetProfileAsync(row.Id, profile with
        {
            ChapterEdits = decisions, ChapterSourceSha256 = source.Sha256
        }, token), token);
        return "도서의 챕터 지정을 저장했습니다.";
    }) : Task.CompletedTask;

    private Task HistoryAsync() => Current is { } row ? WorkAsync("변환 기록", async token =>
    {
        var entries = await Task.Run(() => library.History(row.Id), token);
        ShowText(row.Title + " — 변환 기록", entries.Count == 0 ? ["기록된 작업이 없습니다."] :
            entries.Select(job => $"{LocalDate(job.StartedUtc)}  {JobLabel(job.State)}  {job.Message}"));
        return null;
    }, refresh: false) : Task.CompletedTask;

    private Task OpenIndependentAsync()
    {
        using var form = new MainForm(store);
        form.ShowDialog(this);
        var loaded = store.Load();
        settings = loaded.Settings;
        return RefreshAsync(reloadFacets: true);
    }

    private void ShowText(string caption, IEnumerable<string> lines)
    {
        using var form = new Form { Text = caption, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(670, 350), MinimizeBox = false, ShowInTaskbar = false };
        form.Controls.Add(ReadonlyText(string.Join(Environment.NewLine, lines)));
        form.ShowDialog(this);
    }

    private static TextBox ReadonlyText(string text) => new()
    {
        Text = text, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill, BackColor = Ui.Paper, ForeColor = Ui.Ink
    };

    private static void OpenWithSystem(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    private static string JobLabel(string state) => state switch
    {
        "queued" => "대기", "running" => "변환 중", "succeeded" => "완료", "cancelled" => "취소",
        "skipped" => "건너뜀", "interrupted" => "중단", "commit_pending" => "복구 대기", _ => "실패"
    };
}

using System.Diagnostics;
using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal sealed partial class LibraryForm
{
    private Task LinkExistingAsync() => Current is { } row ? WorkAsync("연결 후보를 조회하는 중…", async token =>
    {
        if (ReaderBusy()) return null;
        var candidates = await Task.Run(() => library.LinkCandidates(row.Id), token);
        var options = candidates.Select(item => new Choice<LinkCandidate?>(item, CandidateLabel(item)))
            .Append(new(null, "제목, 저자 또는 파일명으로 직접 찾기"));
        using var picker = new LibraryChoiceDialog<LinkCandidate?>("TXT와 기존 EPUB 연결",
            "같은 이름으로 찾은 후보를 확인하거나 직접 검색하세요.", options);
        if (picker.ShowDialog(this) != DialogResult.OK)
            return null;
        var target = picker.Value;
        if (target is null)
        {
            using var searchDialog = new Form { Text = "연결할 도서 검색", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(420, 93), ShowInTaskbar = false, Padding = new Padding(12) };
            var box = new TextBox { PlaceholderText = "제목, 저자, 파일명", Dock = DockStyle.Top, AccessibleName = "연결할 도서 검색어" };
            var find = Ui.Button("검색", true);
            find.DialogResult = DialogResult.OK;
            var buttons = Ui.Buttons(find);
            buttons.Dock = DockStyle.Bottom;
            searchDialog.Controls.Add(box);
            searchDialog.Controls.Add(buttons);
            searchDialog.AcceptButton = find;
            if (searchDialog.ShowDialog(this) != DialogResult.OK)
                return null;
            string query = box.Text;
            var matches = await Task.Run(() => library.LinkTargets(row.Id, query, wantTxt: !row.HasTxt), token);
            if (matches.Count == 0)
            {
                ShowText("연결할 도서 검색", ["검색 결과가 없습니다."]);
                return null;
            }
            using var results = new LibraryChoiceDialog<LinkCandidate>("연결할 도서 선택", "검색 결과에서 도서를 선택하세요.",
                matches.Select(item => new Choice<LinkCandidate>(item, CandidateLabel(item))));
            if (results.ShowDialog(this) != DialogResult.OK)
                return null;
            target = results.Value;
        }

        string destination = row.HasTxt ? row.Id : target.BookId;
        string? edition = target.EditionId;
        if (!row.HasTxt)
        {
            var current = await Task.Run(() => library.GetBook(row.Id), token);
            var imported = current.Editions.Where(item => item.Provenance == "imported" && item.Availability != Availability.Removed)
                .ToArray();
            if (imported.Length > 1)
            {
                using var selectEdition = new LibraryChoiceDialog<Edition>("EPUB 버전 선택", "연결할 EPUB 버전을 선택하세요.",
                    imported.Select(item => new Choice<Edition>(item, LocalDate(item.CreatedUtc) + " · " + SizeText(item.Bytes))));
                if (selectEdition.ShowDialog(this) != DialogResult.OK)
                    return null;
                edition = selectEdition.Value.Id;
            }
            else
                edition = imported.FirstOrDefault()?.Id;
        }
        if (edition is null)
            throw new InvalidOperationException("연결할 수 있는 기존 EPUB을 찾을 수 없습니다.");
        string editionId = edition;
        int policy = ConfirmLink();
        if (policy == 0)
            return null;
        await Task.Run(() => library.LinkEditionAsync(editionId, destination, policy == 2, token), token);
        await RefreshAsync(reloadFacets: true, select: destination);
        return "기존 EPUB 연결 완료";
    }) : Task.CompletedTask;

    private static string CandidateLabel(LinkCandidate item) => item.File is null
        ? $"{item.Title} · {item.Format}" : $"{item.Title} · {item.Format} · {item.File}";

    private async Task LinkFromFileAsync()
    {
        if (ReaderBusy()) return;
        if (Current is not { HasTxt: true } row)
            return;
        using var picker = new OpenFileDialog { Filter = "EPUB 도서 (*.epub)|*.epub", CheckFileExists = true };
        if (picker.ShowDialog(this) != DialogResult.OK)
            return;
        int policy = ConfirmLink();
        if (policy == 0)
            return;
        string file = picker.FileName;
        await WorkAsync("EPUB을 확인하는 중…", async token =>
        {
            await Task.Run(() => library.ImportEpubAsync(file, row.Id, policy == 2, token), token);
            return "기존 EPUB 연결 완료";
        });
    }

    private int ConfirmLink()
    {
        using var confirm = new LibraryChoiceDialog<int>("기존 EPUB 연결",
            "과거 변환 설정을 확인할 수 없는 EPUB을 연결합니다.", [
                new(1, "연결만 하기"),
                new(2, "기존 EPUB 사용 · 미변환 일괄 작업에서 제외")
            ], "연결");
        return confirm.ShowDialog(this) == DialogResult.OK ? confirm.Value : 0;
    }

    private Task ToggleAcceptedAsync() => Current is { } row ? WorkAsync("기존 EPUB 사용 설정", async token =>
    {
        await Task.Run(() => library.AcceptExisting(row.Id, !row.AcceptedExisting), token);
        return row.AcceptedExisting ? "미변환 일괄 작업에 다시 포함했습니다." : "미변환 일괄 작업에서 제외했습니다.";
    }) : Task.CompletedTask;

    private async Task PruneAsync()
    {
        if (ReaderBusy(Current?.Id)) return;
        if (Current is not { } row || MessageBox.Show(this,
            $"「{row.Title}」의 이전 관리 EPUB 파일을 삭제할까요? 대표 EPUB과 변환 기록은 보관합니다.",
            "이전 EPUB 버전 정리", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;
        await WorkAsync("이전 판본 정리 중…", async token =>
        {
            int count = await Task.Run(() => library.PruneOldEditionsAsync(row.Id, token), token);
            return $"이전 EPUB {count:N0}개 정리 완료";
        });
    }

    private async Task ChangeLibraryFolderAsync()
    {
        if (ReaderBusy()) return;
        using var picker = new FolderBrowserDialog
        {
            SelectedPath = library.Root, Description = "열거나 복사할 라이브러리 폴더를 선택하세요.", UseDescriptionForTitle = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK)
            return;
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(picker.SelectedPath));
        if (string.Equals(target, library.Root, StringComparison.OrdinalIgnoreCase))
            return;
        var previous = library;
        var preferences = settings with { LibraryRoot = target };
        await WorkAsync("라이브러리 폴더를 변경하는 중…", async token =>
        {
            var (replacement, notices) = await Task.Run(async () =>
            {
                if (!File.Exists(Path.Combine(target, BookLibrary.DatabaseFileName)))
                    await previous.CopyToAsync(target, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var opened = new BookLibrary(target);
                try
                {
                    var recovery = await opened.RecoverAsync(token).ConfigureAwait(false);
                    await opened.ReconcileAsync(token: token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    store.Save(preferences);
                    return (opened, recovery);
                }
                catch
                {
                    opened.Dispose();
                    throw;
                }
            }, token);
            library = replacement;
            settings = preferences;
            filter = new(BookFilter.All);
            libraryPath.Text = replacement.Root;
            previous.Dispose();
            return ReportRecovery(notices, "라이브러리 폴더를 변경했습니다.");
        });
    }

    private async Task BackupAsync()
    {
        using var mode = new LibraryChoiceDialog<int>("라이브러리 백업", "백업에 포함할 항목을 선택하세요.", [
            new(1, "전체 백업 · DB, 관리 파일, 설정"),
            new(2, "전체 백업 · 외부 참조 TXT도 포함"),
            new(0, "SQLite DB만 백업")
        ], "계속");
        if (mode.ShowDialog(this) != DialogResult.OK)
            return;
        using var picker = new FolderBrowserDialog { Description = "백업을 저장할 폴더를 선택하세요." };
        if (picker.ShowDialog(this) != DialogResult.OK)
            return;
        int selected = mode.Value;
        string destination = picker.SelectedPath;
        await WorkAsync("라이브러리 백업 중…", async token =>
        {
            string output = await Task.Run(() => library.BackupAsync(destination, store.FilePath,
                selected > 0, selected == 2, token), token);
            ShowText("라이브러리 백업 완료", [output]);
            return "라이브러리 백업 완료";
        }, refresh: false);
    }

    private async Task RestoreAsync()
    {
        if (ReaderBusy()) return;
        using var backup = new FolderBrowserDialog { Description = "manifest.json이 있는 전체 백업 폴더를 선택하세요." };
        if (backup.ShowDialog(this) != DialogResult.OK)
            return;
        using var output = new FolderBrowserDialog { Description = "복원본을 저장할 폴더를 선택하세요." };
        if (output.ShowDialog(this) != DialogResult.OK)
            return;
        string backupPath = backup.SelectedPath, destination = output.SelectedPath;
        await WorkAsync("백업을 검증하고 복원하는 중…", async token =>
        {
            string restored = await Task.Run(() => BookLibrary.RestoreBackupAsync(backupPath, destination, token), token);
            if (MessageBox.Show(this, $"복원 위치\n{restored}\n\n복원한 라이브러리를 새 창에서 열까요?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            {
                var start = new ProcessStartInfo(Environment.ProcessPath ?? Application.ExecutablePath);
                start.ArgumentList.Add("--library");
                start.ArgumentList.Add(restored);
                Process.Start(start)?.Dispose();
            }
            return "라이브러리 복원 완료";
        }, refresh: false);
    }
}

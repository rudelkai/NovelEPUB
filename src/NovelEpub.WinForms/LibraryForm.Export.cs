using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal sealed partial class LibraryForm
{
    private async Task ExtractTextAsync()
    {
        var selected = Selected.Where(row => row.HasEpub).ToArray();
        if (selected.Length == 0)
            return;
        using var picker = new FolderBrowserDialog
        {
            Description = $"EPUB {selected.Length:N0}권을 UTF-8 TXT로 저장할 폴더를 선택하세요.",
            UseDescriptionForTitle = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK)
            return;
        string destination = picker.SelectedPath;
        var defaults = Defaults;
        await WorkAsync("EPUB 본문을 추출하는 중…", async token =>
        {
            var errors = new List<string>();
            string? output = null;
            for (int i = 0; i < selected.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var book = selected[i];
                work.Text = $"EPUB → TXT  {i + 1:N0}/{selected.Length:N0}";
                itemProgress.Value = 0;
                int version = epoch;
                var progress = new Progress<int>(value => { if (epoch == version) itemProgress.Value = value; });
                try
                {
                    output = await Task.Run(() => library.ExportTextAsync(book.Id, defaults, destination, progress, token), token);
                }
                catch (Exception ex) when (IsOperationalError(ex)) { errors.Add($"{book.Title} · {ex.Message}"); }
                totalProgress.Value = (i + 1) * 100 / selected.Length;
            }
            string report = $"TXT 저장 {selected.Length - errors.Count:N0}권 · 실패 {errors.Count:N0}권";
            if (errors.Count > 0)
                ShowText("EPUB → TXT 변환 결과", new[] { report, destination }.Concat(errors));
            return selected.Length == 1 && output is not null ? "TXT 저장 완료 · " + Path.GetFileName(output) : report;
        });
    }

    private async Task ExportAsync()
    {
        var selected = Selected.Where(row => row.HasEpub).ToArray();
        if (selected.Length == 0)
        {
            ShowText("EPUB 내보내기", ["선택한 도서에 내보낼 EPUB이 없습니다. 먼저 변환하세요."]);
            return;
        }
        using var options = new LibraryChoiceDialog<ExportLayout>("EPUB 내보내기", "파일 이름과 폴더 구성을 선택하세요.", [
            new(ExportLayout.Author, "저자 / 제목.epub"),
            new(ExportLayout.Series, "시리즈 / 권수 - 제목.epub"),
            new(ExportLayout.OriginalName, "기존 이름.epub")
        ]);
        if (options.ShowDialog(this) != DialogResult.OK)
            return;
        using var folderPicker = new FolderBrowserDialog { Description = "EPUB을 복사할 폴더를 선택하세요." };
        if (folderPicker.ShowDialog(this) != DialogResult.OK)
            return;
        using var collision = new LibraryChoiceDialog<ExportCollision>("이름 충돌", "같은 이름이 있을 때 적용할 동작을 선택하세요.", [
            new(ExportCollision.Number, "번호를 붙여 복사"),
            new(ExportCollision.Skip, "건너뛰기"),
            new(ExportCollision.Overwrite, "기존 EPUB 덮어쓰기")
        ], "내보내기");
        if (collision.ShowDialog(this) != DialogResult.OK)
            return;
        if (collision.Value == ExportCollision.Overwrite &&
            MessageBox.Show(this, "내보내기 대상 폴더의 같은 이름 EPUB을 덮어쓸까요?", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;
        var mode = collision.Value;
        var layout = options.Value;
        string destination = folderPicker.SelectedPath;
        var profile = Defaults;
        await WorkAsync("EPUB 내보내기…", async token =>
        {
            int copied = 0, skipped = 0;
            var errors = new List<string>();
            foreach (var book in selected)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    string? result = await Task.Run(() => library.ExportAsync(book.Id, profile, destination, layout, mode, token), token);
                    if (result is null) skipped++;
                    else copied++;
                }
                catch (Exception ex) when (IsOperationalError(ex))
                {
                    errors.Add($"{book.Title} · {ex.Message}");
                }
                totalProgress.Value = (copied + skipped + errors.Count) * 100 / selected.Length;
            }
            string report = $"내보냄 {copied:N0} · 건너뜀 {skipped:N0} · 오류 {errors.Count:N0}";
            if (errors.Count > 0)
                ShowText("내보내기 결과", new[] { report }.Concat(errors));
            return report;
        });
    }
}

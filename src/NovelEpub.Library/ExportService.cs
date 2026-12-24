using NovelEpub.Core.Epub;

namespace NovelEpub.Library;

public enum ExportLayout { Author, Series, OriginalName }
public enum ExportCollision { Number, Skip, Overwrite }

public sealed partial class BookLibrary
{
    public async Task<string> ExportTextAsync(string bookId, LibraryProfile defaults, string directory,
        IProgress<int>? progress = null, CancellationToken token = default)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string output = Path.GetFullPath(directory);
            if (Inside(Root, output) || HasReparsePoint(output))
                throw new IOException("라이브러리 밖에 있는 일반 폴더를 TXT 저장 위치로 선택하세요.");
            var book = GetBook(bookId);
            var edition = await FindReadableAsync(book, defaults, token).ConfigureAwait(false)
                ?? throw new IOException("변환할 수 있는 정상 EPUB을 찾을 수 없습니다.");
            return await EpubTextExporter.SaveAsync(Resolve(edition), output, SafeName(book.Metadata.Title!, "도서"),
                progress, token).ConfigureAwait(false);
        }
        finally { operations.Release(); }
    }

    public async Task<string?> ExportAsync(string bookId, LibraryProfile defaults, string directory, ExportLayout layout,
        ExportCollision collision, CancellationToken token = default)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            var book = GetBook(bookId);
            var edition = await FindReadableAsync(book, defaults, token).ConfigureAwait(false)
                ?? throw new IOException("내보낼 EPUB을 찾을 수 없습니다.");
            using var db = database.Open();
            string original = db.Scalar(null, """
                SELECT coalesce(e.original_name, b.file_stem) FROM editions e JOIN books b ON b.id=e.book_id
                WHERE e.id=$id
                """, ("id", edition.Id)) as string ?? book.Metadata.Title!;
            string root = Path.GetFullPath(directory);
            if (Inside(Root, root))
                throw new IOException("관리 라이브러리 밖의 폴더를 선택하세요.");
            string filename = layout == ExportLayout.OriginalName ? original : book.Metadata.Title!;
            string output = layout switch
            {
                ExportLayout.Author => Path.Combine(root, SafeName(book.Metadata.Author ?? "", "저자 미상")),
                ExportLayout.Series => Path.Combine(root, SafeName(book.Metadata.Series ?? "", "시리즈 없음")),
                _ => root
            };
            if (layout == ExportLayout.Series && book.Metadata.Volume is { } volume)
                filename = FormattableString.Invariant($"{volume:G29} - {filename}");
            string stem = SafeName(filename, "도서");
            if (HasReparsePoint(output))
                throw new IOException("내보내기 경로에 링크 또는 정션이 포함되어 있습니다.");
            Directory.CreateDirectory(output);
            string target = Path.Combine(output, stem + ".epub");
            if (collision == ExportCollision.Skip && File.Exists(target))
                return null;
            temporary = Path.Combine(output, ".novel-export-" + Id() + ".tmp");
            var copied = await LibraryFiles.FingerprintAsync(Resolve(edition), token, temporary).ConfigureAwait(false);
            if (copied.Hash != edition.FileHash)
                throw new InvalidDataException("EPUB가 변경되어 내보내기를 중단했습니다.");
            token.ThrowIfCancellationRequested();
            if (collision == ExportCollision.Overwrite)
            {
                if (HasReparsePoint(target))
                    throw new IOException("링크 또는 정션을 덮어쓸 수 없습니다.");
                if (db.Scalar(null, "SELECT 1 FROM edition_origins WHERE path_key=$path LIMIT 1",
                    ("path", PathKey(target))) is not null)
                    throw new IOException("라이브러리에 가져온 EPUB 원본 경로는 덮어쓸 수 없습니다.");
                File.Move(temporary, target, overwrite: true);
            }
            else
            {
                for (int suffix = 2; ; suffix++)
                {
                    try
                    {
                        File.Move(temporary, target);
                        break;
                    }
                    catch (IOException) when (File.Exists(target))
                    {
                        if (collision == ExportCollision.Skip)
                            return null;
                        target = Path.Combine(output, $"{stem} ({suffix}).epub");
                    }
                }
            }
            temporary = null;
            return target;
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (LibraryFiles.IsFileError(ex)) { }
            }
            operations.Release();
        }
    }

    internal static bool Inside(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool HasReparsePoint(string path)
    {
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    return true;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return false;
    }

    internal static string SafeName(string value, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string trimmed = string.Concat(value.EnumerateRunes().Take(110).Select(rune =>
            rune.Value < 32 || (rune.IsAscii && ("<>:\"/\\|?*".Contains((char)rune.Value) ||
                invalid.Contains((char)rune.Value))) ? "_" : rune.ToString())).Trim().TrimEnd('.', ' ');
        if (trimmed.Length == 0)
            return fallback;
        var first = trimmed.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (first is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            first.Length == 4 && (first.StartsWith("COM", StringComparison.Ordinal) ||
                first.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(first[3]))
            return "_" + trimmed;
        return trimmed;
    }
}

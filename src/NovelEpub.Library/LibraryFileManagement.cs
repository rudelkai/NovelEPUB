namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    public async Task<int> PruneOldEditionsAsync(string bookId, CancellationToken token = default)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var book = GetBook(bookId);
            if (book.PreferredEditionId is null)
                return 0;
            var alternatives = book.Editions.Where(e => e.Id != book.PreferredEditionId &&
                e.Availability != Availability.Removed).ToArray();
            if (alternatives.Length == 0)
                return 0;
            var preferred = book.Editions.Single(edition => edition.Id == book.PreferredEditionId);
            if (!await VerifyEditionAsync(preferred, token).ConfigureAwait(false))
                throw new InvalidOperationException("대표 EPUB의 무결성을 확인한 뒤 이전 버전을 정리할 수 있습니다.");
            int count = 0;
            using var db = database.Open();
            foreach (var edition in alternatives)
            {
                token.ThrowIfCancellationRequested();
                string path = Resolve(edition);
                try
                {
                    var (_, matches) = await CheckManagedAsync(db, edition.Path, path, edition.FileHash, token)
                        .ConfigureAwait(false);
                    if (!matches)
                        throw new IOException($"기록과 다른 EPUB은 삭제할 수 없습니다. ({path})");
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
                if (db.Scalar(null, "SELECT 1 FROM editions WHERE path=$path AND id<>$id", ("path", edition.Path),
                    ("id", edition.Id)) is not null)
                    throw new IOException("다른 도서가 참조하는 관리 EPUB입니다.");
                if (db.Scalar(null, "SELECT 1 FROM edition_origins WHERE path_key=$path", ("path", PathKey(path))) is not null)
                    throw new IOException("다른 가져오기에서 원본으로 지정한 EPUB입니다.");
                try { File.Delete(path); }
                catch (DirectoryNotFoundException) { }
                db.Execute(null, "UPDATE editions SET availability=$removed WHERE id=$id",
                    ("removed", (int)Availability.Removed), ("id", edition.Id));
                db.Execute(null, """
                    DELETE FROM reading_positions WHERE book_id=$id AND format='EPUB' AND file_sha256=$hash
                    AND NOT EXISTS (SELECT 1 FROM editions WHERE book_id=$id AND output_sha256=$hash AND availability<>$removed)
                    """, ("id",bookId),("hash",edition.Sha256),("removed",(int)Availability.Removed));
                if (edition.Sha256 != preferred.Sha256) RemoveReaderIndexes(bookId, edition.Sha256);
                count++;
            }
            return count;
        }
        finally { operations.Release(); }
    }
}

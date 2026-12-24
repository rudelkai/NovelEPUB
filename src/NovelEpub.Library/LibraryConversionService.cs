using Microsoft.Data.Sqlite;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.Library;

public sealed partial class BookLibrary
{
    private sealed record PendingJob(string Id, string Book, string Source, string State, string? Staging,
        string Final, string? Hash);

    public async Task<LibraryConversionResult> ConvertAsync(string bookId, LibraryProfile defaults, bool force = false,
        IProgress<LibraryProgress>? progress = null, CancellationToken token = default)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        string? job = null;
        string? staging = null;
        bool pending = false;
        try
        {
            var book = GetBook(bookId);
            if (book.Source is not { } source || book.Archived)
                return new("skipped", "변환할 TXT 원본이 없습니다.");
            if (!force && book.AcceptedExisting)
                foreach (var existing in book.Editions.Where(e => e.Provenance == "manual_link" &&
                    e.SourceSha256 == source.Sha256 && e.Availability != Availability.Removed))
                    if (await VerifyEditionAsync(existing, token).ConfigureAwait(false))
                        return new("skipped", "기존 EPUB을 사용하도록 설정된 도서입니다.");

            var profile = book.Override?.Effective(defaults) ?? defaults;
            var fingerprint = ConversionFingerprint.Create(source.Sha256, profile, book.Metadata);
            job = Id();
            string jobRoot = Stage(job);
            using var db = database.Open();
            string final = NextBookFile(Root, db, null, bookId, ".epub");
            db.Execute(null, """
                INSERT INTO conversion_jobs(id,book_id,source_id,conversion_key,settings_hash,requested_options_json,
                    engine_compat_version,state,started_utc,final_path,preset)
                VALUES($id,$book,$source,$key,$hash,$options,$version,'running',$now,$final,$preset)
                """, ("id", job), ("book", bookId), ("source", source.Id), ("key", fingerprint.Key),
                ("hash", fingerprint.SettingsHash), ("options", fingerprint.OptionsJson),
                ("version", ConversionFingerprint.VersionFor(profile.Options)), ("now", Now()), ("final", final),
                ("preset", profile.Options.Style.ToString()));
            progress?.Report(new(bookId, "running"));

            using var input = await OpenVerifiedSourceAsync(book, token).ConfigureAwait(false);
            if (!force)
            {
                foreach (var previous in book.Editions.Where(e => e.Provenance == "generated" &&
                    e.Key == fingerprint.Key && e.Availability != Availability.Removed))
                {
                    if (!await VerifyEditionAsync(previous, token).ConfigureAwait(false))
                        continue;
                    string message = "동일 원본과 설정으로 검증된 EPUB이 있습니다.";
                    Finish(job, "skipped", message);
                    return new("skipped", message, previous.Id);
                }
            }

            staging = ManagedPath(jobRoot);
            string snapshot = Path.Combine(staging, "source.txt");
            var digest = await LibraryFiles.FingerprintAsync(input.Stream, input.Path, token, snapshot).ConfigureAwait(false);
            if (digest.Hash != source.Sha256)
                throw new InvalidDataException("원본 TXT의 내용이 변경되었습니다.");
            CoverOptions? cover = null;
            if (profile.CoverPath is { } coverPath)
            {
                string snapshotCover = Path.Combine(staging, "cover" + Path.GetExtension(coverPath));
                var coverDigest = await LibraryFiles.FingerprintAsync(ManagedPath(coverPath), token, snapshotCover)
                    .ConfigureAwait(false);
                if (coverDigest.Hash != profile.CoverSha256)
                    throw new InvalidDataException("관리 표지가 바뀌었습니다. 도서 설정에서 표지를 다시 선택하세요.");
                cover = new(snapshotCover, profile.IncludeCoverPage);
            }

            // Hold both read handles while the engine reopens the snapshot during its encoding and conversion passes.
            await using var snapshotLock = LibraryFiles.Open(snapshot);
            var converter = new EpubConverter();
            var result = await converter.ConvertAsync(new(snapshot, Path.Combine(staging, "output"),
                profile.Options with { Overwrite = false }, book.Metadata, profile.ChaptersFor(source.Sha256), cover),
                new ForwardProgress(bookId, progress), token).ConfigureAwait(false);
            if (result.Status == ConversionStatus.Cancelled)
                throw new OperationCanceledException(token);
            if (result.Status != ConversionStatus.Succeeded || result.OutputPath is null)
                throw new InvalidDataException(result.Error ?? "EPUB 변환에 실패했습니다.");
            string output = Path.GetFullPath(result.OutputPath);
            if (Path.GetDirectoryName(output) != Path.Combine(staging, "output"))
                throw new InvalidDataException("변환 출력 경로를 확인할 수 없습니다.");
            if ((await LibraryFiles.FingerprintAsync(input.Path, token).ConfigureAwait(false)).Hash != source.Sha256)
            {
                MarkLocation(source.Id, input.Location, Availability.Changed);
                throw new InvalidDataException("변환 도중 TXT 원본이 변경되었습니다.");
            }
            Fingerprint generated;
            EpubIntegrity? integrity;
            await using (var resultFile = LibraryFiles.Open(output))
            {
                generated = await LibraryFiles.FingerprintAsync(resultFile, output, token).ConfigureAwait(false);
                integrity = EpubIntegrity.Inspect(resultFile, generated.Hash, token);
            }
            token.ThrowIfCancellationRequested();
            string outputRelative = Path.GetRelativePath(Root, output);
            db.Execute(null, """
                UPDATE conversion_jobs SET state='commit_pending',staging_path=$path,expected_output_sha256=$sha,
                    encoding=$encoding,warnings=$warnings WHERE id=$id
                """, ("path", outputRelative), ("sha", generated.Hash), ("encoding", result.Encoding?.EncodingName),
                ("warnings", string.Join(Environment.NewLine, result.Warnings)), ("id", job));
            pending = true;
            PublishOutput(output, ManagedPath(final));
            Complete(new(job, bookId, source.Id, "commit_pending", outputRelative, final, generated.Hash), integrity);
            pending = false;
            return new("succeeded", EditionId: job);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !pending)
        {
            if (job is not null)
                Finish(job, "cancelled", "변환을 취소했습니다.");
            return new("cancelled", "변환을 취소했습니다.");
        }
        catch (Exception ex) when (LibraryFiles.IsFileError(ex) || ex is ArgumentException or SqliteException or InvalidOperationException)
        {
            if (pending)
            {
                RecoveryRequired = true;
                return new("commit_pending", "결과 등록을 마치지 못했습니다. 재실행 시 복구합니다. " + ex.Message);
            }
            if (job is not null)
                Finish(job, "failed", ex.Message, ex.GetType().Name);
            return new("failed", ex.Message);
        }
        finally
        {
            if (staging is not null && !pending)
                LibraryFiles.CleanDirectory(staging);
            operations.Release();
        }
    }

    private async Task<VerifiedSource> OpenVerifiedSourceAsync(BookDetails book, CancellationToken token)
    {
        var source = book.Source!;
        foreach (var location in source.Locations)
        {
            FileStream? handle = null;
            try
            {
                string path = Resolve(location);
                handle = LibraryFiles.Open(path);
                var fingerprint = await LibraryFiles.FingerprintAsync(handle, path, token).ConfigureAwait(false);
                if (fingerprint.Hash == source.Sha256)
                {
                    using var db = database.Open();
                    WriteLocation(db, null, source.Id, location.Path, location.Storage, fingerprint);
                    var verified = new VerifiedSource(path, location, handle);
                    handle = null;
                    return verified;
                }
                MarkLocation(source.Id, location, Availability.Changed);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                MarkLocation(source.Id, location, Availability.Missing);
            }
            catch (Exception ex) when (LibraryFiles.IsFileError(ex))
            {
                MarkLocation(source.Id, location, Availability.Inaccessible);
            }
            finally { handle?.Dispose(); }
        }
        throw new InvalidDataException("원본 TXT가 변경되었거나 열 수 없습니다. 같은 원본을 다시 연결하거나 새 버전으로 등록하세요.");
    }

    private void MarkLocation(string source, SourceLocation location, Availability status)
    {
        using var db = database.Open();
        db.Execute(null, "UPDATE source_locations SET availability=$status WHERE source_id=$source AND path_key=$path",
            ("status", (int)status), ("source", source), ("path", PathKey(location.Path)));
    }

    private static IEnumerable<Edition> OrderedEditions(BookDetails book, LibraryProfile defaults)
    {
        string? key = book.Source is { } source
            ? ConversionFingerprint.Create(source.Sha256, book.Override?.Effective(defaults) ?? defaults, book.Metadata).Key : null;
        return book.Editions.Where(e => e.Availability != Availability.Removed)
            .OrderByDescending(e => book.AcceptedExisting && e.Provenance == "manual_link" &&
                e.SourceSha256 == book.Source?.Sha256 || key is not null && e.Key == key && !book.AcceptedExisting);
    }

    public async Task<Edition?> FindReadableAsync(BookDetails book, LibraryProfile defaults,
        CancellationToken token = default)
    {
        foreach (var edition in OrderedEditions(book, defaults))
        {
            if (await CheckedEditionAsync(edition, token).ConfigureAwait(false) is { } verified)
                return verified;
        }
        return null;
    }

    private async Task<bool> VerifyEditionAsync(Edition edition, CancellationToken token) =>
        await CheckedEditionAsync(edition, token).ConfigureAwait(false) != null;

    private async Task<Edition?> CheckedEditionAsync(Edition edition, CancellationToken token)
    {
        var check = await CheckAsync(edition.Path, true, edition.Availability, edition.Sha256, edition.Bytes,
            edition.LastWriteTicks, true, true, edition.Integrity, token).ConfigureAwait(false);
        using var db = database.Open();
        SaveEditionCheck(db, edition.Id, check);
        return check.Status != Availability.Available ? null : edition with
        {
            Availability = check.Status, LastWriteTicks = check.Ticks, Bytes = check.Bytes ?? edition.Bytes,
            Integrity = check.Integrity
        };
    }

    public async Task<IReadOnlyList<string>> RecoverAsync(CancellationToken token = default)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        var notices = new List<string>();
        bool needsRecovery = false;
        try
        {
            using var db = database.Open();
            try
            {
                int count = await FinishDeletionsAsync(db).ConfigureAwait(false);
                if (count > 0)
                    notices.Add($"중단된 삭제 작업 복구 완료 · 파일 {count:N0}개");
            }
            catch (IOException ex)
            {
                needsRecovery = true;
                notices.Add(ex.Message);
            }
            var jobs = db.Read(null, """
                SELECT id,book_id,source_id,state,staging_path,final_path,expected_output_sha256 FROM conversion_jobs
                WHERE state IN ('queued','running','commit_pending','interrupted')
                """, r => new PendingJob(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.Text(4), r.GetString(5), r.Text(6)));
            foreach (var job in jobs)
            {
                token.ThrowIfCancellationRequested();
                string stage = ManagedPath(Stage(job.Id));
                if (job.State is "queued" or "running" or "interrupted")
                {
                    if (job.State != "interrupted")
                    {
                        Finish(job.Id, "interrupted", "프로그램이 종료되어 변환이 중단되었습니다.");
                        notices.Add("중단된 변환 작업을 기록했습니다.");
                    }
                    LibraryFiles.CleanDirectory(stage);
                    continue;
                }

                try
                {
                    if (job.Staging is null || job.Hash is null ||
                        (job.Final != LegacyEditionPath(job.Book, job.Id) &&
                        !MatchesBookFile(job.Final, BookFolder(Root, db, null, job.Book), ".epub")))
                        throw new InvalidDataException("복구할 경로나 해시가 기록과 다릅니다.");
                    string final = ManagedPath(job.Final);
                    string staged = ManagedPath(job.Staging);
                    if (Path.GetDirectoryName(staged) != Path.Combine(stage, "output") ||
                        !Path.GetExtension(staged).Equals(".epub", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("복구할 임시 파일의 경로가 올바르지 않습니다.");
                    try
                    {
                        var digest = await LibraryFiles.FingerprintAsync(final, token).ConfigureAwait(false);
                        if (digest.Hash != job.Hash)
                            throw new InvalidDataException("최종 EPUB이 예상 해시와 다릅니다.");
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        var digest = await LibraryFiles.FingerprintAsync(staged, token).ConfigureAwait(false);
                        if (digest.Hash != job.Hash)
                            throw new InvalidDataException("임시 EPUB이 예상 해시와 다릅니다.");
                        PublishOutput(staged, final);
                    }
                    Complete(job);
                    LibraryFiles.CleanDirectory(stage);
                    notices.Add("중단된 EPUB 결과 등록을 복구했습니다.");
                }
                catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
                {
                    Finish(job.Id, "failed", "복구 실패 · " + ex.Message, "Recovery");
                    notices.Add("복구 실패 · " + ex.Message);
                }
                catch (Exception ex) when (LibraryFiles.IsFileError(ex) || ex is SqliteException)
                {
                    needsRecovery = true;
                    notices.Add("복구 대기 · " + ex.Message);
                }
            }
            var pending = db.Read(null, """
                SELECT b.id,b.title FROM layout_pending p JOIN books b ON b.id=p.book_id ORDER BY b.created_utc
                """, r => (Id: r.GetString(0), Title: r.GetString(1)));
            int arranged = 0;
            foreach (var item in pending)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    await ArrangeBookAsync(db, item.Id, token).ConfigureAwait(false);
                    arranged++;
                }
                catch (Exception ex) when (LibraryFiles.IsFileError(ex) || ex is SqliteException)
                {
                    needsRecovery = true;
                    notices.Add($"폴더 정리 보류 · {item.Title} · {ex.Message}");
                }
            }
            if (arranged > 0)
                notices.Add($"제목별 폴더 정리 {arranged:N0}권 완료");
            RecoveryRequired = needsRecovery;
            return notices;
        }
        finally { operations.Release(); }
    }

    private static void PublishOutput(string staged, string final)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        File.Move(staged, final);
    }

    private void Complete(PendingJob pending, EpubIntegrity? integrity = null)
    {
        var file = LibraryFiles.Stamp(ManagedPath(pending.Final));
        using var db = database.Open();
        using var write = db.BeginTransaction();
        db.Execute(write, """
            INSERT INTO editions(id,book_id,source_id,provenance,conversion_key,settings_hash,options_json,
                engine_compat_version,output_sha256,path,byte_length,last_write_ticks,created_utc,encoding,preset,warnings)
            SELECT id,book_id,source_id,'generated',conversion_key,settings_hash,requested_options_json,
                engine_compat_version,expected_output_sha256,final_path,$bytes,$ticks,$now,encoding,preset,warnings
            FROM conversion_jobs WHERE id=$id AND state='commit_pending'
            """, ("id", pending.Id), ("bytes", file.Length), ("ticks", file.Ticks), ("now", Now()));
        db.Execute(write, """
            UPDATE books SET preferred_edition_id=$id,updated_utc=$now,accepted_existing=0
            WHERE id=$book AND current_source_id=$source
            """, ("id", pending.Id), ("book", pending.Book), ("source", pending.Source), ("now", Now()));
        db.Execute(write, """
            UPDATE sources SET detected_encoding=(SELECT encoding FROM conversion_jobs WHERE id=$id) WHERE id=$source
            """, ("id", pending.Id), ("source", pending.Source));
        db.Execute(write, """
            UPDATE conversion_jobs SET state='succeeded',finished_utc=$now,edition_id=$id WHERE id=$id
            """, ("id", pending.Id), ("now", Now()));
        integrity?.Store(db, write, pending.Id);
        if (pending.Final == LegacyEditionPath(pending.Book, pending.Id))
            QueueLayout(db, write, pending.Book);
        write.Commit();
    }

    private void Finish(string job, string state, string? message, string? code = null)
    {
        using var db = database.Open();
        db.Execute(null, """
            UPDATE conversion_jobs SET state=$state,finished_utc=$now,error_code=$code,error_message=$error WHERE id=$id
            """, ("state", state), ("now", Now()), ("code", code), ("error", message), ("id", job));
    }

    private sealed record VerifiedSource(string Path, SourceLocation Location, FileStream Stream) : IDisposable
    {
        public void Dispose() => Stream.Dispose();
    }

    private sealed class ForwardProgress(string book, IProgress<LibraryProgress>? updates) : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value) => updates?.Report(new(book, "running", value));
    }
}

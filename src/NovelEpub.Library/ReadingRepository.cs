using System.Text.Json;
using NovelEpub.Core.Reading;

namespace NovelEpub.Library;

public sealed record ReadingRecord(string Format, string Hash, ReadingPlace Place);

public sealed partial class BookLibrary
{
    public ReadingRecord? ReadPosition(string id, string? format = null, string? hash = null)
    {
        using var db = database.Open();
        using var query = db.Command(null, """
            SELECT format,file_sha256,locator_json FROM reading_positions WHERE book_id=$id
            AND ($format IS NULL OR format=$format) AND ($hash IS NULL OR file_sha256=$hash)
            ORDER BY updated_utc DESC, rowid DESC LIMIT 1
            """, ("id", id), ("format", format), ("hash", hash));
        using var row = query.ExecuteReader();
        if (!row.Read()) return null;
        try
        {
            return JsonSerializer.Deserialize<ReadingPlace>(row.GetString(2)) is { } place
                ? new(row.GetString(0), row.GetString(1), place) : null;
        }
        catch (JsonException) { return null; }
    }

    public void SavePosition(string id, string format, string hash, ReadingPlace place)
    {
        using var db = database.Open();
        db.Execute(null, """
            INSERT INTO reading_positions VALUES($id,$format,$hash,$json,$now)
            ON CONFLICT(book_id,format,file_sha256) DO UPDATE SET locator_json=excluded.locator_json,updated_utc=excluded.updated_utc
            """, ("id", id), ("format", format), ("hash", hash), ("json", JsonSerializer.Serialize(place)), ("now", Now()));
    }

    public string? ReaderSettings(string id)
    {
        using var db = database.Open();
        return db.Scalar(null, "SELECT overrides_json FROM reader_book_settings WHERE book_id=$id", ("id", id)) as string;
    }

    public void SaveReaderSettings(string id, string? json)
    {
        using var db = database.Open();
        if (string.IsNullOrEmpty(json) || json == "{}")
            db.Execute(null, "DELETE FROM reader_book_settings WHERE book_id=$id", ("id", id));
        else
            db.Execute(null, "INSERT OR REPLACE INTO reader_book_settings VALUES($id,$json)", ("id", id), ("json", json));
    }
}

using System.Text.Json;

namespace NovelEpub.WinForms;

internal sealed partial class ReaderForm
{
    private static string LayoutKey(PageGeometry page, TextEngine engine)
    {
        var o = engine.Options;
        // Only metrics and line-breaking options affect page boundaries.
        return JsonSerializer.Serialize(new
        {
            Version = 1, page.Area.Width, page.Area.Height, page.Scale, engine.Face,
            o.Font, o.TitleFont, o.Latin, o.Fallback, o.FontFile,
            FontModified = File.Exists(o.FontFile) ? File.GetLastWriteTimeUtc(o.FontFile).Ticks : 0,
            o.Size, o.TitleScale, o.Weight, o.Italic, o.WidthAxis, o.OpticalSize, o.Tracking,
            o.WordSpace, o.Leading, o.Before, o.After, o.Indent, o.Kerning, o.Ligatures,
            o.KeepSpaces, o.KeepBlank, o.ByWord, o.Kinsoku, o.KeepHeading,
            o.Align, o.Publisher, o.BookFonts, o.Direction
        });
    }

    private async Task VerifyAfterDisplayAsync(CancellationToken token)
    {
        try
        {
            bool valid = await Book.VerifySourceAsync(token);
            if (token.IsCancellationRequested || valid || IsDisposed) return;
            SourceChanged = true;
            FailReading("등록한 원본과 파일 내용이 달라 읽기 창을 닫습니다. 라이브러리에서 파일 연결을 확인하세요.");
        }
        catch (Exception) when (token.IsCancellationRequested || IsDisposed) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            FailReading("원본 파일을 확인할 수 없습니다. " + ex.Message);
        }
    }

    private void FailReading(string message)
    {
        if (failed || IsDisposed) return;
        failed = true;
        work?.Cancel();
        save.Stop();
        BeginInvoke(() =>
        {
            if (IsDisposed) return;
            MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Close();
        });
    }
}

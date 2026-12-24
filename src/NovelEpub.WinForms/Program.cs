using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? requested = args is ["--library", var folder] ? folder : null;
        var store = requested is null ? new SettingsStore() : new SettingsStore(requested);
        var (settings, notice) = store.Load();
        BookLibrary library;
        try
        {
            if (requested is null)
            {
                string defaultRoot = SettingsStore.DefaultLibraryRoot(Application.ExecutablePath);
                string legacyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NovelEPUB Library");
                (library, settings) = store.OpenLibrary(settings, defaultRoot, legacyRoot);
            }
            else
                library = OpenRequestedLibrary(requested);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            Microsoft.Data.Sqlite.SqliteException or ArgumentException or TimeoutException)
        {
            if (MessageBox.Show("라이브러리를 열 수 없습니다.\n" + ex.Message + "\n\n독립 변환을 열까요?",
                "NovelEPUB", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                Application.Run(new MainForm(store));
            return;
        }
        using var form = new LibraryForm(library, store, settings, notice);
        Application.Run(form);
    }

    private static BookLibrary OpenRequestedLibrary(string requested)
    {
        string root = Path.GetFullPath(requested);
        string nested = Path.Combine(root, "Library");
        string parentDb = Path.Combine(root, BookLibrary.DatabaseFileName);
        if (File.Exists(Path.Combine(nested, BookLibrary.DatabaseFileName)))
            return new BookLibrary(nested);
        if (File.Exists(parentDb))
        {
            if (Directory.Exists(nested) && !Directory.Exists(Path.Combine(root, "Books")))
            {
                BookLibrary.MigrateLegacyAsync(parentDb, nested, nested).GetAwaiter().GetResult();
                return new BookLibrary(nested);
            }
            return new BookLibrary(root);
        }
        throw new FileNotFoundException("선택한 라이브러리 폴더에 library.db가 없습니다.");
    }
}

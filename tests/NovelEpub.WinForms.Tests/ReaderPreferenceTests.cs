using NovelEpub.Core.Reading;
using NovelEpub.Library;
using System.Runtime.ExceptionServices;
using System.Reflection;

namespace NovelEpub.WinForms.Tests;

[Collection("Reader desktop")]
public sealed class ReaderPreferenceTests
{
    private static void OnDesktop(Action<string> test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var temp = Directory.CreateTempSubdirectory("reader-preferences-");
            try { test(temp.FullName); }
            catch (Exception ex) { error = ex; }
            finally { temp.Delete(true); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(30000));
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReaderReusesPageMapAtSavedLocationAndReflowsForNewFontSize(bool epub)
    {
        OnDesktop(folder =>
        {
            using var library = new BookLibrary(Path.Combine(folder, "shelf"));
            var input = Path.Combine(folder, "산책.txt");
            File.WriteAllLines(input, Enumerable.Range(1, 640).Select(i => $"{i}번째 계단을 올라 잠시 숨을 고르며 주변을 돌아보았다."));
            var id = library.ImportTextAsync(input).GetAwaiter().GetResult().BookId;
            if (epub) library.ConvertAsync(id, new(new())).GetAwaiter().GetResult();
            var book = library.GetBook(id);
            var edition = library.FindReaderCandidate(book, new(new()));
            string format = epub ? "EPUB" : "TXT";
            string hash = edition?.Sha256 ?? book.Source!.Sha256;
            ReadingPlace saved;
            using (var doc = library.OpenReader(book, edition, book.Source!.Locations[0], new(new()), "auto", null))
                saved = doc.Locate(new(510, 2));
            var options = new ReaderOptions { Mode = PageMode.Double, ShowCover = false };
            int Open(bool reuse)
            {
                using var doc = library.OpenReader(book, edition, book.Source.Locations[0], new(new()), saved.Encoding ?? "auto", saved);
                Assert.True(doc.ReusedIndex);
                using var reader = new ReaderForm(new(id, "산책", format, hash, doc, saved, library),
                    Screen.PrimaryScreen!, () => new() { Defaults = options }, _ => { })
                    { Opacity = 0, ShowInTaskbar = false };
                reader.Show();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!reader.PagesReady && watch.Elapsed.TotalSeconds < 5)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }
                Assert.True(reader.PagesReady);
                Assert.Equal(reuse, reader.ReusedPages);
                Assert.Equal(saved.Position, reader.Position);
                Assert.Contains("번째 계단", reader.Controls.OfType<ReaderCanvas>().Single().AccessibilityObject.Value);
                int count = reader.PageCount;
                typeof(ReaderForm).GetMethod("ProcessCmdKey", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(reader, [new Message(), Keys.PageUp]);
                Assert.True(reader.Position.CompareTo(saved.Position) < 0);
                reader.Close();
                Application.DoEvents();
                return count;
            }
            int original = Open(false);
            options = options with { Paper = "#FAFAFA", Effect = TurnEffect.None };
            Assert.Equal(original, Open(true));
            options = options with { Size = 24 };
            Assert.True(Open(false) > original);
        });
    }

    [Fact]
    public void ReopeningUsesLastMonitorAndBoundsEvenAfterClosingInFullscreen()
    {
        OnDesktop(folder =>
        {
            using var library = new BookLibrary(Path.Combine(folder, "shelf"));
            var store = new SettingsStore(folder);
            var file = Path.Combine(folder, "숲.txt");
            File.WriteAllText(file, "작은 새가 나뭇가지에 앉았다.");
            string id = library.ImportTextAsync(file).GetAwaiter().GetResult().BookId;
            string hash = library.GetBook(id).Source!.Sha256;
            ReaderForm Open(Screen screen)
            {
                var settings = store.Load().Settings;
                var reader = new ReaderForm(new(id, "숲", "TXT", hash, ReadingDocument.Open(file, hash), null, library),
                    screen, () => settings.Reader, value => store.Save(settings with { Reader = value }))
                    { Opacity = 0, ShowInTaskbar = false };
                reader.Show();
                Application.DoEvents();
                return reader;
            }
            var target = Screen.AllScreens.Last();
            var area = target.WorkingArea;
            Rectangle bounds;
            using (var first = Open(target))
            {
                first.Bounds = new Rectangle(area.Left + 25, area.Top + 15, Math.Min(1130, area.Width - 50), Math.Min(770, area.Height - 30));
                bounds = first.Bounds;
                typeof(ReaderForm).GetMethod("ProcessCmdKey", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(first, [new Message(), Keys.F11]);
                Assert.True(first.Fullscreen);
                first.Close();
            }
            using (var second = Open(Screen.AllScreens.First()))
            {
                Assert.False(second.Fullscreen);
                Assert.Equal(bounds, second.Bounds);
                second.WindowState = FormWindowState.Maximized;
                Application.DoEvents();
                second.Close();
            }
            using var third = Open(Screen.AllScreens.First());
            Assert.Equal(target.DeviceName, Screen.FromControl(third).DeviceName);
            Assert.Equal(FormWindowState.Maximized, third.WindowState);
            third.WindowState = FormWindowState.Normal;
            Application.DoEvents();
            Assert.Equal(bounds, third.Bounds);
            third.Close();
        });
    }

    private static T Field<T>(Control parent, string name) where T : Control
    {
        static IEnumerable<Control> Descendants(Control root) =>
            root.Controls.Cast<Control>().SelectMany(control => Descendants(control).Prepend(control));
        return Descendants(parent).OfType<T>().Single(control => control.AccessibleName == name);
    }

    [Fact]
    public void TemplatesOverwriteAndRestoreWithTwoIndependentUserSlotsAndCancel()
    {
        OnDesktop(folder =>
        {
            var store = new SettingsStore(folder);
            var initial = new ReaderPreferences { Defaults = new() { Size = 18, Left = 75, Mode = PageMode.Double } };
            ReadingSettingsDialog Open(ReaderPreferences preferences)
            {
                var dialog = new ReadingSettingsDialog(preferences, preferences.Defaults, "test") { Opacity = 0, ShowInTaskbar = false };
                dialog.Show();
                Application.DoEvents();
                dialog.Controls.OfType<TabControl>().Single().SelectedIndex = 1;
                return dialog;
            }
            using (var dialog = Open(initial))
            {
                var tabs = dialog.Controls.OfType<TabControl>().Single();
                var paper = tabs.SelectedTab!;
                Assert.Equal("지면", paper.Text);
                var background = Field<TextBox>(paper, "배경색 코드");
                var ink = Field<TextBox>(paper, "글자색 코드");
                background.Text = "#EEEEDD";
                ink.Text = "#111122";
                Assert.Empty(dialog.Result.Palettes);
                Field<Button>(paper, "기본 템플릿 덮어쓰기").PerformClick();
                Field<Button>(paper, "사용자 1 템플릿").PerformClick();
                Assert.Equal("#EEEEDD", dialog.Value.Paper);
                background.Text = "123456";
                ink.Text = "#EEEEEE";
                Field<Button>(paper, "밤 템플릿").PerformClick();
                Field<Button>(paper, "사용자 2 템플릿").PerformClick();
                background.Text = "#223344";
                ink.Text = "#ABCDEF";
                Field<Button>(paper, "종이 템플릿").PerformClick();
                Assert.Equal("#EEEEDD", dialog.Value.Paper);
                Assert.Equal("#111122", dialog.Value.Ink);
                Field<Button>(paper, "사용자 1 템플릿").PerformClick();
                Assert.Equal("#123456", dialog.Value.Paper);
                tabs.SelectedIndex = 2;
                Assert.Equal("#EEEEEE", Field<TextBox>(tabs.SelectedTab!, "글자색 코드").Text);
                Field<Button>(tabs.SelectedTab!, "사용자 2 템플릿").PerformClick();
                Assert.Equal("#223344", background.Text);
                Assert.Equal("#ABCDEF", ink.Text);
                Assert.Equal(18, dialog.Value.Size);
                Assert.Equal(75, dialog.Value.Left);
                Assert.Equal(PageMode.Double, dialog.Value.Mode);
                dialog.AcceptButton!.PerformClick();
                Assert.Equal(DialogResult.OK, dialog.DialogResult);
                store.Save(new() { Reader = dialog.Result });
            }
            Assert.Empty(initial.Palettes);
            var saved = store.Load().Settings.Reader;
            Assert.Equal(3, saved.Palettes.Count);
            Assert.Equal(PaperTemplate.User2, saved.Defaults.Template);
            Assert.Equal("#223344", saved.Defaults.Paper);
            using var reopened = Open(saved);
            var page = reopened.Controls.OfType<TabControl>().Single().SelectedTab!;
            Field<Button>(page, "사용자 1 템플릿").PerformClick();
            Assert.Equal("#123456", reopened.Value.Paper);
            Field<Button>(page, "선택한 템플릿 초기화").PerformClick();
            Assert.False(reopened.Result.Palettes.ContainsKey(PaperTemplate.User1));
            Assert.Equal("#EEEEDD", reopened.Value.Paper);
            Field<Button>(page, "선택한 템플릿 초기화").PerformClick();
            Assert.Equal(new ReaderOptions().Paper, reopened.Value.Paper);
            reopened.CancelButton!.PerformClick();
            Assert.Equal(DialogResult.Cancel, reopened.DialogResult);
            Assert.Equal(saved, store.Load().Settings.Reader);
            Assert.Equal(3, saved.Palettes.Count);
        });
    }

    [Fact]
    public void ChangingGlobalTemplateDoesNotMixColorsIntoBookOverrides()
    {
        var initial = new ReaderPreferences();
        var book = initial.Defaults with { Paper = "#101112", Ink = "#E0E1E2", Template = PaperTemplate.User1 };
        var local = initial.Changes(book);
        var night = ReaderPalette.Original(PaperTemplate.Night)!.Apply(initial.Defaults, PaperTemplate.Night);
        var updated = initial with { Defaults = night with { Size = 22 } };
        Assert.Equal(book with { Size = 22 }, updated.Resolve(local, "screen"));
        Assert.Equal("{}", initial.Changes(initial.Defaults));
    }

    [Fact]
    public void SavedBoundsScaleAndStayInsideTheCurrentWorkingArea()
    {
        var placement = new WindowPlacement("missing", 50, 60, 800, 550, 96, false);
        var fallback = Screen.AllScreens.First();
        Assert.Equal(fallback, placement.Target(fallback));
        var area = new Rectangle(-1920, 40, 1920, 1040);
        Assert.Equal(new Rectangle(-1845, 130, 1200, 825), placement.Fit(area, new(740,480), 144));
        var invalid = placement with { Top = -3100, Left = 6000, Width = 7800, Height = 2234 };
        Assert.Equal(area, invalid.Fit(area, new(740,480), 96));
    }
}

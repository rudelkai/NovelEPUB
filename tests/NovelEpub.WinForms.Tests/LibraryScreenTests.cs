using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using NovelEpub.Library;

namespace NovelEpub.WinForms.Tests;

public sealed class LibraryScreenTests
{
    [Fact]
    public async Task LegacyCatalogMigratesOnceToDefaultFolderBesideExecutable()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string config = Path.Combine(folder, "AppData");
        string oldRoot = Path.Combine(folder, "Documents", "NovelEPUB Library");
        string appFolder = Path.Combine(folder, "App");
        string newRoot = SettingsStore.DefaultLibraryRoot(Path.Combine(appFolder, "NovelEPUB.exe"));
        Assert.Equal(Path.Combine(appFolder, "NovelEPUB Library"), newRoot);
        try
        {
            Directory.CreateDirectory(config);
            string input = Path.Combine(folder, "이전 원본.txt");
            File.WriteAllText(input, "원본 문장");
            string id, oldDb, oldAsset;
            using (var oldLibrary = new BookLibrary(oldRoot))
            {
                id = (await oldLibrary.ImportTextAsync(input, SourceStorage.ManagedCopy)).BookId;
                oldAsset = oldLibrary.Resolve(oldLibrary.GetBook(id).Source!.Locations.Single());
                oldDb = oldLibrary.DatabasePath;
            }
            string legacyDb = Path.Combine(config, BookLibrary.DatabaseFileName);
            File.Move(oldDb, legacyDb);
            var store = new SettingsStore(config);
            var result = store.OpenLibrary(new(), newRoot, oldRoot);
            using (var library = result.Library)
            {
                Assert.Equal(Path.Combine(newRoot, BookLibrary.DatabaseFileName), library.DatabasePath);
                Assert.True(result.Settings.LegacyLibraryMigrated);
                var copied = library.GetBook(id).Source!.Locations.Single();
                Assert.Equal("원본 문장", File.ReadAllText(library.Resolve(copied)));
            }
            Assert.True(File.Exists(legacyDb));
            Assert.True(File.Exists(oldAsset));
            var next = store.OpenLibrary(store.Load().Settings, Path.Combine(folder, "다른 실행 위치", "NovelEPUB Library"), oldRoot);
            using var empty = next.Library;
            Assert.Equal(0, empty.Search(new(new())).Count);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void LibraryWindowRemembersMonitorAndNormalBoundsOnExit(bool maximize, bool minimize)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var temp = Directory.CreateTempSubdirectory("library-window-");
            try
            {
                var store = new SettingsStore(temp.FullName);
                var initial = new AppSettings
                {
                    Reader = new() { Window = new("reader-only", 10, 24, 910, 635, 96, true) },
                    DeletionMode = BookDeletionMode.RecordsOnly
                };
                store.Save(initial);
                LibraryForm Open()
                {
                    var bookLibrary = new BookLibrary(Path.Combine(temp.FullName, "Library"));
                    var form = new LibraryForm(bookLibrary, store, store.Load().Settings)
                        { Opacity = 0, ShowInTaskbar = false };
                    form.Show();
                    var filters = FindControls<ListBox>(form).Single(f => f.AccessibleName == "라이브러리 필터");
                    var add = FindControls<Button>(form).Single(b => b.Text == "도서 추가");
                    var elapsed = System.Diagnostics.Stopwatch.StartNew();
                    do
                    {
                        Application.DoEvents();
                        if (elapsed.Elapsed.TotalSeconds > 5) throw new TimeoutException("Library startup");
                        Thread.Sleep(5);
                    } while (filters.Items.Count == 0 || !add.Enabled);
                    return form;
                }

                var target = Screen.AllScreens.FirstOrDefault(s => !s.Primary) ?? Screen.PrimaryScreen!;
                var area = target.WorkingArea;
                Rectangle normal;
                using (var first = Open())
                {
                    Assert.Equal(FormStartPosition.CenterScreen, first.StartPosition);
                    first.Bounds = new Rectangle(area.Left + 31, area.Top + 27,
                        Math.Min(1325, area.Width - 65), Math.Min(847, area.Height - 60));
                    Application.DoEvents();
                    normal = first.Bounds;
                    FormClosingEventHandler cancel = (_, e) => e.Cancel = true;
                    first.FormClosing += cancel;
                    first.Close();
                    Assert.Null(store.Load().Settings.LibraryWindow);
                    first.FormClosing -= cancel;
                    if (maximize) first.WindowState = FormWindowState.Maximized;
                    Application.DoEvents();
                    if (minimize) first.WindowState = FormWindowState.Minimized;
                    Application.DoEvents();
                    first.Close();
                    Assert.True(first.IsDisposed);
                }
                var saved = store.Load().Settings;
                Assert.Equal(initial, saved with { LibraryWindow = null });
                Assert.Equal(maximize, saved.LibraryWindow!.Maximized);
                Assert.Equal(target.DeviceName, saved.LibraryWindow.Display);
                using var second = Open();
                Assert.Equal(target.DeviceName, Screen.FromControl(second).DeviceName);
                Assert.Equal(maximize ? FormWindowState.Maximized : FormWindowState.Normal, second.WindowState);
                second.WindowState = FormWindowState.Normal;
                Application.DoEvents();
                Assert.Equal(normal, second.Bounds);
                second.Close();
            }
            catch (Exception ex) { failure = ex; }
            finally { temp.Delete(true); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void LibraryMainScreenAndReusedSettingsConstructOnSta()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var store = new SettingsStore(folder);
                var settings = new AppSettings { SourceStorageMode = SourceStorage.ManagedCopy };
                store.Save(settings);
                var library = new BookLibrary(Path.Combine(folder, "Books"));
                using var main = new LibraryForm(library, store, store.Load().Settings);
                using var options = new LibraryOptionsDialog(settings);
                using var independent = new MainForm(store);
                Assert.Contains("Library", main.Text);
                string version = typeof(LibraryForm).Assembly.GetName().Version!.ToString(3);
                Assert.Contains("v" + version, main.Text);
                Assert.Contains("v" + version, independent.Text);
                var grid = Assert.Single(FindControls<DataGridView>(main));
                Assert.Equal(DataGridViewTriState.False, grid.ColumnHeadersDefaultCellStyle.WrapMode);
                Assert.Equal("제목 ▲", grid.Columns[0].HeaderText);
                Assert.Equal(SortOrder.None, grid.Columns[0].HeaderCell.SortGlyphDirection);
                Assert.Equal("시리즈·권수", grid.Columns[2].HeaderText);
                var originalFont = grid.Font;
                using (var largeFont = new Font(originalFont.FontFamily, originalFont.SizeInPoints * 1.5f))
                {
                    grid.Font = largeFont;
                    Assert.All(grid.Columns.Cast<DataGridViewColumn>(), column =>
                    {
                        int preferred = column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, fixedHeight: false);
                        Assert.True(column.MinimumWidth >= preferred, $"{column.HeaderText}: {column.MinimumWidth} < {preferred}");
                    });
                    grid.Font = originalFont;
                }
                Assert.Single(FindControls<ListBox>(main), control => control.AccessibleName == "라이브러리 필터");
                Assert.Empty(FindControls<TreeView>(main));
                Assert.DoesNotContain(FindControls<Button>(main), button => button.Text is "이전" or "다음");
                var path = Assert.Single(FindControls<Label>(main), label => label.AccessibleName == "라이브러리 경로");
                Assert.Equal(library.Root, path.Text);
                Assert.Equal(ContentAlignment.MiddleCenter, path.TextAlign);
                var optionsMenu = FindControls<Button>(main).Single(button => button.Text == "설정 ▾").ContextMenuStrip!;
                Assert.Contains(optionsMenu.Items.Cast<ToolStripItem>(), item => item.Text == "라이브러리 폴더 변경…");
                Assert.Contains(optionsMenu.Items.Cast<ToolStripItem>(), item => item.Text == "도서 삭제 방식…");
                foreach (var mode in Enum.GetValues<BookDeletionMode>())
                {
                    store.Save(settings with { DeletionMode = mode });
                    Assert.Equal(mode, store.Load().Settings.DeletionMode);
                }
                Assert.DoesNotContain(optionsMenu.Items.Cast<ToolStripItem>(), item => item.Text == "라이브러리 경로");
                Assert.Single(FindControls<OptionPanel>(options));
                Assert.Single(FindControls<OptionPanel>(independent));
                Assert.Equal(SourceStorage.ManagedCopy, store.Load().Settings.SourceStorageMode);
                File.WriteAllText(store.FilePath, """
                    {"schemaVersion":1,"settings":{"conversion":{"encodingName":"utf-8","style":3,
                        "customCss":"body {line-height: 1.5;}"},"outputDirectory":"C:\\기존 저장 위치","parallelism":2}}
                    """);
                var legacy = store.Load();
                Assert.Null(legacy.Notice);
                Assert.Equal("utf-8", legacy.Settings.Conversion.EncodingName);
                Assert.Equal("body {line-height: 1.5;}", legacy.Settings.Conversion.CustomCss);
                Assert.Equal(SourceStorage.Reference, legacy.Settings.SourceStorageMode);
                Assert.Equal(BookDeletionMode.Ask, legacy.Settings.DeletionMode);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        try
        {
            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(-1920, 0, -90, 32, -221, 88)]
    [InlineData(0, 0, 1830, 32, 1699, 88)]
    [InlineData(1920, -240, 1970, -200, 1970, -144)]
    [InlineData(0, 40, 1800, 996, 1669, 804)]
    public void ButtonMenuUsesTheAnchorsWorkingArea(int left, int top, int x, int y, int expectedX, int expectedY)
    {
        var area = new Rectangle(left, top, 1920, 1040);
        var anchor = new Rectangle(x, y, 75, 56);
        var size = new Size(206, 192);
        var location = Ui.MenuLocation(anchor, size, area);
        Assert.Equal(new Point(expectedX, expectedY), location);
        Assert.True(area.Contains(new Rectangle(location, size)));
    }

    [Fact]
    public async Task ToolbarAndBookMenusStayOnTheirMonitorAndReopenAfterSettingsActions()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new SettingsStore(folder);
        string root = Path.Combine(folder, "Books");
        try
        {
            Directory.CreateDirectory(folder);
            string input = Path.Combine(folder, "테스트.txt");
            File.WriteAllText(input, "본문");
            using (var prepare = new BookLibrary(root))
                await prepare.ImportTextAsync(input);

            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new LibraryForm(new(root), store, new());
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    var left = Screen.AllScreens.MinBy(screen => screen.Bounds.Left)!;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = left.WorkingArea.Location;
                    form.Shown += (_, _) => form.WindowState = FormWindowState.Maximized;
                    var buttons = FindControls<Button>(form).Where(button =>
                        button.Text is "설정 ▾" or "변환 ▾" or "도서 관리 ▾").ToArray();
                    Assert.Equal(3, buttons.Length);
                    var settings = buttons.Single(button => button.Text == "설정 ▾");
                    var limit = System.Diagnostics.Stopwatch.StartNew();
                    bool ran = false;
                    using var timer = new System.Windows.Forms.Timer { Interval = 100 };
                    timer.Tick += (_, _) =>
                    {
                        try
                        {
                            if (!ran && buttons.All(button => button.Enabled))
                            {
                                Assert.Equal(FormWindowState.Maximized, form.WindowState);
                                Assert.Equal(left.DeviceName, Screen.FromControl(settings).DeviceName);
                                var grid = FindControls<DataGridView>(form).Single();
                                VerifyBookMenu(grid, 35);
                                VerifyBookMenu(grid, 320);
                                VerifyBookMenu(grid, grid.ClientSize.Width - 40);
                                foreach (var button in buttons)
                                {
                                    var menu = Assert.IsType<ContextMenuStrip>(button.ContextMenuStrip);
                                    button.PerformClick();
                                    Assert.True(menu.Visible);
                                    Assert.True(left.WorkingArea.Contains(menu.Bounds),
                                        $"{button.Text} {button.RectangleToScreen(button.ClientRectangle)} → {menu.Bounds}, screen {left.WorkingArea}");
                                    if (button == settings)
                                    {
                                        var bounds = button.RectangleToScreen(button.ClientRectangle);
                                        Assert.Equal(bounds.Right, menu.Right);
                                        Assert.Equal(bounds.Bottom, menu.Top);
                                    }
                                    menu.Close(ToolStripDropDownCloseReason.ItemClicked);
                                    Assert.False(menu.IsDisposed);
                                    button.PerformClick();
                                    Assert.True(menu.Visible);
                                    Assert.Same(button, menu.SourceControl);
                                    Assert.True(left.WorkingArea.Contains(menu.Bounds));
                                    menu.Close(ToolStripDropDownCloseReason.Keyboard);
                                }
                                settings.PerformClick();
                                var settingsMenu = settings.ContextMenuStrip!;
                                settingsMenu.Items.Cast<ToolStripItem>().Single(item => item.Text == "전체 무결성 검사")
                                    .PerformClick();
                                if (settingsMenu.Visible)
                                    settingsMenu.Close(ToolStripDropDownCloseReason.ItemClicked);
                                ran = true;
                            }
                            else if (ran && settings.Enabled && FindControls<Label>(form).Any(label => label.Text == "무결성 검사 완료"))
                            {
                                var right = Screen.AllScreens.MaxBy(screen => screen.Bounds.Left)!;
                                if (right.DeviceName != left.DeviceName)
                                {
                                    form.WindowState = FormWindowState.Normal;
                                    form.Location = right.WorkingArea.Location;
                                    form.WindowState = FormWindowState.Maximized;
                                }
                                settings.PerformClick();
                                Assert.True(settings.ContextMenuStrip!.Visible);
                                Assert.Equal(right.DeviceName, Screen.FromControl(settings).DeviceName);
                                Assert.True(right.WorkingArea.Contains(settings.ContextMenuStrip.Bounds));
                                settings.ContextMenuStrip.Close();
                                VerifyBookMenu(FindControls<DataGridView>(form).Single(), 35);
                                timer.Stop();
                                form.Close();
                            }
                            else if (limit.Elapsed > TimeSpan.FromSeconds(8))
                                throw new TimeoutException("The settings menu did not finish the selected action.");
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                            timer.Stop();
                            form.Close();
                        }
                    };
                    timer.Start();
                    Application.Run(form);
                }
                catch (Exception ex) { failure = ex; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(12)));
            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task SidebarUsesFlatFiltersAndDebouncedSearchUsesKoreanMetadata()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new SettingsStore(folder);
        string root = Path.Combine(folder, "Books");
        try
        {
            string first = Path.Combine(folder, "달빛.txt"), second = Path.Combine(folder, "햇살.txt");
            Directory.CreateDirectory(folder);
            File.WriteAllText(first, "첫 본문");
            File.WriteAllText(second, "두 번째 본문");
            using (var prepare = new BookLibrary(root))
            {
                await prepare.ImportTextAsync(first);
                var tagged = await prepare.ImportTextAsync(second);
                prepare.Edit(tagged.BookId, new("햇살", "작가", Series: "연작", Volume: 2), "", ["판타지"]);
                using var db = new SqliteConnection($"Data Source={prepare.DatabasePath};Pooling=False");
                db.Open();
                using var seed = db.CreateCommand();
                seed.CommandText = """
                    WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<501)
                    INSERT INTO books(id,title,author,series,language,file_stem,created_utc,updated_utc,archived)
                    SELECT printf('%032x',i),'보관 '||printf('%03d',i),'','','ko','',
                      '2026-12-08T00:00:00Z','2026-12-08T00:00:00Z',1 FROM n;
                    """;
                seed.ExecuteNonQuery();
            }
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new LibraryForm(new(root), store, new());
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    var grid = FindControls<DataGridView>(form).Single();
                    var menu = FindControls<ListBox>(form).Single(control => control.AccessibleName == "라이브러리 필터");
                    var search = FindControls<TextBox>(form).Single(control => control.AccessibleName == "도서 검색");
                    var limit = System.Diagnostics.Stopwatch.StartNew();
                    int step = 0;
                    using var timer = new System.Windows.Forms.Timer { Interval = 100 };
                    timer.Tick += (_, _) =>
                    {
                        if (step == 0 && grid.Rows.Count == 2)
                        {
                            string[] labels = menu.Items.Cast<object>().Select(item => item.ToString()!).ToArray();
                            if (!labels.SequenceEqual([
                                "전체 도서  2", "변환 완료  0", "미변환  2", "재변환 필요  0", "오류  0",
                                "EPUB 누락·손상  0", "원본 누락  0", "연결 확인 필요  0", "EPUB 전용  0",
                                "보관함  501", "태그 · 판타지", "저자 · 작가", "시리즈 · 연작"
                            ]) || menu.SelectedIndex != 0)
                            {
                                failure = new InvalidOperationException("The sidebar did not show the flat filter list.");
                                timer.Stop();
                                form.Close();
                                return;
                            }
                            menu.SelectedIndex = 1;
                            step = 1;
                        }
                        else if (step == 1 && grid.Rows.Count == 0)
                        {
                            menu.SelectedIndex = 10;
                            step = 2;
                        }
                        else if (step == 2 && grid.Rows.Count == 1 && Equals(grid.Rows[0].Cells[0].Value, "햇살"))
                        {
                            if (!Equals(grid.Rows[0].Cells[2].Value, "연작 · 2권"))
                            {
                                failure = new InvalidOperationException("The series and volume were not formatted as one line.");
                                timer.Stop();
                                form.Close();
                                return;
                            }
                            menu.SelectedIndex = 0;
                            step = 3;
                        }
                        else if (step == 3 && grid.Rows.Count == 2)
                        {
                            menu.SelectedIndex = 9;
                            step = 4;
                        }
                        else if (step == 4 && grid.Rows.Count == 501)
                        {
                            grid.FirstDisplayedScrollingRowIndex = 499;
                            grid.CurrentCell = grid[0, 500];
                            if (!Equals(grid.CurrentCell.Value, "보관 501"))
                            {
                                failure = new InvalidOperationException("The last book could not be reached by scrolling.");
                                timer.Stop();
                                form.Close();
                                return;
                            }
                            menu.SelectedIndex = 0;
                            step = 5;
                        }
                        else if (step == 5 && grid.Rows.Count == 2)
                        {
                            search.Text = "달빛";
                            step = 6;
                        }
                        else if (step == 6 && grid.Rows.Count == 1)
                        {
                            if (!Equals(grid.Rows[0].Cells[0].Value, "달빛"))
                                failure = new InvalidOperationException("Wrong book was shown after searching.");
                            timer.Stop();
                            form.Close();
                        }
                        else if (limit.Elapsed > TimeSpan.FromSeconds(8))
                        {
                            failure = new TimeoutException("The library list did not display the expected results.");
                            timer.Stop();
                            form.Close();
                        }
                    };
                    timer.Start();
                    Application.Run(form);
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(12)));
            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task ContextMenuKeepsMultipleRowsAndF2RenamesTheRightClickedBook()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string root = Path.Combine(folder, "Library");
        try
        {
            string id;
            using (var prepare = new BookLibrary(root))
            {
                async Task<string> Add(string title)
                {
                    string path = Path.Combine(folder, title + ".txt");
                    File.WriteAllText(path, title + "의 본문");
                    return (await prepare.ImportTextAsync(path, SourceStorage.ManagedCopy)).BookId;
                }
                await Add("가을 새벽");
                id = await Add("달빛 정원");
                await Add("여름비");
                prepare.Edit(id, new("달빛 정원", "홍길동", Series: "정원", Volume: 2), "소개", ["판타지"]);
            }
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new LibraryForm(new(root), new SettingsStore(folder), new());
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    var grid = FindControls<DataGridView>(form).Single();
                    Button ActionButton(string caption) => FindControls<Button>(form).Single(b => b.Text == caption);
                    var menu = grid.ContextMenuStrip!;
                    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic;
                    void RightClick(int row)
                    {
                        var rect = grid.GetCellDisplayRectangle(0, row, false);
                        var mouse = new MouseEventArgs(MouseButtons.Right, 1, rect.X + 4, rect.Y + 4, 0);
                        typeof(DataGridView).GetMethod("OnMouseDown", flags)!.Invoke(grid, [mouse]);
                        menu.Show(grid, mouse.Location);
                        Assert.True(menu.Visible);
                    }
                    bool Shortcut(Keys keys) => (bool)typeof(LibraryForm).GetMethod("ProcessCmdKey", flags)!
                        .Invoke(form, [new Message(), keys])!;
                    var limit = System.Diagnostics.Stopwatch.StartNew();
                    int step = 0;
                    using var timer = new System.Windows.Forms.Timer { Interval = 100 };
                    timer.Tick += (_, _) =>
                    {
                        try
                        {
                            if (limit.Elapsed > TimeSpan.FromSeconds(10))
                                throw new TimeoutException($"Library command timed out at step {step}.");
                            if (step == 0 && grid.RowCount == 3 && ActionButton("선택 변환").Enabled)
                            {
                                var size = form.Size;
                                form.Size = form.MinimumSize;
                                foreach (var button in new[] { "설정 ▾", "초기화", "도서 관리 ▾" }.Select(ActionButton))
                                    Assert.True(form.RectangleToScreen(form.ClientRectangle)
                                        .Contains(button.RectangleToScreen(button.ClientRectangle)), button.Text);
                                Assert.True(grid.Height >= grid.ColumnHeadersHeight + 3 * grid.RowTemplate.Height);
                                form.Size = size;
                                grid.Rows[2].Selected = true;
                                RightClick(2);
                                Assert.Equal(2, grid.SelectedRows.Count);
                                var items = menu.Items.OfType<ToolStripMenuItem>().ToDictionary(item => item.Text!);
                                Assert.False(items["이름 변경…"].Enabled);
                                Assert.True(items["삭제…"].Enabled);
                                Assert.True(items["보관함으로 이동…"].Enabled);
                                Assert.Equal("Delete", items["삭제…"].ShortcutKeyDisplayString);
                                menu.Close();
                                RightClick(1);
                                Assert.Single(grid.SelectedRows.Cast<DataGridViewRow>());
                                Assert.Equal("달빛 정원", grid.CurrentCell!.Value);
                                Assert.True(items["이름 변경…"].Enabled);
                                menu.Close();
                                grid.Focus();
                                step = 1;
                                Assert.True(Shortcut(Keys.F2));
                            }
                            else if (step == 1 && Application.OpenForms.Cast<Form>().FirstOrDefault(f =>
                                f.Text == "도서 이름 변경") is { } rename)
                            {
                                var name = FindControls<TextBox>(rename).Single();
                                Assert.Equal("달빛 정원", name.Text);
                                name.Text = "겨울 정원";
                                step = 2;
                                rename.AcceptButton!.PerformClick();
                            }
                            else if (step == 2 && ActionButton("선택 변환").Enabled)
                            {
                                Assert.Equal("겨울 정원", grid.CurrentCell!.Value);
                                step = 3;
                                ActionButton("선택 변환").PerformClick();
                            }
                            else if (step == 3 && ActionButton("선택 변환").Enabled)
                            {
                                Assert.Equal("완료", grid.CurrentRow!.Cells[4].Value);
                                grid.Focus();
                                step = 4;
                                Assert.True(Shortcut(Keys.Delete));
                            }
                            else if (step == 4 && Application.OpenForms.OfType<LibraryDeleteDialog>().SingleOrDefault() is { } deletion)
                            {
                                var buttons = FindControls<Button>(deletion).ToDictionary(b => b.Text);
                                Assert.True(buttons["기록만 삭제"].Enabled);
                                Assert.True(buttons["기록과 관리 파일 삭제"].Enabled);
                                Assert.True(buttons["취소"].Focused);
                                step = 5;
                                deletion.CancelButton!.PerformClick();
                            }
                            else if (step == 5)
                            {
                                Assert.Equal(3, grid.RowCount);
                                Assert.Equal("겨울 정원", grid.CurrentCell!.Value);
                                step = 6;
                                ActionButton("설정 ▾").ContextMenuStrip!.Items.OfType<ToolStripMenuItem>()
                                    .Single(item => item.Text == "도서 삭제 방식…").PerformClick();
                            }
                            else if (step == 6 && Application.OpenForms.OfType<LibraryChoiceDialog<BookDeletionMode>>()
                                .SingleOrDefault() is { } modeDialog)
                            {
                                Assert.Equal(BookDeletionMode.Ask, modeDialog.Value);
                                var choices = FindControls<ListBox>(modeDialog).Single();
                                Assert.Equal(3, choices.Items.Count);
                                choices.SelectedIndex = 1;
                                step = 7;
                                modeDialog.AcceptButton!.PerformClick();
                            }
                            else if (step == 7 && ActionButton("삭제").Enabled)
                            {
                                Assert.Equal(BookDeletionMode.RecordsOnly, new SettingsStore(folder).Load().Settings.DeletionMode);
                                grid.CurrentCell = grid[0, 0];
                                Assert.Equal("가을 새벽", grid.CurrentCell.Value);
                                step = 8;
                                ActionButton("삭제").PerformClick();
                            }
                            else if (step == 8 && Application.OpenForms.OfType<LibraryDeleteDialog>().SingleOrDefault() is { } confirm)
                            {
                                var delete = Assert.Single(FindControls<Button>(confirm), b => b.Text != "취소");
                                Assert.Equal("기록만 삭제", delete.Text);
                                step = 9;
                                delete.PerformClick();
                            }
                            else if (step == 9 && grid.RowCount == 2 && ActionButton("삭제").Enabled)
                            {
                                Assert.True(File.Exists(Path.Combine(root, "Books", "가을 새벽", "가을 새벽.txt")));
                                timer.Stop();
                                form.Close();
                            }
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                            timer.Stop();
                            foreach (var modal in Application.OpenForms.Cast<Form>().Where(f => f != form).ToArray())
                                modal.Close();
                            form.Close();
                        }
                    };
                    timer.Start();
                    Application.Run(form);
                }
                catch (Exception ex) { failure = ex; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(14)));
            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();
            using var check = new BookLibrary(root);
            var book = check.GetBook(id);
            Assert.Empty(check.Search(new(new()), filter: BookFilter.Archived).Rows);
            Assert.Equal("겨울 정원", book.Metadata.Title);
            Assert.Equal("판타지", book.Tags.Single());
            Assert.Equal("소개", book.Description);
            Assert.Equal(Path.Combine("Books", "겨울 정원", "겨울 정원.epub"), book.Editions.Single().Path);
            Assert.True(File.Exists(Path.Combine(folder, "달빛 정원.txt")));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task CoverViewLoadsOnStartupAndKeepsSelectionAndActionsInSync()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string root = Path.Combine(folder, "서재");
        try
        {
            var store = new SettingsStore(folder);
            using (var prepare = new BookLibrary(root))
            {
                string cover = Path.Combine(folder, "표지.png");
                File.WriteAllBytes(cover, Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAQAAAAGCAYAAADkOT91AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAASSURBVBhXY7CJD/iPjBloIQAADQUt8SgVSAAAAAAASUVORK5CYII="));
                for (int i = 1; i <= 24; i++)
                {
                    string name = $"달빛 정원 {i:00}권";
                    string file = Path.Combine(folder, name + ".txt");
                    File.WriteAllText(file, name);
                    string id = (await prepare.ImportTextAsync(file)).BookId;
                    if (i == 2)
                    {
                        await prepare.SetCoverAsync(id, new(cover));
                        Assert.Equal("succeeded", (await prepare.ConvertAsync(id, new(new()))).State);
                    }
                }
            }
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new LibraryForm(new(root), store, new() { CoverView = true })
                        { ShowInTaskbar = false, Opacity = 0 };
                    var grid = FindControls<DataGridView>(form).Single();
                    var shelf = FindControls<ScrollableControl>(form).Single(c => c.AccessibleName == "도서 표지 목록");
                    var buttons = FindControls<Button>(form).ToArray();
                    var list = buttons.Single(b => b.AccessibleName == "목록 보기");
                    var covers = buttons.Single(b => b.AccessibleName == "표지 보기");
                    var edit = buttons.Single(b => b.Text == "표지 설정");
                    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic;
                    void Press(Keys key) => shelf.GetType().GetMethod("OnKeyDown", flags)!.Invoke(shelf, [new KeyEventArgs(key)]);
                    int step = 0;
                    var limit = System.Diagnostics.Stopwatch.StartNew();
                    using var timer = new System.Windows.Forms.Timer { Interval = 150 };
                    timer.Tick += (_, _) =>
                    {
                        try
                        {
                            if (limit.Elapsed > TimeSpan.FromSeconds(12))
                                throw new TimeoutException($"Cover view step {step}");
                            if (step == 0 && grid.RowCount == 24 && edit.Enabled)
                            {
                                Assert.True(shelf.Visible);
                                Assert.False(grid.Visible);
                                Assert.True(shelf.AutoScrollMinSize.Height > shelf.Height);
                                Assert.Same(grid.ContextMenuStrip, shelf.ContextMenuStrip);
                                Press(Keys.Right);
                                Assert.Equal("달빛 정원 02권", grid.CurrentCell!.Value);
                                step = 1;
                            }
                            else if (step == 1 && edit.Enabled)
                            {
                                var reset = buttons.Single(b => b.Text == "초기화");
                                Assert.True(reset.Right <= list.Left && list.Right <= covers.Left);
                                Assert.True(covers.Right <= covers.Parent!.ClientSize.Width);
                                Assert.True(shelf.Focused || shelf.CanFocus);
                                var menu = shelf.ContextMenuStrip!;
                                menu.Show(shelf, Point.Empty);
                                var items = menu.Items.OfType<ToolStripMenuItem>().ToDictionary(item => item.Text!);
                                Assert.True(items["표지 설정…"].Enabled);
                                Assert.True(items["EPUB → TXT 변환…"].Enabled);
                                menu.Close();
                                step = 2;
                                edit.PerformClick();
                            }
                            else if (step == 2 && Application.OpenForms.OfType<LibraryCoverDialog>().SingleOrDefault() is { } dialog)
                            {
                                Assert.NotNull(FindControls<PictureBox>(dialog).Single().Image);
                                Assert.Contains(FindControls<Button>(dialog), b => b.Text == "해제" && b.Enabled);
                                step = 3;
                                dialog.CancelButton!.PerformClick();
                            }
                            else if (step == 3 && edit.Enabled)
                            {
                                Press(Keys.Shift | Keys.Right);
                                Assert.Equal(2, grid.SelectedRows.Count);
                                Assert.False(edit.Enabled);
                                list.PerformClick();
                                Assert.True(grid.Visible);
                                Assert.False(store.Load().Settings.CoverView);
                                Assert.Equal(2, grid.SelectedRows.Count);
                                covers.PerformClick();
                                Assert.True(store.Load().Settings.CoverView);
                                Press(Keys.End);
                                Assert.Equal("달빛 정원 24권", grid.CurrentCell!.Value);
                                Assert.True(shelf.AutoScrollPosition.Y < 0);
                                form.WindowState = FormWindowState.Normal;
                                form.Location = Screen.AllScreens.MinBy(screen => screen.Bounds.Left)!.WorkingArea.Location;
                                form.WindowState = FormWindowState.Maximized;
                                Press(Keys.Home);
                                VerifyBookMenu(shelf, 43);
                                VerifyBookMenu(shelf, 320);
                                timer.Stop();
                                form.Close();
                            }
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                            timer.Stop();
                            foreach (var dialog in Application.OpenForms.OfType<LibraryCoverDialog>().ToArray())
                                dialog.Close();
                            form.Close();
                        }
                    };
                    timer.Start();
                    Application.Run(form);
                }
                catch (Exception ex) { failure = ex; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    private static void VerifyBookMenu(Control view, int inset)
    {
        var menu = view.ContextMenuStrip!;
        var point = new Point(view.ClientSize.Width - inset, view is DataGridView grid ? grid.ColumnHeadersHeight + 10 : 40);
        var screenPoint = view.PointToScreen(point);
        var area = Screen.FromPoint(screenPoint).WorkingArea;
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var mouse = new MouseEventArgs(MouseButtons.Right, 1, point.X, point.Y, 0);
        view.GetType().GetMethod("OnMouseDown", flags)!.Invoke(view, [mouse]);
        const int WM_CONTEXTMENU = 0x007B;
        var msg = Message.Create(view.Handle, WM_CONTEXTMENU, view.Handle, (screenPoint.Y << 16) | (screenPoint.X & 0xffff));
        view.GetType().GetMethod("WndProc", flags)!.Invoke(view, [msg]);
        Assert.True(menu.Visible);
        Assert.Same(view, menu.SourceControl);
        Assert.True(area.Contains(menu.Bounds), $"Click {screenPoint}, menu {menu.Bounds}, area {area}");
        Assert.True(menu.Left == screenPoint.X || menu.Right == screenPoint.X);
        Assert.True(menu.Top == screenPoint.Y || menu.Bottom == screenPoint.Y);
        var files = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "파일 연결 및 관리");
        files.ShowDropDown();
        Assert.True(files.DropDown.Visible);
        Assert.True(area.Contains(files.DropDown.Bounds), $"Parent {menu.Bounds}, submenu {files.DropDown.Bounds}, area {area}");
        if (menu.Right + files.DropDown.Width <= area.Right)
            Assert.True(files.DropDown.Left >= menu.Right - 2);
        else if (menu.Left - files.DropDown.Width >= area.Left)
            Assert.True(files.DropDown.Right <= menu.Left + 2);
        files.HideDropDown();
        menu.Close();
    }

    private static IEnumerable<T> FindControls<T>(Control parent) where T : Control =>
        parent.Controls.Cast<Control>().SelectMany(control => control is T value
            ? new[] { value }.Concat(FindControls<T>(control)) : FindControls<T>(control));
}

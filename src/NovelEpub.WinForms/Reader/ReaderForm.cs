using NovelEpub.Core.Reading;
using NovelEpub.Library;

namespace NovelEpub.WinForms;

internal sealed record ReadingSession(string Id, string Title, string Format, string Hash, ReadingDocument Book,
    ReadingPlace? Saved, BookLibrary Library, byte[]? Cover = null, Action? OpenExternal = null);

internal sealed partial class ReaderForm : Form
{
    private readonly ReaderCanvas canvas = new() { BackColor = Ui.Paper };
    private readonly Panel top = new() { Dock = DockStyle.Top, Height = 56, BackColor = Ui.Accent };
    private readonly Panel bottom = new() { Dock = DockStyle.Bottom, Height = 46, BackColor = Ui.Canvas };
    private readonly Button single = Ui.Button("한 쪽"), two = Ui.Button("두 쪽"), auto = Ui.Button("자동");
    private readonly Button full = Ui.Button("전체화면"), style = Ui.Button("Aa 읽기 설정"), contents = Ui.Button("목차");
    private readonly Button prior = Ui.Button("‹ 이전"), next = Ui.Button("다음 ›");
    private readonly ComboBox effects = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 94, AccessibleName = "넘김 효과", Margin = new(6, 4, 9, 0) };
    private readonly Label counter = Ui.Label("쪽 계산 중"), chapter = Ui.Label("");
    private readonly TrackBar slider = new() { TickStyle = TickStyle.None, AutoSize = false, Height = 26, Minimum = 0, Dock = DockStyle.Fill };
    private readonly ListBox chapters = new() { Visible = false, IntegralHeight = false, AccessibleName = "목차", BorderStyle = BorderStyle.FixedSingle };
    private readonly Label notice = new() { Visible = false, AutoSize = true, BackColor = Ui.Accent, ForeColor = Ui.OnAccent, Padding = new Padding(12, 7, 12, 7) };
    private readonly System.Windows.Forms.Timer hide = new() { Interval = 2000 }, save = new() { Interval = 1000 },
        resize = new() { Interval = 140 }, fade = new() { Interval = 3200 };
    private readonly ContextMenuStrip actions = new();
    private readonly Stack<(TextPoint Anchor, bool Cover)> history = [];
    private bool HasCover => session.Cover != null || Book.HasCover;
    private readonly Func<ReaderPreferences> preferences;
    private readonly Action<ReaderPreferences> savePreferences;
    private CancellationTokenSource? work;
    private readonly CancellationTokenSource lifetime = new();
    private bool validating, failed;
    internal bool SourceChanged { get; private set; }
    internal bool ReusedPages { get; private set; }
    private TextEngine? engine;
    private PageGeometry geometry = null!;
    private ReaderOptions options;
    private readonly ReadingSession session;
    private ReadingDocument Book => session.Book;
    private string? overrides;
    private string monitor;
    private TextPoint anchor;
    private bool cover, fullscreen, tools = true, finished, ready;
    private WindowPlacement? beforeFullscreen;
    private bool maximized;
    private int page;
    private readonly System.Windows.Forms.Timer repeat = new() { Interval = 60 };
    private int pending;
    private bool provisional;
    private TextPoint? forwardWhileIndexing;
    private readonly Stack<TextPoint> provisionalHistory = [];
    private int limit;
    private List<TextPoint> pages = [];
    private bool Rtl => options.Direction == BookDirection.Right || options.Direction == BookDirection.Auto && Book.RightToLeft;
    private int Step => options.OneAtTime ? 1 : geometry.Count;
    internal string BookId => session.Id;
    internal string Hash => session.Hash;
    internal TextPoint Position => anchor;
    internal bool Fullscreen => fullscreen;
    internal int PageCount => pages.Count;
    internal bool PagesReady => finished;

    internal ReaderForm(ReadingSession session, Screen screen, Func<ReaderPreferences> preferences, Action<ReaderPreferences> persist,
        WindowPlacement? previousWindow = null)
    {
        this.session = session;
        this.preferences = preferences;
        savePreferences = persist;
        overrides = session.Library.ReaderSettings(session.Id);
        var placement = previousWindow ?? preferences().Window;
        if (placement is { Width: > 0, Height: > 0 }) screen = placement.Target(screen);
        else placement = null;
        monitor = screen.DeviceName;
        options = preferences().Resolve(overrides, monitor);
        Text = $"{session.Title} · {session.Format} — {Ui.AppTitle}";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        HandleCreated += (_, _) => WindowCaption.Apply(Handle);
        canvas.CustomCover = session.Cover;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.Manual;
        var area = screen.WorkingArea;
        MinimumSize = new Size(Math.Min(740, area.Width), Math.Min(480, area.Height));
        Size = new Size(Math.Min(1260, area.Width), Math.Min(870, area.Height));
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
        // Create the handle on the correct monitor before using its DPI to restore saved bounds.
        if (placement != null) Load += (_, _) => placement.Restore(this, screen);
        Resize += (_, _) =>
        {
            if (!fullscreen && WindowState != FormWindowState.Minimized)
                maximized = WindowState == FormWindowState.Maximized;
        };
        KeyPreview = true;
        cover = options.ShowCover && HasCover && (session.Saved?.Cover ?? true);
        anchor = session.Saved == null ? default : Book.Restore(session.Saved);
        var back = Ui.Button("‹ 라이브러리");
        var small = Ui.Button("가−"); var large = Ui.Button("가＋");
        small.MinimumSize = large.MinimumSize = new(38, 30);
        foreach (var item in new[] { auto, single, two, small, large })
            item.Size = item.MinimumSize;
        small.AccessibleName = "글자 작게";
        large.AccessibleName = "글자 크게";
        var caption = new Label
        {
            Text = session.Title,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Dock = DockStyle.Fill,
            ForeColor = Ui.OnAccent,
            Font = Ui.Strong
        };
        var bar = Bar(Ui.Buttons(back, contents), caption, Ui.Buttons(auto, single, two, small, large, style, full));
        top.Controls.Add(bar);
        slider.AccessibleName = "쪽 이동";
        chapter.MaximumSize = new Size(210, 26); chapter.AutoEllipsis = true;
        effects.Items.AddRange(["밀기", "덮기", "페이드", "책장 넘김", "없음"]);
        effects.SelectionChangeCommitted += (_, _) => Change(options with { Effect = (TurnEffect)effects.SelectedIndex });
        repeat.Tick += (_, _) => FlushTurns();
        bottom.Controls.Add(Bar(Ui.Buttons(prior, chapter), slider, Ui.Buttons(counter, effects, next)));
        Controls.AddRange([canvas, top, bottom, chapters, notice]);
        canvas.SendToBack(); chapters.BringToFront(); notice.BringToFront();
        SetupActions();
        chapters.Items.AddRange(Book.Chapters.Select(c => (object)c.Title).ToArray());
        back.Click += (_, _) => Close();
        full.Click += (_, _) => ToggleFullscreen();
        auto.Click += (_, _) => SetMode(PageMode.Auto);
        single.Click += (_, _) => SetMode(PageMode.Single);
        two.Click += (_, _) => SetMode(PageMode.Double);
        small.Click += (_, _) => Zoom(-1);
        large.Click += (_, _) => Zoom(1);
        style.Click += (_, _) => EditOptions();
        contents.Click += (_, _) => ToggleContents();
        prior.Click += (_, _) => { MoveBy(-1); canvas.Focus(); };
        next.Click += (_, _) => { canvas.Focus(); if (next.Text == "처음부터") Jump(default); else if (next.Text == "돌아가기") GoBack(); else MoveBy(1); };
        chapters.MouseClick += (_, e) => { if (chapters.IndexFromPoint(e.Location) >= 0) ChooseChapter(); };
        chapters.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ChooseChapter(); } };
        slider.MouseUp += (_, _) => canvas.Focus();
        slider.Scroll += (_, _) => { if (pages.Count > 0) Go(slider.Value * Step); };
        canvas.Pointed += p => { if (!cover) { anchor = p; ScheduleSave(); } };
        canvas.Navigate += d => { if (chapters.Visible) ToggleContents(); else if (d == 0) ShowTools(!tools); else MoveBy(Rtl ? -d : d); };
        canvas.WheelStep += steps => { if (!chapters.Visible) MoveBy(steps); };
        canvas.Zoom += Zoom;
        canvas.Follow += address => { if (Book.TryResolve(address, out var dest)) Jump(dest); else Toast("책 안에서 연결 대상을 찾지 못했습니다."); };
        canvas.MouseMove += (_, e) =>
        {
            if (!tools && e.Button == MouseButtons.None && (e.Y < LogicalToDeviceUnits(8) || e.Y > canvas.Height - LogicalToDeviceUnits(8)))
                ShowTools(true);
        };
        hide.Tick += (_, _) =>
        {
            if (top.ContainsFocus || bottom.ContainsFocus || actions.Visible || chapters.Visible || effects.DroppedDown) return;
            if (top.RectangleToScreen(top.ClientRectangle).Contains(Cursor.Position) ||
                bottom.RectangleToScreen(bottom.ClientRectangle).Contains(Cursor.Position)) return;
            ShowTools(false);
        };
        fade.Tick += (_, _) => { notice.Hide(); fade.Stop(); };
        save.Tick += (_, _) => { save.Stop(); SavePosition(); };
        resize.Tick += (_, _) => { resize.Stop(); RefreshLayout(); };
        canvas.Resize += (_, _) => QueueLayout();
        DpiChanged += (_, _) => QueueLayout();
        LocationChanged += (_, _) =>
        {
            if (!ready) return;
            var display = Screen.FromControl(this).DeviceName;
            if (monitor == display) return;
            monitor = display;
            options = options with { Display = preferences().Resolve(overrides, monitor).Display };
            QueueLayout();
        };
        Shown += (_, _) =>
        {
            ready = true;
            maximized = WindowState == FormWindowState.Maximized;
            canvas.Focus();
            ShowTools(true);
            RefreshLayout();
            if (Book.Warning != null) Toast(Book.Warning);
        };
        FormClosing += (_, _) =>
        {
            if (!ready) return;
            FlushTurns();
            SavePosition();
            try
            {
                var latest = preferences();
                var window = CaptureWindow();
                if (latest.Window != window) savePreferences(latest with { Window = window });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidDataException or ArgumentException)
            {
                MessageBox.Show(this, "창 위치를 저장하지 못했습니다. " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
    }

    private void SetupActions()
    {
        var copy = actions.Items.Add("선택한 글 복사", null, (_, _) => CopyText());
        var back = actions.Items.Add("이전 위치로", null, (_, _) => GoBack());
        actions.Items.Add("목차", null, (_, _) => ToggleContents());
        actions.Items.Add("읽기 설정…", null, (_, _) => EditOptions());
        actions.Items.Add("전체화면 전환", null, (_, _) => ToggleFullscreen());
        if (session.OpenExternal != null)
            actions.Items.Add("외부 앱으로 열기", null, (_, _) =>
            {
                try { session.OpenExternal(); }
                catch (Exception ex) { Toast("외부 앱을 열 수 없습니다. " + ex.Message); }
            });
        actions.Opening += (_, _) =>
        {
            copy.Enabled = canvas.SelectedText().Length > 0;
            back.Enabled = history.Count > 0;
        };
        Ui.BindContextMenu(actions, canvas);
    }

    private void CopyText()
    {
        try { if (canvas.SelectedText() is { Length: > 0 } value) Clipboard.SetText(value); }
        catch (System.Runtime.InteropServices.ExternalException) { Toast("다른 프로그램이 클립보드를 사용 중입니다."); }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        // Both bars float over the book. Their visibility never changes pagination.
        if (canvas != null) canvas.Bounds = ClientRectangle;
    }

    private static TableLayoutPanel Bar(Control a, Control b, Control c)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(10, 0, 6, 0) };
        t.ColumnStyles.Add(new(SizeType.AutoSize)); t.ColumnStyles.Add(new(SizeType.Percent, 100)); t.ColumnStyles.Add(new(SizeType.AutoSize));
        a.Dock = c.Dock = DockStyle.None;
        a.Anchor = c.Anchor = AnchorStyles.Left;
        if (b is TrackBar) { b.Dock = DockStyle.None; b.Anchor = AnchorStyles.Left | AnchorStyles.Right; }
        t.Controls.Add(a, 0, 0); t.Controls.Add(b, 1, 0); t.Controls.Add(c, 2, 0);
        return t;
    }

    private void QueueLayout()
    {
        if (!ready || IsDisposed) return;
        work?.Cancel(); canvas.FinishTurn(); canvas.ClearPrepared();
        provisionalHistory.Clear();
        resize.Stop(); resize.Start();
    }

    private void ScheduleSave() { save.Stop(); save.Start(); }
    internal void SavePosition()
    {
        if (failed) return;
        try
        {
            var current = anchor.Block < Book.MainCount ? (anchor, cover) :
                history.FirstOrDefault(h => h.Anchor.Block < Book.MainCount);
            session.Library.SavePosition(session.Id, session.Format, session.Hash, Book.Locate(current.Item1, current.Item2));
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidDataException or UnauthorizedAccessException)
        { Toast($"독서 위치 저장 실패 · {ex.Message}"); }
    }

    private void Toast(string message)
    {
        notice.MaximumSize = new Size(Math.Max(200, ClientSize.Width - 40), 0);
        notice.Text = message;
        notice.Location = new Point((ClientSize.Width - notice.Width) / 2, Math.Max(5, ClientSize.Height - bottom.Height - notice.Height - 14));
        notice.Show(); notice.BringToFront(); fade.Stop(); fade.Start();
    }

    private async void RefreshLayout()
    {
        if (IsDisposed || !ready || WindowState == FormWindowState.Minimized || canvas.Width < 50 || canvas.Height < 50) return;
        work?.Cancel();
        var cts = new CancellationTokenSource();
        work = cts;
        var token = cts.Token;
        var settings = options;
        BackColor = canvas.BackColor = settings.ColorOf(settings.Paper);
        effects.SelectedIndex = (int)options.Effect;
        var size = canvas.ClientSize;
        var geo = PageGeometry.Create(size, settings, DeviceDpi / 96f);
        geometry = geo;
        chapters.Bounds = new Rectangle(12, top.Height + 6, Math.Min(420, ClientSize.Width - 30), Math.Max(60, ClientSize.Height - top.Height - bottom.Height - 12));
        foreach (var b in new[] { single, two, auto })
        {
            bool selected = b == (options.Mode == PageMode.Auto ? auto : options.Mode == PageMode.Double ? two : single);
            b.BackColor = selected ? Color.FromArgb(191, 224, 240) : Ui.Paper;
            b.AccessibleDescription = selected ? "선택됨" : null;
        }
        if (options.Mode == PageMode.Double && geo.Count == 1) Toast("글자가 잘리지 않도록 임시로 한 쪽을 표시합니다.");
        engine?.Dispose();
        engine = null;
        page = 0; pages = []; finished = false;
        int start = anchor.Block >= Book.MainCount ? anchor.Block : 0;
        ReusedPages = false;
        try
        {
            limit = Book.SectionEnd(start);
            engine = new TextEngine(settings, geo.Scale, Book);
            if (engine.FontNotice != null) Toast(engine.FontNotice);
            string? layout = start == 0 && Book.HasPersistentIndex ? LayoutKey(geo, engine) : null;
            if (layout != null)
            {
                var cached = await Task.Run(() => Book.LoadPages(layout, token), token);
                if (token.IsCancellationRequested || IsDisposed) return;
                if (cached != null)
                {
                    pages = cached;
                    ReusedPages = finished = true;
                    AlignToAnchor();
                    DrawCurrent(0);
                    return;
                }
            }
            // Show the requested paragraph immediately while a new layout is built.
            DrawCurrent(0);
            var updates = new Progress<TextPoint[]>(batch =>
            {
                if (token.IsCancellationRequested || IsDisposed || work != cts) return;
                pages.AddRange(batch);
                AlignToAnchor();
                if (provisional && pages[^1].CompareTo(anchor) > 0) DrawCurrent(0);
                else UpdateStatus();
            });
            var remaining = await Task.Run(() =>
            {
                using var worker = new TextEngine(settings, geo.Scale, Book);
                var batch = new List<TextPoint>();
                List<TextPoint>? complete = layout == null ? null : [];
                bool initial = true;
                foreach (var item in new Pagination(Book, geo, worker).Pages(new(start), false, token))
                {
                    batch.Add(item.Start);
                    complete?.Add(item.Start);
                    if (batch.Count >= 256 || (initial && batch.Count == 5))
                    {
                        initial = false;
                        ((IProgress<TextPoint[]>)updates).Report(batch.ToArray());
                        batch.Clear();
                    }
                }
                if (complete != null) Book.SavePages(layout!, complete, token);
                return batch;
            }, token);
            if (token.IsCancellationRequested || IsDisposed) return;
            pages.AddRange(remaining);
            finished = true;
            AlignToAnchor();
            if (provisional) DrawCurrent(0);
            else { UpdateStatus(); PrepareNeighbors(); }
        }
        catch (Exception ex) when (token.IsCancellationRequested || IsDisposed || ex is OperationCanceledException) { }
        catch (InvalidDataException ex) { FailReading(ex.Message); }
        catch (Exception ex) { Toast($"본문 표시 오류 · {ex.Message}"); }
        finally { if (work == cts) work = null; cts.Dispose(); }
    }

    private void AlignToAnchor()
    {
        int i = pages.BinarySearch(anchor);
        page = Math.Max(0, i < 0 ? ~i - 1 : i);
        page -= page % Step;
    }

    private void DrawCurrent(int direction)
    {
        if (engine == null || IsDisposed || failed) return;
        try
        {
            RenderCurrent(direction);
            if (Book.ReusedIndex && !validating)
            {
                validating = true;
                _ = VerifyAfterDisplayAsync(lifetime.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { FailReading(ex.Message); }
    }

    private void RenderCurrent(int direction)
    {
        if (engine == null) return;
        bool known = pages.Count > 0 && (finished || pages[^1].CompareTo(anchor) > 0);
        provisional = !known && !cover;
        var start = known ? pages[page] : anchor;
        var data = cover ? [] : new Pagination(Book, geometry, engine).Pages(start, true, default)
            .Take(geometry.Count + (provisional ? 1 : 0)).ToArray();
        forwardWhileIndexing = provisional && data.Length > geometry.Count ? data[Step].Start : null;
        if (data.Length > geometry.Count) data = data[..geometry.Count];
        if (!provisional) provisionalHistory.Clear();
        try { canvas.Display(Book, engine, geometry, data, Rtl, session.Title, cover ? -1 : known ? page + 1 : 0, direction); }
        catch (SharpGen.Runtime.SharpGenException)
        {
            canvas.FinishTurn();
            try { canvas.Display(Book, engine, geometry, data, Rtl, session.Title, cover ? -1 : known ? page + 1 : 0); }
            catch (SharpGen.Runtime.SharpGenException) { Toast("화면을 다시 그릴 수 없습니다. 창 크기를 바꿔 다시 시도하세요."); }
        }
        UpdateStatus();
        if (known) PrepareNeighbors();
    }

    private void PrepareNeighbors()
    {
        if (engine == null || resize.Enabled || pages.Count == 0) return;
        List<(int, TextPoint)> targets = [];
        int forward = cover ? 0 : page + Step;
        if (forward < pages.Count) targets.Add((forward + 1, pages[forward]));
        if (!cover && page >= Step) targets.Add((page - Step + 1, pages[page - Step]));
        _ = canvas.Prepare(Book, engine.Options, geometry, Rtl, session.Title, targets);
    }

    private void UpdateStatus()
    {
        bool indexed = pages.Count > 0;
        int end = Math.Min(page + geometry.Count, pages.Count);
        var ch = Book.Chapters.LastOrDefault(x => x.Point.CompareTo(anchor) <= 0);
        chapter.Text = cover ? "표지" : ch?.Title ?? "본문";
        counter.Text = cover ? "표지" : !finished ? $"약 {100L * anchor.Block / Book.Count}% · 쪽 계산 중" :
            (end > page + 1 ? $"{page + 1}–{end}" : $"{page + 1}") + $" / {pages.Count:N0}쪽";
        slider.Visible = counter.Visible = options.Progress;
        slider.Enabled = indexed && finished && !cover;
        slider.Maximum = Math.Max(0, (pages.Count - 1) / Step);
        slider.Value = Math.Min(slider.Maximum, page / Step);
        prior.Enabled = !cover && (page > 0 || provisional && anchor != default || options.ShowCover && HasCover || history.Count > 0);
        next.Text = finished && !cover && end >= pages.Count ? anchor.Block >= Book.MainCount ? "돌아가기" : "처음부터" : "다음 ›";
    }

    private void Go(int target, int direction = 0)
    {
        if (pages.Count == 0) { Toast("페이지를 계산하고 있습니다."); return; }
        page = Math.Clamp(target, 0, pages.Count - 1);
        page -= page % Step;
        anchor = pages[page]; cover = false;
        DrawCurrent(direction);
        ScheduleSave();
    }

    private void MoveBy(int count)
    {
        if (repeat.Enabled)
        {
            pending = Math.Clamp(pending + count, -100, 100);
            return;
        }
        Turn(count);
        repeat.Start();
    }

    private void FlushTurns()
    {
        repeat.Stop();
        int count = pending;
        pending = 0;
        if (count != 0) Turn(count);
    }

    private void Turn(int count)
    {
        if (engine == null) return;
        int sign = Math.Sign(count);
        int d = Rtl ? -sign : sign;
        if (cover)
        {
            if (sign > 0)
            {
                if (pages.Count == 0) { cover = false; anchor = default; DrawCurrent(d); ScheduleSave(); }
                else Go(0, d);
            }
            return;
        }
        if (provisional)
        {
            if (sign > 0 && forwardWhileIndexing is { } forward)
            {
                provisionalHistory.Push(anchor);
                anchor = forward;
            }
            else if (sign < 0 && provisionalHistory.TryPop(out var priorAnchor)) anchor = priorAnchor;
            else if (sign < 0)
            {
                try
                {
                    if (new Pagination(Book, geometry, engine).PreviousNear(anchor, Step) is not { } previous) return;
                    anchor = previous;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { FailReading(ex.Message); return; }
            }
            else { Toast("현재 위치까지 페이지를 계산하고 있습니다."); return; }
            AlignToAnchor(); DrawCurrent(d); ScheduleSave();
            return;
        }
        if (!finished && (pages.Count == 0 || pages[^1].CompareTo(anchor) <= 0 || page + Step >= pages.Count))
        { Toast("현재 위치까지 페이지를 계산하고 있습니다."); return; }
        if (sign < 0 && page == 0)
        {
            if (history.Count > 0 && anchor.Block >= Book.MainCount) { GoBack(); return; }
            if (options.ShowCover && HasCover) { cover = true; DrawCurrent(d); ScheduleSave(); }
            else if (history.Count > 0) GoBack();
            else Toast("첫 페이지입니다.");
            return;
        }
        if (sign > 0 && page + geometry.Count >= pages.Count)
        {
            if (anchor.Block >= Book.MainCount) { GoBack(); return; }
            Toast("마지막 페이지입니다. Home 키로 처음부터 읽을 수 있습니다.");
            return;
        }
        Go(page + count * Step, d);
    }

    private void Jump(TextPoint dest, bool remember = true, bool front = false)
    {
        repeat.Stop(); pending = 0; provisionalHistory.Clear();
        if (remember) history.Push((anchor, cover));
        bool rebuild;
        try { rebuild = Book.SectionEnd(dest.Block) != limit; }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { FailReading(ex.Message); return; }
        anchor = dest; cover = front;
        if (rebuild) RefreshLayout();
        else { AlignToAnchor(); DrawCurrent(0); }
        ScheduleSave(); canvas.Focus();
    }

    private void GoBack() { if (history.TryPop(out var last)) Jump(last.Anchor, false, last.Cover); }
    private void ToggleContents()
    {
        ShowTools(true);
        chapters.Visible = !chapters.Visible;
        if (!chapters.Visible) { canvas.Focus(); return; }
        chapters.SelectedIndex = Math.Max(0, Book.Chapters.TakeWhile(c => c.Point.CompareTo(anchor) <= 0).Count() - 1);
        chapters.Focus();
    }
    private void ChooseChapter()
    {
        if (chapters.SelectedIndex < 0) return;
        var link = Book.Chapters[chapters.SelectedIndex];
        chapters.Hide(); Jump(link.Point);
    }
    private void ShowTools(bool visible)
    {
        tools = visible;
        top.Visible = bottom.Visible = visible;
        hide.Stop();
        if (visible) hide.Start();
        if (!visible) canvas.Focus();
    }

    internal WindowPlacement CaptureWindow() => fullscreen ? beforeFullscreen! : WindowPlacement.Capture(this, maximized);

    private void ToggleFullscreen()
    {
        SuspendLayout();
        if (!fullscreen)
        {
            var screen = Screen.FromControl(this);
            beforeFullscreen = CaptureWindow();
            fullscreen = true;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen.Bounds;
            full.Text = "전체화면 종료";
        }
        else
        {
            var saved = beforeFullscreen!;
            FormBorderStyle = FormBorderStyle.Sizable;
            fullscreen = false;
            saved.Restore(this, saved.Target(Screen.FromControl(this)));
            full.Text = "전체화면";
        }
        ShowTools(true); ResumeLayout(true); PerformLayout(); canvas.Focus();
    }

    private void SetMode(PageMode mode) => Change(options with { Mode = mode });
    private void Zoom(int delta) => Change(options with { Size = delta == 0 ? 15 : Math.Clamp(options.Size + delta * .5f, 8, 48) });
    private void Change(ReaderOptions value)
    {
        ApplyView(value);
        canvas.Focus();
        try
        {
            var json = preferences().Changes(value);
            session.Library.SaveReaderSettings(session.Id, json == "{}" ? null : json);
            overrides = json == "{}" ? null : json;
        }
        catch (Exception ex) { Toast("설정을 저장하지 못했습니다. " + ex.Message); }
    }
    private void ApplyView(ReaderOptions value)
    {
        if (options == value) return;
        var old = options;
        options = value;
        // Colors, monitor tuning and transitions cannot change natural DirectWrite advances.
        if (engine == null || resize.Enabled || old with
        {
            Template = value.Template,
            Paper = value.Paper,
            Ink = value.Ink,
            Heading = value.Heading,
            Selection = value.Selection,
            Link = value.Link,
            Brightness = value.Brightness,
            Effect = value.Effect,
            Duration = value.Duration,
            Display = value.Display
        } != value)
        {
            QueueLayout();
            return;
        }
        effects.SelectedIndex = (int)value.Effect;
        var replacement = new TextEngine(value, geometry.Scale, Book);
        engine.Dispose();
        engine = replacement;
        BackColor = canvas.BackColor = value.ColorOf(value.Paper);
        DrawCurrent(0);
    }

    private void EditOptions()
    {
        chapters.Hide();
        var prior = options;
        bool initialCover = cover;
        using var dialog = new ReadingSettingsDialog(preferences(), options, monitor, overrides != null, Book,
            value => { cover = initialCover && value.ShowCover; ApplyView(value); });
        try
        {
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                var result = dialog.Result;
                savePreferences(result);
                var json = dialog.BookOnly ? result.Changes(dialog.Value) : null;
                session.Library.SaveReaderSettings(BookId, json);
                overrides = json;
                ApplyView(result.Resolve(json, monitor));
            }
            else { cover = initialCover; ApplyView(prior); }
        }
        catch (Exception ex) { cover = initialCover; ApplyView(prior); Toast("설정을 저장하지 못했습니다. " + ex.Message); }
        canvas.Focus();
    }

    internal void ReloadOptions()
    {
        var updated = preferences().Resolve(overrides, monitor);
        if (!updated.ShowCover) cover = false;
        ApplyView(updated);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && actions.Visible) { actions.Close(); return true; }
        if (keyData == Keys.Escape && chapters.Visible) { ToggleContents(); return true; }
        if (effects.DroppedDown || effects.Focused && keyData is not (Keys.F11 or Keys.Escape) || chapters.Focused && keyData != (Keys.Control | Keys.T) && keyData != Keys.F11 ||
            slider.Focused && keyData is Keys.Left or Keys.Right or Keys.Home or Keys.End ||
            ActiveControl is Button && keyData is Keys.Space or Keys.Enter)
            return base.ProcessCmdKey(ref msg, keyData);
        switch (keyData)
        {
            case Keys.F11: ToggleFullscreen(); break;
            case Keys.Escape when fullscreen: ToggleFullscreen(); break;
            case Keys.Menu: case Keys.Menu | Keys.Alt: ShowTools(!tools); break;
            case Keys.Left: MoveBy(Rtl ? 1 : -1); break;
            case Keys.Right: MoveBy(Rtl ? -1 : 1); break;
            case Keys.Space: case Keys.PageDown: MoveBy(1); break;
            case Keys.Space | Keys.Shift: case Keys.PageUp: MoveBy(-1); break;
            case Keys.D0: case Keys.NumPad0: SetMode(PageMode.Auto); break;
            case Keys.D1: case Keys.NumPad1: SetMode(PageMode.Single); break;
            case Keys.D2: case Keys.NumPad2: SetMode(PageMode.Double); break;
            case Keys.Control | Keys.Oemplus: case Keys.Control | Keys.Add: Zoom(1); break;
            case Keys.Control | Keys.OemMinus: case Keys.Control | Keys.Subtract: Zoom(-1); break;
            case Keys.Control | Keys.D0: Zoom(0); break;
            case Keys.Control | Keys.T: ToggleContents(); break;
            case Keys.Control | Keys.Oemcomma: EditOptions(); break;
            case Keys.Alt | Keys.Left: GoBack(); break;
            case Keys.Home: Jump(default); break;
            case Keys.End: if (finished) Go(pages.Count - 1); else Toast("전체 쪽수 계산 중입니다."); break;
            case Keys.Control | Keys.C:
                CopyText();
                break;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            ready = false; work?.Cancel(); lifetime.Cancel(); lifetime.Dispose();
            canvas.ClearPrepared(); engine?.Dispose();
            hide.Dispose(); resize.Dispose(); save.Dispose(); fade.Dispose(); repeat.Dispose();
            actions.Dispose(); Book.Dispose();
        }
        base.Dispose(disposing);
    }
}

using System.Globalization;
using NovelEpub.Core.Reading;
using Vortice.DirectWrite;
using AA = Vortice.Direct2D1.TextAntialiasMode;

namespace NovelEpub.WinForms;

internal sealed partial class ReadingSettingsDialog : Form
{
    private static readonly Lazy<string[]> Installed = new(() => TextEngine.Families());
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly ComboBox presets = new() { Width = 145, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "독서 프리셋" };
    private readonly ComboBox scope = new() { Width = 118, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "적용 범위" };
    private readonly CheckBox external = new() { AutoSize = true, Text = "기본 읽기 시 Windows 기본 앱 사용" };
    private readonly CheckBox perMonitor = new() { AutoSize = true, Text = "이 모니터에만 글자 보정 저장" };
    private readonly Label actual = new() { Dock = DockStyle.Bottom, Height = 51, ForeColor = Ui.Muted, Padding = new Padding(6, 2, 6, 2) };
    private readonly Label faceInfo = Ui.Label("");
    private readonly PictureBox compare = new() { Dock = DockStyle.Bottom, Height = 94, AccessibleName = "기존 값과 변경값 비교" };
    private readonly System.Windows.Forms.Timer delay = new() { Interval = 210 };
    private readonly ReaderOptions initial;
    private readonly Action<ReaderOptions>? preview;
    private readonly ReadingDocument? book;
    private readonly string monitor;
    private readonly DisplayTuning system;
    private readonly List<Action> resetPage = [];
    private readonly Dictionary<string, ReaderOptions> saved;
    private readonly List<string> favorites;
    private readonly ReaderPreferences preferences;
    private TableLayoutPanel table = null!;
    private NumericUpDown width = null!, optical = null!, weight = null!;
    private CheckBox italic = null!;
    private ComboBox family = null!;
    private bool building;
    private ReaderOptions current;
    private DisplayTuning display => current.Display;
    internal ReaderOptions Value => current;
    internal bool BookOnly => scope.SelectedIndex == 1;

    internal ReaderPreferences Result
    {
        get
        {
            var monitors = new Dictionary<string, DisplayTuning>(preferences.Monitors);
            if (perMonitor.Checked) monitors[monitor] = display;
            else monitors.Remove(monitor);
            var baseline = BookOnly ? preferences.Defaults : current;
            return preferences with
            {
                External = external.Checked,
                Defaults = baseline with
                { Display = perMonitor.Checked ? preferences.Defaults.Display : display },
                Favorites = favorites.ToArray(),
                Presets = saved,
                Palettes = new(palettes),
                Monitors = monitors
            };
        }
    }

    internal ReadingSettingsDialog(ReaderPreferences settings, ReaderOptions original, string device,
        bool local = false, ReadingDocument? document = null, Action<ReaderOptions>? changed = null)
    {
        preferences = settings; monitor = device; current = initial = original; book = document; preview = changed;
        saved = new(settings.Presets); favorites = [.. settings.Favorites];
        palettes = new(settings.Palettes);
        Text = "읽기 설정"; ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi; MinimumSize = new(595, 550); ClientSize = new(645, 770);
        Padding = new Padding(12);
        using (var engine = new TextEngine(new(), 1))
            system = engine.MonitorDefaults(0);
        scope.Items.Add("모든 책");
        if (document != null) scope.Items.Add("이 책만");
        scope.SelectedIndex = local && document != null ? 1 : 0;
        external.Checked = settings.External;
        perMonitor.Checked = settings.Monitors.ContainsKey(monitor);
        perMonitor.CheckedChanged += (_, _) =>
        {
            current = current with { Display = perMonitor.Checked ? preferences.Monitors.GetValueOrDefault(monitor) ?? display : preferences.Defaults.Display };
            Rebuild();
        };
        var store = Ui.Button("저장…"); var rename = Ui.Button("이름 변경"); var remove = Ui.Button("삭제"); var clone = Ui.Button("복제");
        var bar = Ui.Buttons(Ui.Label("프리셋"), presets, store, clone, rename, remove); bar.Dock = DockStyle.Top;
        bar.Padding = new Padding(0, 0, 0, 9);
        void Reload(string? select = null)
        {
            presets.Items.Clear(); presets.Items.Add("기본값");
            foreach (string s in saved.Keys.Order()) presets.Items.Add(s);
            presets.SelectedIndex = select == null ? -1 : presets.Items.IndexOf(select);
            rename.Enabled = remove.Enabled = presets.SelectedIndex > 0;
        }
        Reload();
        presets.SelectionChangeCommitted += (_, _) =>
        {
            var name = (string)presets.SelectedItem!;
            rename.Enabled = remove.Enabled = presets.SelectedIndex > 0;
            current = saved.GetValueOrDefault(name) ?? new();
            Rebuild();
        };
        void NamePreset(bool renaming, bool copy)
        {
            using var prompt = new Form
            {
                Text = renaming ? "프리셋 이름 변경" : "독서 프리셋 저장",
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new(360, 98),
                Padding = new Padding(10)
            };
            string? old = presets.SelectedItem as string;
            var name = new TextBox { Dock = DockStyle.Top, MaxLength = 48, Text = copy ? (old ?? "내 설정") + " 사본" : old ?? "", AccessibleName = "프리셋 이름" };
            var confirm = Ui.Button("확인", true); confirm.DialogResult = DialogResult.OK;
            var buttons = Ui.Buttons(confirm); buttons.Dock = DockStyle.Bottom;
            prompt.Controls.AddRange([name, buttons]); prompt.AcceptButton = confirm;
            if (prompt.ShowDialog(this) != DialogResult.OK) return;
            string key = name.Text.Trim();
            if (key.Length == 0 || key == "기본값") { MessageBox.Show(this, "다른 이름을 입력하세요."); return; }
            if (saved.ContainsKey(key) && MessageBox.Show(this, "같은 이름의 프리셋을 교체할까요?", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            var value = renaming ? saved[old!] : current;
            if (renaming) saved.Remove(old!);
            saved[key] = value; Reload(key);
        }
        store.Click += (_, _) => NamePreset(false, false);
        rename.Click += (_, _) => NamePreset(true, false);
        clone.Click += (_, _) => NamePreset(false, true);
        remove.Click += (_, _) => { if (presets.SelectedItem is string p) { saved.Remove(p); Reload(); } };
        var reset = Ui.Button("이 탭 초기화"); var cancel = Ui.Button("취소"); var ok = Ui.Button("적용", true);
        cancel.DialogResult = DialogResult.Cancel;
        ok.Click += (_, _) => { if (UpdateSample()) DialogResult = DialogResult.OK; };
        reset.Click += (_, _) => { resetPage[tabs.SelectedIndex](); Rebuild(); };
        CancelButton = cancel; AcceptButton = ok;
        var buttons = Ui.Buttons(scope, reset, cancel, ok);
        buttons.Dock = DockStyle.Bottom; buttons.Padding = new Padding(0, 8, 0, 0);
        Controls.AddRange([tabs, actual, compare, buttons, bar]);
        delay.Tick += (_, _) => { delay.Stop(); UpdateSample(); };
        Shown += (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            int w = Math.Min(area.Width, Width), h = Math.Min(area.Height, Height);
            MinimumSize = new Size(Math.Min(w, MinimumSize.Width), Math.Min(h, MinimumSize.Height));
            Bounds = new Rectangle(Math.Clamp(Left, area.Left, area.Right - w), Math.Clamp(Top, area.Top, area.Bottom - h), w, h);
            using var engine = new TextEngine(new(), 1);
            monitorValues = engine.MonitorDefaults(Handle);
            Rebuild();
        };
        monitorValues = system;
    }

    private DisplayTuning monitorValues;
    private void Change(ReaderOptions value)
    {
        if (building) return;
        current = value;
        delay.Stop(); delay.Start();
    }
    private void Set(DisplayTuning tuning) => Change(current with { Display = tuning });
    private void Page(string text, Action reset)
    {
        resetPage.Add(reset);
        var page = new TabPage(text) { AutoScroll = true, BackColor = Ui.Paper };
        tabs.TabPages.Add(page);
        table = Ui.Fields(164);
        page.Controls.Add(table);
    }
    private void Field(string title, Control control)
    {
        if (title.Length > 0) control.AccessibleName ??= title;
        control.Margin = new Padding(4, 4, 6, 4);
        Ui.Field(table, title, control);
    }
    private CheckBox Check(string title, bool value, Action<bool> update)
    {
        var c = new CheckBox { AutoSize = true, Text = title, Checked = value };
        c.CheckedChanged += (_, _) => update(c.Checked);
        Field("", c); return c;
    }
    private NumericUpDown Number(string title, float value, float min, float max, float step, Action<float> update, Action? reset = null)
    {
        var c = new NumericUpDown
        {
            Width = 120,
            Minimum = (decimal)min,
            Maximum = (decimal)max,
            Increment = (decimal)step,
            DecimalPlaces = step < 1 ? 2 : 0,
            Value = (decimal)Math.Clamp(value, min, max)
        };
        c.ValueChanged += (_, _) => update((float)c.Value);
        if (reset == null) Field(title, c);
        else
        {
            c.AccessibleName = title;
            var restore = Ui.Button("모니터 기본값");
            restore.AccessibleName = title + " 기본값 복원";
            restore.Click += (_, _) => { reset(); Rebuild(); };
            Field(title, Ui.Buttons(c, restore));
        }
        return c;
    }
    private ComboBox Pick(string title, int index, string[] labels, Action<int> update)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        c.Items.AddRange(labels); c.SelectedIndex = Math.Clamp(index, 0, labels.Length - 1);
        c.SelectedIndexChanged += (_, _) => update(c.SelectedIndex);
        Field(title, c); return c;
    }
    private ComboBox Face(string title, string selected, Action<string> update)
    {
        var box = new ComboBox { Dock = DockStyle.Fill };
        box.Items.AddRange(favorites.Concat(Installed.Value).Distinct().ToArray());
        box.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        box.AutoCompleteSource = AutoCompleteSource.ListItems;
        box.Text = selected;
        box.TextChanged += (_, _) => update(box.Text.Trim());
        Field(title, box); return box;
    }
    private void Rebuild()
    {
        building = true;
        int tab = Math.Max(0, tabs.SelectedIndex);
        tabs.SuspendLayout();
        external.Parent = null; perMonitor.Parent = null; faceInfo.Parent = null;
        while (tabs.TabCount > 0) { var p = tabs.TabPages[0]; tabs.TabPages.Remove(p); p.Dispose(); }
        resetPage.Clear();
        paletteViews.Clear();
        FontPage(); PaperPage(); ColorPage(); MotionPage(); AdvancedPage();
        tabs.SelectedIndex = tab;
        tabs.ResumeLayout(true);
        building = false;
        if (IsHandleCreated) UpdateSample();
    }

    private void FontPage()
    {
        Page("글꼴", () => current = current with
        {
            Font = new ReaderOptions().Font,
            TitleFont = "",
            Fallback = "맑은 고딕",
            FontFile = "",
            Latin = "",
            Size = 15,
            TitleScale = 1.35f,
            Weight = 400,
            Italic = false,
            WidthAxis = 100,
            OpticalSize = 0,
            Tracking = 0,
            WordSpace = 0,
            Kerning = true,
            Ligatures = true,
            BookFonts = false
        });
        family = Face("본문 글꼴 · 검색", current.Font, v => Change(current with { Font = v }));
        var star = Ui.Button("즐겨찾기 전환"); var add = Ui.Button("파일 추가…"); var clear = Ui.Button("파일 해제");
        Field("", Ui.Buttons(star, add, clear));
        star.Click += (_, _) =>
        {
            if (current.Font.Length == 0) return;
            if (!favorites.Remove(current.Font)) favorites.Insert(0, current.Font);
            Rebuild();
        };
        add.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "글꼴 파일|*.ttf;*.otf;*.ttc", RestoreDirectory = true };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var names = TextEngine.Families(dlg.FileName);
                if (names.Length == 0) throw new InvalidDataException("사용 가능한 글꼴이 없습니다.");
                current = current with { FontFile = dlg.FileName, Font = names[0] }; Rebuild();
            }
            catch (Exception ex) { MessageBox.Show(this, "글꼴을 열 수 없습니다. " + ex.Message); }
        };
        clear.Click += (_, _) => { current = current with { FontFile = "", Font = new ReaderOptions().Font }; Rebuild(); };
        if (current.FontFile != "") Field("사용 중인 파일", Ui.Label(Path.GetFileName(current.FontFile)));
        Field("사용 가능", faceInfo);
        Face("제목 · 빈칸은 본문", current.TitleFont, v => Change(current with { TitleFont = v }));
        Face("영문 · 빈칸은 본문", current.Latin, v => Change(current with { Latin = v }));
        Face("대체 글꼴", current.Fallback, v => Change(current with { Fallback = v }));
        Number("글자 크기 (pt)", current.Size, 8, 48, .5f, v => Change(current with { Size = v }));
        Number("제목 배율", current.TitleScale, 1, 2.5f, .05f, v => Change(current with { TitleScale = v }));
        weight = Number("굵기", current.Weight, 100, 900, 100, v => Change(current with { Weight = (int)v }));
        italic = Check("기울임", current.Italic, v => Change(current with { Italic = v }));
        width = Number("가변 폭 (%)", current.WidthAxis, 10, 300, 1, v => Change(current with { WidthAxis = v }));
        optical = Number("광학 크기 · 0 자동", current.OpticalSize, 0, 200, .5f, v => Change(current with { OpticalSize = v }));
        Number("자간 (em)", current.Tracking, -.08f, .3f, .01f, v => Change(current with { Tracking = v }));
        Number("단어 간격 (em)", current.WordSpace, -.1f, 1, .05f, v => Change(current with { WordSpace = v }));
        Check("글자쌍 간격 자동 조정 (커닝)", current.Kerning, v => Change(current with { Kerning = v }));
        Check("합자 사용", current.Ligatures, v => Change(current with { Ligatures = v }));
        Check("EPUB 지정 글꼴 우선 · 책에 포함된 글꼴 허용", current.BookFonts, v => Change(current with { BookFonts = v }));
    }

    private void PaperPage()
    {
        Page("지면", () => current = current with
        {
            Leading = 1.65f,
            Before = 0,
            After = 0,
            Indent = 0,
            Left = 40,
            Right = 40,
            Top = 32,
            Bottom = 28,
            Gutter = 48,
            MaxEm = 36,
            Mirror = true,
            ShowCover = true,
            Header = true,
            Footer = true,
            Progress = true,
            Divider = true,
            Align = 0,
            ByWord = true,
            KeepSpaces = true,
            KeepBlank = true,
            KeepHeading = true,
            Kinsoku = true,
            Publisher = true,
            Mode = PageMode.Auto
        });
        PaletteFields(false);
        Pick("보기 방식", (int)current.Mode, ["자동", "한 쪽", "두 쪽"], v => Change(current with { Mode = (PageMode)v }));
        Number("행간 (배)", current.Leading, 1, 2.5f, .05f, v => Change(current with { Leading = v }));
        Number("문단 앞 (em)", current.Before, 0, 4, .1f, v => Change(current with { Before = v }));
        Number("문단 뒤 (em)", current.After, 0, 4, .1f, v => Change(current with { After = v }));
        Number("들여쓰기 (em)", current.Indent, 0, 5, .1f, v => Change(current with { Indent = v }));
        Pick("정렬", (int)current.Align, ["왼쪽", "오른쪽", "가운데", "양끝"], v => Change(current with { Align = (TextAlignment)v }));
        Pick("줄바꿈", current.ByWord ? 0 : 1, ["한글 어절 · 긴 단어만 분할", "글자 단위"], v => Change(current with { ByWord = v == 0 }));
        Check("문장 부호 금칙 적용", current.Kinsoku, v => Change(current with { Kinsoku = v }));
        Check("제목과 다음 두 줄 함께 배치", current.KeepHeading, v => Change(current with { KeepHeading = v }));
        Check("원문 공백 유지", current.KeepSpaces, v => Change(current with { KeepSpaces = v }));
        Check("빈 줄 유지", current.KeepBlank, v => Change(current with { KeepBlank = v }));
        Check("EPUB 기본 문단 스타일 사용", current.Publisher, v => Change(current with { Publisher = v }));
        Number("위 여백 (DIP)", current.Top, 0, 160, 2, v => Change(current with { Top = (int)v }));
        Number("아래 여백 (DIP)", current.Bottom, 0, 160, 2, v => Change(current with { Bottom = (int)v }));
        Number("왼쪽 · 바깥 여백", current.Left, 0, 200, 2, v => Change(current with { Left = (int)v }));
        Number("오른쪽 · 안쪽 여백", current.Right, 0, 200, 2, v => Change(current with { Right = (int)v }));
        Check("양쪽 여백 대칭", current.Mirror, v => Change(current with { Mirror = v }));
        Number("두 쪽 사이 간격", current.Gutter, 0, 160, 2, v => Change(current with { Gutter = (int)v }));
        Number("최대 행 폭 (em)", current.MaxEm, 12, 100, 1, v => Change(current with { MaxEm = (int)v }));
        Check("두 쪽 구분선", current.Divider, v => Change(current with { Divider = v }));
        Check("표지 표시", current.ShowCover, v => Change(current with { ShowCover = v }));
        Check("머리말", current.Header, v => Change(current with { Header = v }));
        Check("쪽수", current.Footer, v => Change(current with { Footer = v }));
        Check("하단 진행률", current.Progress, v => Change(current with { Progress = v }));
    }

    private void ColorPage()
    {
        Page("색상", () => current = ReaderPalette.Original(PaperTemplate.Paper)!.Apply(current, PaperTemplate.Paper));
        PaletteFields(true);
    }

    private void MotionPage()
    {
        Page("넘김", () => current = current with { Effect = TurnEffect.Slide, Duration = 180, Direction = BookDirection.Auto, OneAtTime = false });
        Pick("효과", (int)current.Effect, ["밀기", "덮기", "페이드", "책장 넘김", "없음"], v => Change(current with { Effect = (TurnEffect)v }));
        Number("지속 시간 (ms)", current.Duration, 80, 500, 10, v => Change(current with { Duration = (int)v }));
        Pick("읽기 방향", (int)current.Direction, ["책 설정 따르기", "왼쪽부터", "오른쪽부터"], v => Change(current with { Direction = (BookDirection)v }));
        Check("두 쪽 보기에서도 한 쪽씩 이동", current.OneAtTime, v => Change(current with { OneAtTime = v }));
        Field("", Ui.Label("Windows 애니메이션이 꺼져 있으면 즉시 넘깁니다."));
        Field("", Ui.Label("좌우 방향키 · Space / Shift+Space · 마우스 휠"));
    }

    private void AdvancedPage()
    {
        Page("고급", () => current = current with { Display = new() });
        Field("", external);
        Field("", perMonitor);
        Field("디스플레이", Ui.Label(monitor));
        Pick("힌팅", (int)display.Hint, ["자동", "끄기", "켜기"], v => Set(display with { Hint = (GridFitMode)v }));
        Pick("안티앨리어싱", (int)display.Smoothing, ["자동", "ClearType", "회색조", "끄기"], v => Set(display with { Smoothing = (AA)v }));
        RenderingMode[] modes = [RenderingMode.Default,RenderingMode.Natural,RenderingMode.NaturalSymmetric,
            RenderingMode.GdiClassic,RenderingMode.GdiNatural];
        Pick("획 렌더링", Array.IndexOf(modes, display.Rendering),
            ["자동", "Natural", "Natural Symmetric", "GDI Classic", "GDI Natural"], v => Set(display with { Rendering = modes[v] }));
        Pick("하위 픽셀 배열", display.Pixels.HasValue ? (int)display.Pixels.Value + 1 : 0,
            ["자동", "평면", "RGB", "BGR"], v => Set(display with { Pixels = v == 0 ? null : (PixelGeometry)(v - 1) }));
        Number("감마", display.Gamma ?? monitorValues.Gamma!.Value, .1f, 5, .05f, v => Set(display with { Gamma = v }), () => Set(display with { Gamma = null }));
        Number("ClearType 대비", display.Contrast ?? monitorValues.Contrast!.Value, 0, 10, .05f, v => Set(display with { Contrast = v }), () => Set(display with { Contrast = null }));
        Number("회색조 대비", display.GrayContrast ?? monitorValues.GrayContrast!.Value, 0, 10, .05f, v => Set(display with { GrayContrast = v }), () => Set(display with { GrayContrast = null }));
        Number("ClearType 강도", display.ClearType ?? monitorValues.ClearType!.Value, 0, 1, .05f, v => Set(display with { ClearType = v }), () => Set(display with { ClearType = null }));
        Check("픽셀 정렬", display.Snap, v => Set(display with { Snap = v }));
        Field("모니터 기본값", Ui.Label($"감마 {monitorValues.Gamma:0.##} · 대비 {monitorValues.Contrast:0.##} · 회색조 {monitorValues.GrayContrast:0.##}\n강도 {monitorValues.ClearType:0.##} · {monitorValues.Pixels}"));
        Field("", Ui.Label("안티앨리어싱을 끄면 획 렌더링도 단색으로 바뀝니다.\n모니터 기본값은 이 탭 초기화로 복원합니다."));
    }

    private bool UpdateSample()
    {
        if (building || compare.Width <= 0 || compare.Height <= 0) return false;
        try
        {
            using var after = new TextEngine(current, DeviceDpi / 96f, book);
            using var before = new TextEngine(initial, DeviceDpi / 96f, book);
            using var parameters = after.Parameters(Handle);
            foreach (string name in after.ExtraFaces)
                if (!family.Items.Contains(name)) family.Items.Insert(0, name);
            weight.Enabled = after.Weights.Count > 1 || after.Axes.ContainsKey(FontAxisTag.Weight);
            italic.Enabled = after.HasItalic;
            width.Enabled = after.Axes.ContainsKey(FontAxisTag.Width);
            optical.Enabled = after.Axes.ContainsKey(FontAxisTag.OpticalSize);
            faceInfo.Text = (after.Axes.ContainsKey(FontAxisTag.Weight) ? "가변 굵기" : string.Join(" · ", after.Weights)) +
                (favorites.Contains(current.Font) ? "  ★" : "");
            string smoothing = after.EffectiveSmoothing(Handle) switch
            {
                AA.Cleartype => "ClearType",
                AA.Grayscale => "회색조",
                AA.Aliased => "단색",
                _ => "자동"
            };
            if (display.Smoothing == AA.Cleartype && parameters.PixelGeometry == PixelGeometry.Flat)
                smoothing = "평면 배열로 회색조 적용";
            actual.Text = $"{after.Face} · {smoothing} · {parameters.RenderingMode} · {parameters.GridFitMode} · {parameters.PixelGeometry}" +
                $"\n감마 {parameters.Gamma:0.##} · 대비 {parameters.EnhancedContrast:0.##} · 회색조 {parameters.GrayscaleEnhancedContrast:0.##} · 강도 {parameters.ClearTypeLevel:0.##}    {after.FontNotice}";
            using var original = Sample(before); using var changed = Sample(after);
            var both = new Bitmap(compare.Width, compare.Height);
            using (var g = Graphics.FromImage(both))
            {
                g.DrawImageUnscaled(original, 0, 0); g.DrawImageUnscaled(changed, compare.Width / 2, 0);
            }
            compare.Image?.Dispose(); compare.Image = both;
            preview?.Invoke(current);
            return true;
        }
        catch (Exception ex) { actual.Text = "설정 조합을 확인하세요. " + ex.Message; return false; }
    }

    private Bitmap Sample(TextEngine engine)
    {
        var result = new Bitmap(Math.Max(1, compare.Width / 2 - 1), compare.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            using var layout = engine.Layout("달빛 아래 한글과 漢字 0123 Aa!?", result.Width - 12, false, false);
            engine.Paint(result, Handle, target => engine.Draw(target, layout, 6, 2, engine.Options.Ink));
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) { delay.Dispose(); compare.Image?.Dispose(); }
        base.Dispose(disposing);
    }
}

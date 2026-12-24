using System.Drawing.Imaging;
using Vortice.DirectWrite;

namespace NovelEpub.WinForms.Tests;

public sealed class ReaderRenderingTests
{
    [Fact]
    public void ReaderOverridesFollowDefaultsAndIgnoreMonitorSettings()
    {
        var p = new ReaderPreferences();
        var changes = p.Changes(p.Defaults with { Size = 19, Display = new() { Gamma = 1.9f } });
        Assert.Equal("{\"Size\":19}", changes);
        var updated = p with { Defaults = p.Defaults with { Leading = 2.05f }, Monitors = new() { ["A"] = new() { Gamma = 2.2f } } };
        Assert.Equal(19, updated.Resolve(changes, "B").Size);
        Assert.Equal(2.05f, updated.Resolve(changes, "B").Leading);
        Assert.Equal(2.2f, updated.Resolve(changes, "A").Display.Gamma);
        Assert.Null(updated.Resolve(changes, "B").Display.Gamma);
    }

    [Fact]
    public void PresetsAndScreenSettingsRoundTripAndInvalidBookOverridesFallBack()
    {
        var folder = Directory.CreateTempSubdirectory("reader-prefs-");
        try
        {
            var system = new ReaderPreferences
            {
                Presets = new() { ["밤"] = new() { Paper = "#0D1921", Ink = "#EEEEEE", Effect = TurnEffect.Paper } },
                Favorites = ["맑은 고딕"],
                Monitors = new() { ["second"] = new() { Hint = GridFitMode.Disabled, Gamma = 2.1f } }
            };
            var store = new SettingsStore(folder.FullName);
            store.Save(new() { Reader = system });
            var (loaded, notice) = store.Load();
            Assert.Null(notice);
            Assert.Equal(system, loaded.Reader);
            Assert.Equal(system.Defaults, loaded.Reader.Resolve("{\"Size\":-23}", "none"));
            Assert.Equal(system.Defaults, loaded.Reader.Resolve("null", "none"));
            Assert.Equal(system.Defaults, loaded.Reader.Resolve("{\"Effect\":4321}", "none"));
            using var engine = new TextEngine(system.Defaults with { FontFile = Path.Combine(folder.FullName, "absent.ttf") }, 1);
            Assert.NotNull(engine.FontNotice);
            using var layout = engine.Layout("한글 대체 글꼴", 500);
            Assert.True(layout.Metrics.Width > 0);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void NonInstalledFileCollectionAndDisplayModes()
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var file = Path.Combine(folder, "NotoSerifKR-VF.ttf");
        if (!File.Exists(file)) file = Path.Combine(folder, "arial.ttf");
        string name = TextEngine.Families(file).First();
        foreach (var mode in Enum.GetValues<Vortice.Direct2D1.TextAntialiasMode>())
        {
            var settings = new ReaderOptions
            {
                FontFile = file,
                Font = name,
                WordSpace = .1f,
                Latin = "Arial",
                Ligatures = false,
                Display = new() { Smoothing = mode, Gamma = 2.2f, ClearType = .7f, Pixels = PixelGeometry.Bgr }
            };
            using var engine = new TextEngine(settings, 1);
            Assert.Null(engine.FontNotice);
            Assert.Contains(name, engine.ExtraFaces);
            using var layout = engine.Layout("한글 123. ABC", 400);
            using var result = new Bitmap(460, 90, PixelFormat.Format32bppRgb);
            engine.Paint(result, 0, t => engine.Draw(t, layout, 0, 0, settings.Ink));
        }
    }

    [Theory]
    [InlineData(1f, GridFitMode.Default)]
    [InlineData(1.25f, GridFitMode.Enabled)]
    [InlineData(1.5f, GridFitMode.Disabled)]
    [InlineData(2f, GridFitMode.Default)]
    public void NativeTextLayoutMeasuresAndRenders(float scale, GridFitMode hint)
    {
        var options = new ReaderOptions { Display = new() { Hint = hint } };
        Assert.Equal(2, options.Pages((int)(1400 * scale), scale));
        Assert.Equal(1, options.Pages((int)(700 * scale), scale));
        using var engine = new TextEngine(options, scale);
        using var prefs = engine.Parameters(0);
        Assert.Equal(hint, prefs.GridFitMode);
        const string text = "한글과 漢字, 🧑‍💻 마지막 우편 열차가 도착했다. 한 문장이 이어집니다.";
        using var layout = engine.Layout(text, 210 * scale);
        Assert.True(layout.LineMetrics.Length >= 2);
        Assert.Equal(text.Length, layout.LineMetrics.Sum(l => (int)l.Length));
        var hit = layout.HitTestTextPosition(2, false);
        Assert.Equal(2U, layout.HitTestPoint(hit.Left + 1, hit.Top + 1, out _, out _).TextPosition);
        using var image = new Bitmap(500, 450, PixelFormat.Format32bppRgb);
        engine.Paint(image, 0, target => engine.Draw(target, layout, 0, 0, options.Ink));
        var bg = image.GetPixel(490, 440);
        Assert.Equal(options.ColorOf(options.Paper).ToArgb(), bg.ToArgb());
        Assert.Contains(Enumerable.Range(0, 80), y => Enumerable.Range(0, 120).Any(x => image.GetPixel(x, y) != bg));
    }
}

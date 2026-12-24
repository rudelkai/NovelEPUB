using System.Numerics;
using System.Runtime.InteropServices;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using D2 = Vortice.Direct2D1;
using DW = Vortice.DirectWrite;
using Color = System.Drawing.Color;

namespace NovelEpub.WinForms;

// One factory per layout worker or UI renderer. No device resources cross threads.
internal sealed partial class TextEngine : IDisposable
{
    private readonly IDWriteFactory5 factory = DWrite.DWriteCreateFactory<IDWriteFactory5>();
    private readonly IDWriteFontCollection fonts;
    internal ReaderOptions Options { get; }
    internal float Em { get; }
    internal string Face { get; private set; }
    internal static readonly string[] KoreanFaces = ["Noto Serif KR", "바탕", "Batang", "맑은 고딕", "Malgun Gothic"];

    internal TextEngine(ReaderOptions settings, float scale, NovelEpub.Core.Reading.ReadingDocument? book = null)
    {
        Options = settings;
        Em = settings.Em(scale);
        fonts = OpenCollection(book);
        Face = Resolve(settings.Font);
        if (Face != settings.Font) FontNotice ??= $"요청한 글꼴 대신 {Face} 사용 중";
        InspectFace();
    }

    private string Resolve(string name)
    {
        if (!string.IsNullOrWhiteSpace(name) && fonts.FindFamilyName(name, out _)) return name;
        if (name == KoreanFaces[0])
            foreach (var serif in KoreanFaces.Take(3))
                if (fonts.FindFamilyName(serif, out _)) return serif;
        if (!string.IsNullOrWhiteSpace(Options.Fallback) && fonts.FindFamilyName(Options.Fallback, out _)) return Options.Fallback;
        return KoreanFaces.FirstOrDefault(f => fonts.FindFamilyName(f, out _)) ?? "Segoe UI";
    }

    internal IDWriteTextLayout Layout(string text, float width, bool heading = false, bool first = true, float indent = 0)
    {
        var o = Options;
        float size = heading ? Em * o.TitleScale : Em;
        string family = heading && o.TitleFont.Length > 0 ? Resolve(o.TitleFont) : Face;
        using var format = factory.CreateTextFormat(family, fonts, (FontWeight)(heading ? Math.Max(600, o.Weight) : o.Weight),
            o.Italic ? DW.FontStyle.Italic : DW.FontStyle.Normal, FontStretch.Normal, size, "ko-KR");
        format.TextAlignment = o.Align;
        format.WordWrapping = o.Kinsoku ? WordWrapping.Wrap : WordWrapping.Character;
        float height = Math.Max(1f, o.Leading) * size;
        format.SetLineSpacing(LineSpacingMethod.Uniform, height, height / 2 + size * .35f);
        var layout = factory.CreateTextLayout(text, format, Math.Max(1, width), 1000000);
        try
        {
            var all = new TextRange(0, (uint)text.Length);
            using var advanced = layout.QueryInterface<IDWriteTextLayout1>();
            if (o.Tracking != 0)
                advanced.SetCharacterSpacing(0, o.Tracking * size, 0, all);
            if (o.Indent > 0) indent = o.Indent;
            if (!heading && first && indent > 0 && text.Length > 0)
                advanced.SetCharacterSpacing(indent * size, o.Tracking * size, 0, new(0, 1));
            if (o.WordSpace != 0)
                for (int i = 0; i < text.Length; i++)
                    if (text[i] == ' ') advanced.SetCharacterSpacing(0, (o.Tracking + o.WordSpace) * size, 0, new((uint)i, 1));
            advanced.SetPairKerning(o.Kerning, all);
            if (!o.Ligatures)
            {
                using var feature = factory.CreateTypography();
                feature.AddFontFeature(new FontFeature { NameTag = FontFeatureTag.StandardLigatures, Parameter = 0 });
                layout.SetTypography(feature, all);
            }
            if (o.Latin.Length > 0)
                for (int i = 0; i < text.Length; i++)
                {
                    if (!char.IsAsciiLetterOrDigit(text[i])) continue;
                    int start = i;
                    while (i + 1 < text.Length && char.IsAsciiLetterOrDigit(text[i + 1])) i++;
                    layout.SetFontFamilyName(o.Latin, new((uint)start, (uint)(i + 1 - start)));
                }
            ApplyFontDetails(layout, all, text, heading);
            return layout;
        }
        catch { layout.Dispose(); throw; }
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    internal DisplayTuning MonitorDefaults(nint window)
    {
        using var p = factory.CreateMonitorRenderingParams(MonitorFromWindow(window, 2));
        using var extra = p.QueryInterface<IDWriteRenderingParams1>();
        return new()
        {
            Gamma = p.Gamma,
            Contrast = p.EnhancedContrast,
            GrayContrast = extra.GrayscaleEnhancedContrast,
            ClearType = p.ClearTypeLevel,
            Pixels = p.PixelGeometry,
            Rendering = p.RenderingMode
        };
    }

    internal IDWriteRenderingParams2 Parameters(nint window)
    {
        var o = Options.Display;
        var defaults = MonitorDefaults(window);
        var mode = o.Smoothing == D2.TextAntialiasMode.Aliased ? RenderingMode.Aliased :
            o.Rendering != RenderingMode.Default ? o.Rendering :
            defaults.Rendering is RenderingMode.Natural or RenderingMode.GdiClassic or RenderingMode.GdiNatural
                ? defaults.Rendering : RenderingMode.NaturalSymmetric;
        return ((IDWriteFactory2)factory).CreateCustomRenderingParams(o.Gamma ?? defaults.Gamma!.Value,
            o.Contrast ?? defaults.Contrast!.Value, o.GrayContrast ?? defaults.GrayContrast!.Value,
            o.ClearType ?? defaults.ClearType!.Value, o.Pixels ?? defaults.Pixels!.Value, mode, o.Hint);
    }

    internal D2.TextAntialiasMode EffectiveSmoothing(nint window)
    {
        var mode = Options.Display.Smoothing;
        if (mode is D2.TextAntialiasMode.Grayscale or D2.TextAntialiasMode.Aliased) return mode;
        if ((Options.Display.Pixels ?? MonitorDefaults(window).Pixels) == PixelGeometry.Flat) return D2.TextAntialiasMode.Grayscale;
        return mode;
    }

    internal static Color4 Rgb(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, 1f);

    internal void Paint(Bitmap bitmap, nint window, Action<ID2D1DCRenderTarget> draw)
    {
        using var d2 = D2D1.D2D1CreateFactory<ID2D1Factory>();
        using var target = d2.CreateDCRenderTarget(new RenderTargetProperties(new Vortice.DCommon.PixelFormat(
            Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore)));
        using var parameters = Parameters(window);
        using var g = Graphics.FromImage(bitmap);
        var dc = g.GetHdc();
        try
        {
            target.BindDC(dc, new RawRect(0, 0, bitmap.Width, bitmap.Height));
            target.Dpi = new(96, 96);
            target.TextAntialiasMode = EffectiveSmoothing(window);
            target.TextRenderingParams = parameters;
            target.BeginDraw();
            target.Clear(Rgb(Options.ColorOf(Options.Paper)));
            draw(target);
            target.EndDraw().CheckError();
        }
        finally { g.ReleaseHdc(dc); }
    }

    internal void Draw(ID2D1DCRenderTarget target, IDWriteTextLayout layout, float x, float y, string ink)
    {
        using var brush = target.CreateSolidColorBrush(Rgb(Options.ColorOf(ink)));
        target.DrawTextLayout(new Vector2(x, y), layout, brush, Options.Display.Snap ? DrawTextOptions.None : DrawTextOptions.NoSnap);
    }

    public void Dispose()
    {
        mainFont?.Dispose();
        fonts.Dispose();
        if (loader != null) { factory.UnregisterFontFileLoader(loader); loader.Dispose(); }
        factory.Dispose();
    }
}

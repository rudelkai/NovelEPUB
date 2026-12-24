using Vortice.DirectWrite;
using AA = Vortice.Direct2D1.TextAntialiasMode;

namespace NovelEpub.WinForms;

internal enum PageMode { Auto, Single, Double }
internal enum TurnEffect { Slide, Cover, Fade, Paper, None }
internal enum BookDirection { Auto, Left, Right }

internal sealed record DisplayTuning
{
    public GridFitMode Hint { get; init; }
    public AA Smoothing { get; init; }
    public RenderingMode Rendering { get; init; }
    public PixelGeometry? Pixels { get; init; }
    public float? Gamma { get; init; }
    public float? Contrast { get; init; }
    public float? GrayContrast { get; init; }
    public float? ClearType { get; init; }
    public bool Snap { get; init; } = true;

    internal bool Valid() => Enum.IsDefined(Hint) && Enum.IsDefined(Smoothing) &&
        Rendering is RenderingMode.Default or RenderingMode.Natural or RenderingMode.NaturalSymmetric or
            RenderingMode.GdiClassic or RenderingMode.GdiNatural &&
        (Pixels == null || Enum.IsDefined(Pixels.Value)) && Gamma is null or >= .1f and <= 5 &&
        Contrast is null or >= 0 and <= 10 && GrayContrast is null or >= 0 and <= 10 &&
        ClearType is null or >= 0 and <= 1;
}

internal sealed record ReaderOptions
{
    public PageMode Mode { get; init; }
    public BookDirection Direction { get; init; }
    public bool OneAtTime { get; init; }
    public bool ShowCover { get; init; } = true;
    public bool Header { get; init; } = true;
    public bool Footer { get; init; } = true;
    public bool Progress { get; init; } = true;
    public bool Divider { get; init; } = true;
    public bool Mirror { get; init; } = true;
    public int Left { get; init; } = 40;
    public int Right { get; init; } = 40;
    public int Top { get; init; } = 32;
    public int Bottom { get; init; } = 28;
    public int Gutter { get; init; } = 48;
    public int MaxEm { get; init; } = 36;
    public string Font { get; init; } = "Noto Serif KR";
    public string TitleFont { get; init; } = "";
    public string Latin { get; init; } = "";
    public string Fallback { get; init; } = "맑은 고딕";
    public string FontFile { get; init; } = "";
    public float Size { get; init; } = 15;
    public float TitleScale { get; init; } = 1.35f;
    public int Weight { get; init; } = 400;
    public bool Italic { get; init; }
    public float WidthAxis { get; init; } = 100;
    public float OpticalSize { get; init; }
    public float Tracking { get; init; }
    public float WordSpace { get; init; }
    public float Leading { get; init; } = 1.65f;
    public float Before { get; init; }
    public float After { get; init; }
    public float Indent { get; init; }
    public bool Kerning { get; init; } = true;
    public bool Ligatures { get; init; } = true;
    public bool KeepSpaces { get; init; } = true;
    public bool KeepBlank { get; init; } = true;
    public bool ByWord { get; init; } = true;
    public bool Kinsoku { get; init; } = true;
    public bool KeepHeading { get; init; } = true;
    public TextAlignment Align { get; init; }
    public bool Publisher { get; init; } = true;
    public bool BookFonts { get; init; }
    public PaperTemplate Template { get; init; }
    public string Paper { get; init; } = "#FFFCF3";
    public string Ink { get; init; } = "#362F29";
    public string Heading { get; init; } = "#874923";
    public string Link { get; init; } = "#246585";
    public string Selection { get; init; } = "#A2CEE5";
    public int Brightness { get; init; } = 100;
    public TurnEffect Effect { get; init; }
    public int Duration { get; init; } = 180;
    public DisplayTuning Display { get; init; } = new();

    internal bool Valid()
    {
        return Enum.IsDefined(Mode) && Enum.IsDefined(Direction) && Enum.IsDefined(Effect) && Enum.IsDefined(Align)
            && Size is >= 8 and <= 48 && Weight is >= 100 and <= 900 && Leading is >= 1 and <= 2.5f && TitleScale is >= 1 and <= 2.5f
            && WidthAxis is >= 10 and <= 300 && OpticalSize is >= 0 and <= 200 && WordSpace is >= -.1f and <= 1
            && Tracking is >= -.08f and <= .3f && Before is >= 0 and <= 4 && After is >= 0 and <= 4 && Indent is >= 0 and <= 5
            && Left is >= 0 and <= 200 && Right is >= 0 and <= 200 && Top is >= 0 and <= 160 && Bottom is >= 0 and <= 160
            && Gutter is >= 0 and <= 160 && MaxEm is >= 12 and <= 100 && Duration is >= 80 and <= 500
            && Font != null && TitleFont != null && Latin != null && Fallback != null && FontFile != null && Display?.Valid() == true
            && Enum.IsDefined(Template) && ReaderPalette.From(this).Valid();
    }

    internal float Em(float scale) => Math.Clamp(Size, 8, 48) * (96f / 72) * scale;
    internal Color ColorOf(string hex)
    {
        var c = ColorTranslator.FromHtml(hex);
        int Mix(int value) => Math.Clamp(value * Brightness / 100, 0, 255);
        return Color.FromArgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }

    internal int Pages(int width, float scale)
    {
        var available = width - (2 * (Left + Right) + Gutter) * scale;
        return Mode != PageMode.Single && available >= 2 * Em(scale) * (Mode == PageMode.Auto ? 24 : 14) ? 2 : 1;
    }
}

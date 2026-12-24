namespace NovelEpub.WinForms;

internal enum PaperTemplate { Paper, White, Night, HighContrast, User1, User2 }

internal sealed record ReaderPalette(string Paper, string Ink, string Heading, string Link, string Selection, int Brightness = 100)
{
    internal static ReaderPalette From(ReaderOptions options) =>
        new(options.Paper, options.Ink, options.Heading, options.Link, options.Selection, options.Brightness);

    internal static ReaderPalette? Original(PaperTemplate slot) => slot switch
    {
        PaperTemplate.Paper => From(new ReaderOptions()),
        PaperTemplate.White => new("#FFFFFF", "#202931", "#244358", "#166892", "#9CCDE1"),
        PaperTemplate.Night => new("#212B35", "#E0DFD8", "#F2C99E", "#8AD6F9", "#467FA6"),
        PaperTemplate.HighContrast => new("#000000", "#FFFFFF", "#FFFF00", "#00FFFF", "#3074C5"),
        _ => null
    };

    internal ReaderOptions Apply(ReaderOptions options, PaperTemplate slot) => options with
    {
        Template = slot,
        Paper = Paper, Ink = Ink, Heading = Heading, Link = Link, Selection = Selection, Brightness = Brightness
    };

    internal static bool Hex(string? value) => value is { Length: 7 } && value[0] == '#' &&
        value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    internal bool Valid() => Brightness is >= 40 and <= 130 && Hex(Paper) && Hex(Ink) &&
        Hex(Heading) && Hex(Link) && Hex(Selection);
}

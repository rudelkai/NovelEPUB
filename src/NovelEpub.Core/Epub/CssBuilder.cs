using NovelEpub.Core.Models;

namespace NovelEpub.Core.Epub;

internal static class CssBuilder
{
    internal static void Write(ZipPackageWriter package, ConversionOptions options)
    {
        using var stream = package.Open(EpubFormat.InPackage(EpubFormat.CssHref));
        Write(stream, options);
    }

    internal static void Write(Stream stream, ConversionOptions options, string? header = null)
    {
        var preset = options.Style;
        using var css = new StreamWriter(stream, EpubFormat.Utf8, leaveOpen: true) { NewLine = "\n" };
        if (header is not null)
            css.WriteLine(header);
        css.WriteLine("body { margin: 0; }");
        css.WriteLine("p { margin: 0; padding: 0; white-space: normal; word-break: normal; overflow-wrap: break-word; }");
        css.WriteLine("h1, h2 { margin: 0; padding: 0; text-indent: 0; font-size: 1em; line-height: inherit; }");
        decimal? lineHeight = options.LineHeight ?? (preset == StylePreset.KoreanNovel ? 1.25m : null);
        decimal? indent = options.ParagraphIndentEm ?? (preset == StylePreset.KoreanNovel ? 0.5m : null);
        if (lineHeight is { } height)
            css.WriteLine(FormattableString.Invariant($"body {{ line-height: {height:0.##}; }}"));
        if (indent is { } em)
            css.WriteLine(FormattableString.Invariant($"p {{ text-indent: {em:0.##}em; }}"));
        if (preset == StylePreset.PreserveWhitespace)
            css.WriteLine("p, h1, h2 { white-space: pre-wrap; }");
        css.WriteLine("p.blank-line { margin: 0; padding: 0; text-indent: 0; white-space: normal; }");
        css.WriteLine("p.continuation { text-indent: 0; }");
        if (preset == StylePreset.Custom)
            css.WriteLine(CustomStylesheet.GetEffectiveCss(options.CustomCss));
    }
}

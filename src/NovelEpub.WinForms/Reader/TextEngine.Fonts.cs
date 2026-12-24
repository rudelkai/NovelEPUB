using System.Runtime.InteropServices;
using NovelEpub.Core.Reading;
using Vortice.DirectWrite;
using DW = Vortice.DirectWrite;

namespace NovelEpub.WinForms;

internal sealed partial class TextEngine
{
    private IDWriteInMemoryFontFileLoader? loader;
    private IDWriteFont? mainFont;
    private readonly Dictionary<int, bool> missing = [];
    private readonly Dictionary<FontAxisTag, FontAxisRange> axes = [];
    internal IReadOnlyDictionary<FontAxisTag, FontAxisRange> Axes => axes;
    internal List<int> Weights { get; } = [];
    internal bool HasItalic { get; private set; }
    internal string? FontNotice { get; private set; }
    internal List<string> ExtraFaces { get; } = [];

    internal static string[] Families(string? path = null)
    {
        using var f = DWrite.DWriteCreateFactory<IDWriteFactory5>();
        if (string.IsNullOrWhiteSpace(path))
        {
            using var sys = ((IDWriteFactory)f).GetSystemFontCollection(false);
            return Names(sys);
        }
        using var builder = f.CreateFontSetBuilder();
        using var file = f.CreateFontFileReference(path);
        builder.AddFontFile(file);
        using var set = builder.CreateFontSet();
        using var fonts = f.CreateFontCollectionFromFontSet(set);
        return Names(fonts);
    }

    private static string[] Names(IDWriteFontCollection collection)
    {
        List<string> names = [];
        for (uint i = 0; i < collection.FontFamilyCount; i++)
        {
            using var family = collection.GetFontFamily(i);
            using var locales = family.FamilyNames;
            if (locales.Count > 0) names.Add(locales.GetString(0));
        }
        return names.Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private IDWriteFontCollection OpenCollection(ReadingDocument? book)
    {
        if (Options.FontFile.Length > 0 || Options.BookFonts && book?.IsEpub == true)
        {
            try
            {
                using var builder = factory.CreateFontSetBuilder();
                if (Options.FontFile.Length > 0)
                {
                    if (!File.Exists(Options.FontFile)) FontNotice = "글꼴 파일이 없어 설치 글꼴을 사용합니다.";
                    else
                    {
                        using var local = factory.CreateFontFileReference(Options.FontFile);
                        builder.AddFontFile(local);
                    }
                }
                if (Options.BookFonts && book?.IsEpub == true)
                {
                    var data = book.LoadEmbeddedFonts();
                    if (data.Count > 0)
                    {
                        loader = factory.CreateInMemoryFontFileLoader();
                        factory.RegisterFontFileLoader(loader);
                        foreach (byte[] bytes in data)
                        {
                            var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                            try
                            {
                                // A null owner asks DirectWrite to copy the bytes.
                                using var file = loader.CreateInMemoryFontFileReference(factory, pinned.AddrOfPinnedObject(), (uint)bytes.Length, null!);
                                builder.AddFontFile(file);
                            }
                            finally { pinned.Free(); }
                        }
                    }
                }
                using (var extra = builder.CreateFontSet())
                using (var collection = factory.CreateFontCollectionFromFontSet(extra))
                    ExtraFaces.AddRange(Names(collection));
                using var system = factory.SystemFontSet;
                builder.AddFontSet(system);
                using var all = builder.CreateFontSet();
                return factory.CreateFontCollectionFromFontSet(all);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or SharpGen.Runtime.SharpGenException or ArgumentException)
            { FontNotice = "추가 글꼴을 사용할 수 없어 설치 글꼴로 표시합니다."; }
        }
        return ((IDWriteFactory)factory).GetSystemFontCollection(false);
    }

    private void InspectFace()
    {
        if (!fonts.FindFamilyName(Face, out uint index)) return;
        using var family = fonts.GetFontFamily(index);
        for (uint i = 0; i < family.FontCount; i++)
        {
            using var font = family.GetFont(i);
            if (!Weights.Contains((int)font.Weight)) Weights.Add((int)font.Weight);
            HasItalic |= font.Style != DW.FontStyle.Normal;
        }
        Weights.Sort();
        mainFont = family.GetFirstMatchingFont((FontWeight)Options.Weight, FontStretch.Normal, DW.FontStyle.Normal);
        using var face = mainFont.CreateFontFace();
        using var advanced = face.QueryInterfaceOrNull<IDWriteFontFace5>();
        if (advanced == null || !advanced.HasVariations()) return;
        using var resource = advanced.FontResource;
        var ranges = new FontAxisRange[resource.FontAxisCount];
        resource.GetFontAxisRanges(ranges, (uint)ranges.Length);
        foreach (var range in ranges)
            if (range.MaxValue > range.MinValue) axes[range.AxisTag] = range;
        HasItalic |= axes.ContainsKey(FontAxisTag.Italic) || axes.ContainsKey(FontAxisTag.Slant);
    }

    private void ApplyFontDetails(IDWriteTextLayout layout, TextRange all, string text, bool heading)
    {
        if (axes.Count > 0)
        {
            List<FontAxisValue> values = [];
            void Set(FontAxisTag axis, float value)
            {
                if (axes.TryGetValue(axis, out var range)) values.Add(new() { AxisTag = axis, Value = Math.Clamp(value, range.MinValue, range.MaxValue) });
            }
            Set(FontAxisTag.Weight, heading ? Math.Max(600, Options.Weight) : Options.Weight);
            Set(FontAxisTag.Width, Options.WidthAxis);
            Set(FontAxisTag.OpticalSize, Options.OpticalSize > 0 ? Options.OpticalSize : Options.Size);
            using var variable = layout.QueryInterfaceOrNull<IDWriteTextLayout4>();
            if (values.Count > 0) variable?.SetFontAxisValues(values.ToArray(), (uint)values.Count, all);
        }
        if (Options.Fallback == "" || Options.Fallback == Face || mainFont == null || !fonts.FindFamilyName(Options.Fallback, out _)) return;
        int offset = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!missing.TryGetValue(rune.Value, out bool absent))
            {
                absent = !mainFont.HasCharacter((uint)rune.Value);
                if (missing.Count < 32768) missing[rune.Value] = absent;
            }
            if (absent && rune.Value >= 32 && rune.Value < 0x10000 && rune.Value != 0x200D)
                layout.SetFontFamilyName(Options.Fallback, new((uint)offset, (uint)rune.Utf16SequenceLength));
            offset += rune.Utf16SequenceLength;
        }
    }

    internal IDWriteTextLayout Styled(ReadingBlock block, string text, float width)
    {
        var result = CreateStyled(block, text, width);
        // DirectWrite allows breaks between Korean syllables. In word mode measure
        // the shaped clusters, then break at whitespace without shifting source offsets.
        if (!Options.ByWord || !text.Contains(' ') || result.Metrics.LineCount <= 1) return result;
        string wrapped;
        try { wrapped = WrapWords(text, result.ClusterMetrics, result.MaxWidth); }
        catch { result.Dispose(); throw; }
        if (ReferenceEquals(wrapped, text)) return result;
        result.Dispose();
        return CreateStyled(block, wrapped, width);
    }

    private static string WrapWords(string text, ClusterMetrics[] clusters, float width)
    {
        char[]? buffer = null;
        float used = 0, atSpace = 0;
        int offset = 0, space = -1;
        bool word = false;
        foreach (var cluster in clusters)
        {
            if (cluster.IsNewline)
            {
                used = 0; space = -1; word = false;
            }
            else
            {
                used += cluster.Width;
                if (cluster.Length == 1 && text[offset] == ' ')
                {
                    if (word) { space = offset; atSpace = used; }
                }
                else
                {
                    if (used > width + .01f && space >= 0)
                    {
                        buffer ??= text.ToCharArray();
                        buffer[space] = '\n';
                        used -= atSpace; space = -1;
                    }
                    // Oversized words still use native grapheme and punctuation breaks.
                    if (used > width + .01f) used = cluster.Width;
                    word = true;
                }
            }
            offset += cluster.Length;
        }
        return buffer == null ? text : new string(buffer);
    }

    private IDWriteTextLayout CreateStyled(ReadingBlock block, string text, float width)
    {
        var o = Options;
        var style = o.Publisher ? block.Style : null;
        float margin = Margin(block, width);
        var layout = Layout(text, Math.Max(1, width - 2 * margin), block.Heading, !block.Continued, style?.Indent ?? 0);
        if (style?.Align != null && o.Align == TextAlignment.Leading)
            layout.TextAlignment = style.Align switch
            {
                "center" => TextAlignment.Center,
                "right" => TextAlignment.Trailing,
                "justify" => TextAlignment.Justified,
                _ => TextAlignment.Leading
            };
        float maxScale = 1;
        bool ruby = false;
        foreach (var span in block.Runs)
        {
            if (span.Length <= 0 || span.Start + span.Length > text.Length) continue;
            var range = new TextRange((uint)span.Start, (uint)span.Length);
            if (span.Link != null || span.Underline) layout.SetUnderline(true, range);
            if (span.Bold) layout.SetFontWeight(FontWeight.Bold, range);
            if (span.Italic) layout.SetFontStyle(DW.FontStyle.Italic, range);
            if (span.Ruby != null) ruby = true;
            if (o.Publisher && span.Scale != 1)
            {
                maxScale = Math.Max(maxScale, span.Scale);
                layout.SetFontSize(Em * span.Scale, range);
            }
            if (o.BookFonts && span.Family is { } face && fonts.FindFamilyName(face, out _))
                layout.SetFontFamilyName(face, range);
        }
        if (maxScale > 1 || ruby)
        {
            float fs = Em * Math.Max(maxScale, block.Heading ? o.TitleScale : 1);
            float extra = ruby ? Em * .5f : 0;
            float h = fs * Math.Max(1f, o.Leading);
            layout.SetLineSpacing(LineSpacingMethod.Uniform, h + extra, h / 2 + fs * .35f + extra);
        }
        return layout;
    }
    internal float Margin(ReadingBlock b, float width) => Options.Publisher ? Math.Min(width * .2f, (b.Style?.Margin ?? 0) * Em) : 0;
}

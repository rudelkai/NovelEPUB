using NovelEpub.Core.Reading;
using Vortice.DirectWrite;

namespace NovelEpub.WinForms;

internal sealed record PageGeometry(RectangleF Area, int Count, float Gap, float Scale, float Left, float Right)
{
    public static PageGeometry Create(Size size, ReaderOptions o, float scale)
    {
        int n = o.Pages(size.Width, scale);
        float gap = n == 1 ? 0 : o.Gutter * scale;
        float width = (size.Width - gap) / n;
        float x = Math.Min(width / 5, o.Left * scale);
        float right = Math.Min(width / 5, o.Right * scale);
        float w = Math.Max(1, Math.Min(width - x - right, o.MaxEm * o.Em(scale)));
        float top = Math.Min(size.Height / 4, (o.Top + (o.Header ? 32 : 0)) * scale);
        float bottom = Math.Min(size.Height / 4, (o.Bottom + (o.Footer ? 24 : 0)) * scale);
        return new(new(x + (width - x - right - w) / 2, top, w, Math.Max(1, size.Height - top - bottom)), n, gap, scale, x, right);
    }

    internal RectangleF Column(int index, Size size, bool mirror)
    {
        var rect = Area;
        rect.X += index * ((size.Width + Gap) / Count + (mirror ? Right - Left : 0));
        return rect;
    }
}

internal readonly record struct Slice(int Block, int Offset, int End, float Skip, float Top, float Height);
internal sealed record ReaderPage(TextPoint Start, List<Slice> Pieces);

// The index stores a single source location per page. Only visible pages need the draw list.
internal sealed class Pagination(ReadingDocument document, PageGeometry geometry, TextEngine engine)
{
    private readonly Dictionary<string, LineMetrics[]> cache = new();
    private readonly ReaderOptions o = engine.Options;

    internal static string DisplayText(ReadingBlock b, ReaderOptions o)
    {
        if (o.KeepSpaces) return b.Text;
        // Keep the UTF-16 positions stable for selection, links and resume.
        var text = b.Text.ToCharArray();
        for (int i = 0; i < text.Length; i++)
            if (text[i] is ' ' or '\t' && (i == 0 || text[i - 1] is ' ' or '\u200B')) text[i] = '\u200B';
        return new(text);
    }

    internal IDWriteTextLayout Layout(ReadingBlock b) =>
        engine.Styled(b, DisplayText(b, o), geometry.Area.Width);

    private LineMetrics[] Measure(ReadingBlock b)
    {
        bool simple = !b.Heading && !b.Continued && b.Style == null && b.Runs.Length == 0 && b.Text.Length <= 256;
        if (simple && cache.TryGetValue(b.Text, out var lines)) return lines;
        using var layout = Layout(b);
        lines = layout.LineMetrics;
        if (simple && cache.Count < 2048) cache[b.Text] = lines;
        return lines;
    }

    // During a reflow the global page numbers may still be far behind the saved
    // location. Bound the look-behind by text and block count, even for empty lines.
    internal TextPoint? PreviousNear(TextPoint anchor, int step)
    {
        if (anchor == default || anchor.Block >= document.MainCount) return null;
        int first = anchor.Block, chars = 0;
        while (first > 0 && anchor.Block - first < 128 && chars < 8192)
            chars += document.Read(--first).Text.Length;
        var nearby = new Queue<TextPoint>();
        foreach (var page in Pages(new(first), false, default))
        {
            if (page.Start.CompareTo(anchor) >= 0) break;
            nearby.Enqueue(page.Start);
            if (nearby.Count > step) nearby.Dequeue();
        }
        return nearby.TryPeek(out var previous) ? previous : null;
    }

    internal IEnumerable<ReaderPage> Pages(TextPoint start, bool draw, CancellationToken token)
    {
        float y = 0, height = geometry.Area.Height;
        List<Slice> pieces = [];
        TextPoint? first = null;
        int end = document.SectionEnd(start.Block);
        for (int i = start.Block; i < end; i++)
        {
            token.ThrowIfCancellationRequested();
            var b = document.Read(i);
            if (b.Image != null)
            {
                if (first != null) yield return new(first.Value, pieces);
                yield return new(new(i), draw ? [new(i, 0, 0, 0, 0, height)] : []);
                y = 0; first = null; pieces = [];
                continue;
            }
            if (!o.KeepBlank && string.IsNullOrWhiteSpace(b.Text)) continue;
            var lines = Measure(b);
            int offset = 0;
            float skip = 0;
            // A page must lay out identically when started directly from its locator.
            // Paragraph spacing belongs between blocks, never above the first line on a page.
            if (first != null && !b.Continued)
                y += engine.Em * (o.Before + (b.Heading ? .65f : 0));
            int j = 0;
            while (j < lines.Length)
            {
                if (i == start.Block && offset + (int)lines[j].Length <= start.Offset && lines[j].Length > 0)
                {
                    skip += lines[j].Height;
                    offset += (int)lines[j++].Length;
                    continue;
                }
                float wanted = lines[j].Height;
                if (j == 0 && b.Heading && o.KeepHeading && lines.Length <= 4)
                    wanted = Math.Min(height, lines.Sum(l => l.Height) + engine.Em * (2 * o.Leading + o.After + .55f));
                if (first != null && y + wanted > height + .01f)
                {
                    yield return new(first.Value, pieces);
                    first = null; y = 0; pieces = [];
                }
                if (first == null && y + lines[j].Height > height) y = 0;
                first ??= new(i, offset);
                int from = offset;
                float top = y, clipped = skip;
                do
                {
                    y += lines[j].Height;
                    skip += lines[j].Height;
                    offset += (int)lines[j++].Length;
                } while (j < lines.Length && y + lines[j].Height <= height + .01f);
                if (draw) pieces.Add(new(i, from, offset, clipped, top, y - top));
            }
            y += engine.Em * (o.After + (b.Heading ? .55f : 0));
        }
        if (first != null) yield return new(first.Value, pieces);
    }
}

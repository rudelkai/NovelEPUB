using System.Globalization;
using System.Text.RegularExpressions;

namespace NovelEpub.Core.Reading;

// Deliberately small cascade for reflowable fiction. Never fetch URLs or run CSS expressions.
internal sealed class ReaderCss
{
    private readonly Dictionary<string, Dictionary<string, string>> rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> loaded = new(StringComparer.Ordinal);
    private int budget = 2 * 1024 * 1024;
    private static readonly Regex Comments = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.NonBacktracking);
    private static readonly Regex Blocks = new(@"([^{}]+)\{([^{}]*)\}", RegexOptions.NonBacktracking);
    internal void Include(string path, string text)
    {
        if (loaded.Add(path)) Add(text);
    }

    private static void Parse(string? style, Dictionary<string, string> fields)
    {
        if (string.IsNullOrWhiteSpace(style) || style.Length > 8192) return;
        foreach (var declaration in style.Split(';'))
        {
            int pos = declaration.IndexOf(':');
            if (pos <= 0 || pos > 40 || declaration.Length > 256) continue;
            fields[declaration[..pos].Trim()] = declaration[(pos + 1)..].Replace("!important", "").Trim();
        }
    }
    internal void Add(string css)
    {
        if (css.Length > budget) return;
        budget -= css.Length;
        foreach (Match block in Blocks.Matches(Comments.Replace(css, "")))
        {
            if (block.Groups[1].Length > 512 || block.Groups[2].Length > 8192) continue;
            foreach (string name in block.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries))
            {
                if (rules.Count >= 2048) return;
                if (name.Length == 0 || name.Length > 96 || name.Contains(' ') || name.StartsWith('@')) continue;
                if (!rules.TryGetValue(name, out var fields)) rules[name] = fields = new(StringComparer.OrdinalIgnoreCase);
                Parse(block.Groups[2].Value, fields);
            }
        }
    }
    private static float? Number(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        float scale = 1;
        if (value.EndsWith("em")) value = value[..^2];
        else if (value.EndsWith('%')) { value = value[..^1]; scale = .01f; }
        else if (value.EndsWith("px")) { value = value[..^2]; scale = .05f; }
        else if (value.EndsWith("pt")) { value = value[..^2]; scale = 1f / 15; }
        return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && float.IsFinite(n) ? n * scale : null;
    }

    internal Dictionary<string, string> Match(string tag, string[] classes, string? id, string? inline)
    {
        Dictionary<string, string> fields = new(StringComparer.OrdinalIgnoreCase);
        void Include(string name)
        {
            if (rules.TryGetValue(name, out var found)) foreach (var pair in found) fields[pair.Key] = pair.Value;
        }
        Include(tag);
        foreach (string name in classes.Take(24)) { Include("." + name); Include(tag + "." + name); }
        if (id != null) Include("#" + id);
        Parse(inline, fields);
        return fields;
    }

    internal static BlockStyle? Paragraph(Dictionary<string, string> fields, string? align)
    {
        string? Get(string key) => fields.GetValueOrDefault(key);
        float margin = Math.Clamp(Number(Get("margin-left") ?? Get("margin")) ?? 0, 0, 4);
        float indent = Math.Clamp(Number(Get("text-indent")) ?? 0, 0, 5);
        float? width = Number(Get("width") ?? Get("max-width"));
        align = Get("text-align") ?? align;
        return margin == 0 && indent == 0 && width == null && align == null ? null : new(align, margin, indent, width);
    }

    internal static TextRun Inline(TextRun inherited, Dictionary<string, string> fields)
    {
        if (fields.Count == 0) return inherited;
        string? font = fields.GetValueOrDefault("font-family")?.Split(',')[0].Trim(' ', '\'', '"');
        return inherited with
        {
            Bold = inherited.Bold || fields.GetValueOrDefault("font-weight") is "bold" or "700" or "800" or "900",
            Italic = inherited.Italic || fields.GetValueOrDefault("font-style") is "italic" or "oblique",
            Underline = inherited.Underline || fields.GetValueOrDefault("text-decoration") == "underline",
            Family = font ?? inherited.Family,
            Scale = Math.Clamp(inherited.Scale * (Number(fields.GetValueOrDefault("font-size")) ?? 1), .65f, 2.5f)
        };
    }
}

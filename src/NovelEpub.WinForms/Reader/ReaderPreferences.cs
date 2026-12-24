using System.Text.Json;
using System.Text.Json.Nodes;

namespace NovelEpub.WinForms;

internal sealed record ReaderPreferences
{
    public ReaderOptions Defaults { get; init; } = new();
    public bool External { get; init; }
    public WindowPlacement? Window { get; init; }
    public Dictionary<PaperTemplate, ReaderPalette> Palettes { get; init; } = [];
    public Dictionary<string, ReaderOptions> Presets { get; init; } = [];
    public string[] Favorites { get; init; } = [];
    public Dictionary<string, DisplayTuning> Monitors { get; init; } = [];

    public bool Equals(ReaderPreferences? other) => other != null && Defaults == other.Defaults && External == other.External && Window == other.Window &&
        Palettes.Count == other.Palettes.Count && Palettes.All(p => other.Palettes.GetValueOrDefault(p.Key) == p.Value) &&
        Favorites.SequenceEqual(other.Favorites) && Presets.Count == other.Presets.Count && Monitors.Count == other.Monitors.Count &&
        Presets.All(p => other.Presets.GetValueOrDefault(p.Key) == p.Value) &&
        Monitors.All(p => other.Monitors.GetValueOrDefault(p.Key) == p.Value);

    public override int GetHashCode() => HashCode.Combine(Defaults, External, Window, Palettes.Count, Favorites.Length, Presets.Count, Monitors.Count);

    internal bool Valid() => Defaults?.Valid() == true && Favorites != null && Favorites.All(x => x != null)
        && Palettes != null && Palettes.All(pair => Enum.IsDefined(pair.Key) && pair.Value?.Valid() == true)
        && Presets != null && Presets.Values.All(value => value?.Valid() == true)
        && Monitors != null && Monitors.Values.All(value => value?.Valid() == true);

    internal ReaderOptions Resolve(string? overrides, string monitor)
    {
        var baseline = Defaults with { Display = Monitors.GetValueOrDefault(monitor) ?? Defaults.Display };
        if (overrides is null) return baseline;
        try
        {
            var result = JsonSerializer.SerializeToNode(baseline)!.AsObject();
            if (JsonNode.Parse(overrides) is not JsonObject delta) return baseline;
            foreach (var entry in delta)
                if (entry.Key != nameof(ReaderOptions.Display) && result.ContainsKey(entry.Key) && entry.Value != null)
                    result[entry.Key] = entry.Value.DeepClone();
            var resolved = result.Deserialize<ReaderOptions>();
            return resolved?.Valid() == true ? resolved : baseline;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException) { return baseline; }
    }

    internal string Changes(ReaderOptions value)
    {
        var baseline = JsonSerializer.SerializeToNode(Defaults)!.AsObject();
        var changed = JsonSerializer.SerializeToNode(value)!.AsObject();
        // A book-specific palette needs all of its colors, even when some match the
        // current defaults. Otherwise switching the global template mixes two palettes.
        bool customPalette = value.Template != Defaults.Template || ReaderPalette.From(value) != ReaderPalette.From(Defaults);
        foreach (var pair in baseline)
        {
            if (customPalette && pair.Key is nameof(ReaderOptions.Template) or nameof(ReaderOptions.Paper)
                or nameof(ReaderOptions.Ink) or nameof(ReaderOptions.Heading) or nameof(ReaderOptions.Link)
                or nameof(ReaderOptions.Selection) or nameof(ReaderOptions.Brightness)) continue;
            if (pair.Key == nameof(ReaderOptions.Display) || JsonNode.DeepEquals(pair.Value, changed[pair.Key]))
                changed.Remove(pair.Key);
        }
        return changed.ToJsonString();
    }
}

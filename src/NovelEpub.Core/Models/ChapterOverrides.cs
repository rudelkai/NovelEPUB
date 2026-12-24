namespace NovelEpub.Core.Models;

public sealed class ChapterOverrides
{
    private readonly Dictionary<long, bool> decisions;

    public ChapterOverrides(IEnumerable<KeyValuePair<long, bool>> decisions)
    {
        this.decisions = new(decisions);
        if (this.decisions.Keys.Any(line => line < 1))
            throw new ArgumentException("챕터 줄 번호는 1 이상이어야 합니다.", nameof(decisions));
    }

    internal IEnumerable<KeyValuePair<long, bool>> Ordered => decisions.OrderBy(pair => pair.Key);

    internal bool? ForLine(long line) => decisions.TryGetValue(line, out bool value) ? value : null;
}

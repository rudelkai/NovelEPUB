using NovelEpub.Core.Reading;

namespace NovelEpub.WinForms;

internal sealed partial class ReaderCanvas
{
    private sealed record FrameKey(ReaderOptions Options, PageGeometry Geometry, Size Size, int Number, TextPoint Start);
    private sealed record ReadyFrame(Bitmap Image, string Text, List<Hit> Hits);
    private readonly Dictionary<FrameKey, ReadyFrame> prepared = [];
    private readonly SemaphoreSlim rendering = new(1);
    private CancellationTokenSource? preparation;

    private ReadyFrame? TakePrepared(FrameKey key)
    {
        lock (prepared)
            return prepared.Remove(key, out var frame) ? frame : null;
    }

    internal void ClearPrepared()
    {
        lock (prepared)
        {
            preparation?.Cancel();
            preparation = null;
            foreach (var frame in prepared.Values) frame.Image.Dispose();
            prepared.Clear();
        }
    }

    // Only bitmaps and plain hit bounds cross threads. Layouts for selection are
    // created lazily with the UI's DirectWrite factory, never with the worker's.
    internal Task Prepare(ReadingDocument book, ReaderOptions settings, PageGeometry geometry,
        bool rtl, string title, IReadOnlyList<(int Number, TextPoint Start)> neighbors)
    {
        ClearPrepared();
        var size = ClientSize;
        long bytes = (long)size.Width * size.Height * 4;
        if (bytes <= 0 || bytes > 32L * 1024 * 1024 || neighbors.Count == 0)
            return Task.CompletedTask;
        var window = Handle;
        var source = new CancellationTokenSource();
        var token = source.Token;
        lock (prepared) preparation = source;
        return Task.Run(async () =>
        {
            try
            {
                await rendering.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    using var worker = new TextEngine(settings, geometry.Scale, book);
                    var pager = new Pagination(book, geometry, worker);
                    foreach (var (number, start) in neighbors.Take(2))
                    {
                        token.ThrowIfCancellationRequested();
                        var key = new FrameKey(settings, geometry, size, number, start);
                        var data = pager.Pages(start, true, token).Take(geometry.Count).ToArray();
                        var ready = Render(book, worker, key, data, rtl, title, window, token);
                        lock (prepared)
                        {
                            if (token.IsCancellationRequested || !prepared.TryAdd(key, ready))
                                ready.Image.Dispose();
                        }
                    }
                }
                finally { rendering.Release(); }
            }
            // Optional speculative reads must never prevent a normal foreground turn.
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
            finally
            {
                lock (prepared)
                {
                    if (preparation == source) preparation = null;
                    source.Dispose();
                }
            }
        });
    }
}

using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

namespace NovelEpub.WinForms;

internal enum QueueState { Started, Progress, Finished, Skipped }

internal sealed record QueueUpdate(int Index, QueueState State, ConversionProgress? Progress = null,
    ConversionResult? Result = null, string? Detail = null);

internal static class ConversionQueue
{
    internal static async Task RunAsync(IReadOnlyList<ConversionJob> jobs, int parallelism,
        IProgress<QueueUpdate> updates, CancellationToken token)
    {
        var converter = new EpubConverter();
        await RunAsync(jobs.Count, parallelism, async slot =>
        {
            updates.Report(new(slot, QueueState.Started));
            try
            {
                var progress = new ItemProgress(slot, updates);
                var result = await converter.ConvertAsync(jobs[slot], progress, token).ConfigureAwait(false);
                updates.Report(new(slot, QueueState.Finished, Result: result));
            }
            catch (Exception ex)
            {
                updates.Report(new(slot, QueueState.Finished, Detail: ex.Message));
            }
        }, slot => updates.Report(new(slot, QueueState.Skipped, Detail: "취소 요청으로 변환을 시작하지 않았습니다.")),
            token).ConfigureAwait(false);
    }

    internal static async Task RunAsync(int count, int parallelism, Func<int, Task> runItem,
        Action<int> skipItem, CancellationToken token)
    {
        var started = new bool[count];
        int index = -1;

        async Task Worker()
        {
            while (!token.IsCancellationRequested)
            {
                int slot = Interlocked.Increment(ref index);
                if (slot >= count)
                    break;
                if (token.IsCancellationRequested)
                    break;
                started[slot] = true;
                await runItem(slot);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, Math.Min(parallelism, count)).Select(_ => Worker()))
            .ConfigureAwait(false);
        for (int slot = 0; slot < count; slot++)
        {
            if (!started[slot])
                skipItem(slot);
        }
    }

    private sealed class ItemProgress(int index, IProgress<QueueUpdate> updates) : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value) => updates.Report(new(index, QueueState.Progress, value));
    }
}

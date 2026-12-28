namespace QuotaLab.Modules.Benchmarks.Execution;

internal static class BenchmarkParallelism
{
    // Zero selects the whole round. Start work on the caller's context, including WPF dispatchers.
    internal static async Task RunRoundAsync<T>(IReadOnlyList<T> items, int parallelism,
        Func<T, Task> run, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(parallelism);
        token.ThrowIfCancellationRequested();
        var workers = parallelism == 0 ? items.Count : Math.Min(parallelism, items.Count);
        int next = -1, stopped = 0;
        await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Pump()));

        async Task Pump()
        {
            try
            {
                while (Volatile.Read(ref stopped) == 0)
                {
                    token.ThrowIfCancellationRequested();
                    var index = Interlocked.Increment(ref next);
                    if (index >= items.Count) return;
                    await run(items[index]);
                }
            }
            catch
            {
                // Drain executions already in progress without starting queued ones.
                Interlocked.Exchange(ref stopped, 1);
                throw;
            }
        }
    }
}

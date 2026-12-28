using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Modules.Benchmarks.Execution;

// A and C can share a reading through B even if A finishes before C starts.
// Close a group only when its last participant leaves the quota pool.
internal sealed class ParallelQuotaSession
{
    private readonly Dictionary<(ProviderKind, string), Group> active = new();

    internal Participant Enter(ProviderKind provider, string pool, QuotaSample? before)
    {
        var key = (provider, pool.ToLowerInvariant());
        lock (active)
        {
            if (!active.TryGetValue(key, out var group)) active.Add(key, group = new Group());
            group.Running++;
            group.Count++;
            group.Record(before);
            return new Participant(this, key, group, before);
        }
    }

    internal sealed class Group
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly List<QuotaSample> Probes = [];
        internal int Running, Count;
        internal bool Incomplete;
        internal DateTimeOffset? Start, End;

        internal void Record(QuotaSample? probe)
        {
            if (probe == null) Incomplete = true;
            else Probes.Add(probe);
        }

        internal (BenchmarkReading Short, BenchmarkReading Week) Measure(
            ProviderKind provider, string pool, BenchmarkRunHooks hooks)
        {
            if (Incomplete || pool is "" or ProviderKindExtensions.UnknownPool)
                return (BenchmarkReading.Unavailable, BenchmarkReading.Unavailable);
            var probes = Probes.OrderBy(p => p.At).ToArray();
            var first = probes[0];
            var last = probes[^1];
            var history = hooks.GetWindowSamples?.Invoke(provider, first.At, last.At);
            var samples = history == null ? probes : probes.Concat(history.Where(p => p.At > first.At && p.At < last.At))
                .OrderBy(p => p.At).ToArray();
            if (samples.Any(p => p.Provider != provider || !p.AccountComparable ||
                p.AccountScope != first.AccountScope || p.Quota.Text("source") != first.Quota.Text("source") ||
                p.Quota.Text("plan") != first.Quota.Text("plan")))
                return (BenchmarkReading.Unavailable, BenchmarkReading.Unavailable);

            var readings = BenchmarkQuota.Measure(first, last, pool,
                hooks.HasConcurrentActivity(provider, pool, first.At, last.At), samples, Start, End);
            return (Validate(readings.Short, 300), Validate(readings.Week, 10080));

            BenchmarkReading Validate(BenchmarkReading reading, int minutes)
            {
                if (!reading.ObservedDrop.HasValue) return reading;
                double previous = 0;
                foreach (var probe in samples)
                {
                    var window = probe.Window(minutes, pool);
                    if (window.Number("usedPercent") is not { } used || used < previous ||
                        (used > 0 && window.Date("resetsAt") is { } reset && reading.Reset is { } expected &&
                         (reset - expected).Duration() > TimeSpan.FromSeconds(5)))
                        return BenchmarkReading.Unavailable;
                    previous = used;
                }
                return reading;
            }
        }
    }

    internal sealed class Participant(ParallelQuotaSession session, (ProviderKind Provider, string Pool) key,
        Group group, QuotaSample? before) : IDisposable
    {
        private bool closed;

        internal (BenchmarkReading Short, BenchmarkReading Week) Finish(QuotaSample? after,
            BenchmarkRunHooks hooks, DateTimeOffset? sent = null, DateTimeOffset? ended = null)
        {
            bool last;
            lock (session.active)
            {
                ObjectDisposedException.ThrowIf(closed, this);
                group.Record(after);
                if (group.Start == null || sent < group.Start) group.Start = sent;
                if (group.End == null || ended > group.End) group.End = ended;
                last = Leave();
            }
            // Hooks can dispatch to the UI thread. Never call them under the registry lock.
            if (last && group.Count == 1)
                return BenchmarkExecutionService.MeasureQuota(before, after, key.Pool, hooks, sent, ended);

            var total = last ? group.Measure(key.Provider, key.Pool, hooks) : default;
            return (Shared(total.Short, 300), Shared(total.Week, 10080));

            BenchmarkReading Shared(BenchmarkReading? reading, int minutes)
            {
                if (reading?.ObservedDrop == null &&
                    before?.Window(minutes, key.Pool).Number("usedPercent") == null &&
                    after?.Window(minutes, key.Pool).Number("usedPercent") == null)
                    return BenchmarkReading.Unavailable;

                // Store the total once. An individual drop must never enter rankings or estimates of future runs.
                return new BenchmarkReading("shared", null, reading?.Before, reading?.After, reading?.Reset)
                {
                    Shared = new(group.Id, last ? group.Count : 0, reading?.ObservedDrop)
                };
            }
        }

        private bool Leave()
        {
            closed = true;
            if (--group.Running != 0) return false;
            session.active.Remove(key);
            return true;
        }

        public void Dispose()
        {
            lock (session.active)
            {
                if (closed) return;
                group.Incomplete = true;
                Leave();
            }
        }
    }
}

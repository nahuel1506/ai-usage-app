using System.Diagnostics;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

internal static class WindowHistoryChecks
{
    internal static void Run()
    {
        var account = new string('a', 64);
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var runs = Enumerable.Range(0, 1200).Select(i =>
        {
            var time = start.AddHours(i * 5);
            var drop = new BenchmarkReading("observed", 2, time, time.AddMinutes(2), time.AddHours(5));
            return new BenchmarkRun("sample", true, new(time, time.AddMinutes(2), "Antigravity", "test", "gemini",
                "example", "medium", 120000, 1, drop, BenchmarkReading.Unavailable, "Suite"), Origin: BenchmarkRun.Suite, AccountKey: account);
        }).ToArray();
        foreach (var plan in new[] { "Solo semanal", "5 h + semanal" })
        {
            var weekly = plan == "Solo semanal";
            var first = runs[0];
            var agy = first with { Attempt = first.Attempt with { Plan = plan, Week = first.Attempt.Short } };
            var agyLookup = new WindowBenchmarkLookup([agy], account);
            if (agyLookup.Match(ProviderKind.Antigravity, "gemini", start, start.AddHours(5), start.AddHours(5),
                    weekly, "Antigravity").AttributedDropPp != 2)
                throw new Exception("El nombre del proveedor se confundió con el plan de Antigravity.");
        }
        var lookup = new WindowBenchmarkLookup(runs, account);
        WindowBenchmarkSummary Read(int i, bool reuse, string pool = "gemini", bool week = false)
        {
            var t = start.AddHours(i * 5);
            return reuse ? lookup.Match(ProviderKind.Antigravity, pool, t, t.AddHours(5), t.AddHours(5), week)
                : BenchmarkWindowMatcher.MatchForWindow(runs, ProviderKind.Antigravity, pool, t, t.AddHours(5), t.AddHours(5), week, account);
        }
        if (Read(1, true).AttributedDropPp != 2 || Read(1, true, "claude_gpt").Runs.Length != 0 ||
            Read(1, true, week: true).AttributedDropPp != 0 || Read(2, true).Runs.Single().Run != runs[2])
            throw new Exception("Se mezclaron ventanas, grupos o límites de cuota.");
        lookup = new WindowBenchmarkLookup([], account);
        if (Read(1, true).Runs.Length != 0) throw new Exception("Persistió una medición después de vaciar el historial.");
        if (Environment.GetEnvironmentVariable("QUOTALAB_PROFILE_CHECKS") != "1") return;
        lookup = new WindowBenchmarkLookup(runs, account);
        foreach (var reuse in new[] { false, true })
        {
            var watch = Stopwatch.StartNew();
            double sum = 0;
            for (var j = 0; j < 50; j++)
            for (var i = 0; i < 28; i++) sum += Read(i, reuse).AttributedDropPp;
            if (sum != 2800) throw new Exception("Resultado inconsistente del historial simulado.");
            Console.WriteLine($"1.200 corridas × 28 ventanas × 50 dibujos · reutilización {reuse} · {watch.Elapsed.TotalMilliseconds:F2} ms");
        }
    }
}

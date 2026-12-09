using System.Diagnostics;
using System.Text.Json;
using QuotaLab;
using static ShellChecks;

// Run once per process. Don't show the window: Loaded would connect the collectors.
internal static class PerformanceChecks
{
    public static void Run()
    {
        Program.LoadThemes();
        using var process = Process.GetCurrentProcess();
        var window = default(MainWindow)!;
        var overview = Measure(() => window = new MainWindow());
        var firstVisit = Measure(() => Navigate(window, "BenchmarksNav"));
        Navigate(window, "OverviewNav");
        var returnVisit = Measure(() => Navigate(window, "BenchmarksNav"));
        window.Close();
        Console.WriteLine(JsonSerializer.Serialize(new { overview, firstVisit, returnVisit }));

        object Measure(Action action)
        {
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            var allocated = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            action();
            var elapsed = Stopwatch.GetElapsedTime(start);
            var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
            process.Refresh();
            return new
            {
                ms = elapsed.TotalMilliseconds,
                cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds,
                allocatedBytes = bytes,
                privateBytes = process.PrivateMemorySize64,
                workingSetBytes = process.WorkingSet64
            };
        }
    }
}

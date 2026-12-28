using System.IO;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Benchmarks;

namespace QuotaLab;

/// <summary>
/// Live benchmark progress strip, per-trial and global pause flags, elapsed clock, and buffered log UI.
/// </summary>
public partial class MainWindow
{
    private System.Windows.Threading.DispatcherTimer? benchmarkLogFlushTimer;
    private bool benchmarkLogDirty;
    private string? benchmarkLastFailure;
    private DateTimeOffset benchmarkLastSignal;

    private void RenderLiveProgressStrip()
    {
        if (RunUi.BenchmarkLiveProgressPanel is null) return;
        var total = Math.Max(1, benchmarkTotalPlanned);
        var done = Volatile.Read(ref benchmarkDoneCount);
        var passed = Volatile.Read(ref benchmarkPassedCount);
        var failed = Volatile.Read(ref benchmarkFailedCount);

        RunUi.BenchmarkRunProgress.IsIndeterminate = benchmarkSuiteRunning && done == 0;
        if (!RunUi.BenchmarkRunProgress.IsIndeterminate)
            Motion.AnimateProgress(RunUi.BenchmarkRunProgress, done * 100.0 / total);

        var pendingOnly = liveTrialTrackers.Any(t => t.State == "running" && !t.SupportsMidRunPause);
        RunUi.BenchmarkLiveHeadline.Text = !benchmarkSuiteRunning
            ? done == total ? "Prueba finalizada" : "Prueba interrumpida"
            : benchmarkAllPaused
                ? $"{(pendingOnly ? "Pendientes en pausa" : "En pausa")} · {done} de {total} completadas"
                : $"En ejecución · {done} de {total} completadas";
        if (RunUi.BenchmarkLivePassed is not null)
        {
            RunUi.BenchmarkLivePassed.Text = $"Aprobadas {passed}";
            RunUi.BenchmarkLivePassed.SetResourceReference(TextBlock.ForegroundProperty, passed > 0 ? "AccentSuccess" : "TextMuted");
        }
        if (RunUi.BenchmarkLiveFailed is not null)
        {
            RunUi.BenchmarkLiveFailed.Text = $"Fallidas {failed}";
            RunUi.BenchmarkLiveFailed.SetResourceReference(TextBlock.ForegroundProperty, failed > 0 ? "AccentDanger" : "TextMuted");
        }

        if (RunUi.BenchmarkPauseAllButton is not null)
        {
            RunUi.BenchmarkPauseAllButton.Content = benchmarkAllPaused ? "Reanudar todo"
                : pendingOnly ? "Pausar pendientes" : "Pausar todo";
            RunUi.BenchmarkPauseAllButton.SetResourceReference(Ui.HeaderIconProperty, benchmarkAllPaused ? "IconPlayGeo" : "IconPauseGeo");
            RunUi.BenchmarkPauseAllButton.Style = Ui.FindStyle(benchmarkAllPaused ? "SuccessButton" : "WarningButton");
            RunUi.BenchmarkPauseAllButton.ToolTip = benchmarkAllPaused
                ? "Reanuda todas las corridas pausadas desde el estado guardado en disco."
                : pendingOnly ? "Las corridas activas en Docker seguirán hasta terminar. Las pendientes esperarán hasta reanudar."
                : "Pausa las corridas en curso guardando el avance en disco, y detiene el inicio de las pendientes hasta reanudar.";
        }

        if (benchmarkSuiteRunning) RunUi.RenderTracking(liveTrialTrackers, benchmarkAllPaused);
    }

    private static void SyncTrialPauseFlag(LiveTrialTracker tracker, bool shouldPause)
    {
        var path = tracker.PauseFlagPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (shouldPause)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (!File.Exists(path)) File.WriteAllText(path, "paused");
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void TogglePauseAllBenchmarks(object sender, RoutedEventArgs e)
    {
        if (!benchmarkSuiteRunning || stopBenchmarkSuite) return;
        benchmarkAllPaused = !benchmarkAllPaused;
        foreach (var t in liveTrialTrackers)
        {
            if (!t.CanPause) continue;
            t.PausedByUser = benchmarkAllPaused;
            SyncTrialPauseFlag(t, benchmarkAllPaused);
            if (benchmarkAllPaused && t.State == "running") t.State = "paused";
            else if (!benchmarkAllPaused && t.State == "paused") t.State = "running";
        }
        AppendBenchmarkLog(!benchmarkAllPaused ? "[PAUSA] Reanudando todas las corridas pausadas…"
            : liveTrialTrackers.Any(t => t.State == "running" && !t.SupportsMidRunPause)
                ? "[PAUSA] Las corridas en Docker siguen en curso. Las pendientes esperarán hasta reanudar."
                : "[PAUSA] Se solicitó pausar todas las corridas (el avance en disco se conserva).");
        RenderLiveProgressStrip();
    }

    private void ToggleSingleTrialPause(LiveTrialTracker tracker)
    {
        if (!benchmarkSuiteRunning || stopBenchmarkSuite || !tracker.CanPause) return;
        var nextPaused = !(tracker.PausedByUser || benchmarkAllPaused);
        if (!nextPaused) benchmarkAllPaused = false;
        tracker.PausedByUser = nextPaused;
        SyncTrialPauseFlag(tracker, nextPaused);
        if (nextPaused && tracker.State == "running") tracker.State = "paused";
        else if (!nextPaused && tracker.State == "paused") tracker.State = "running";
        AppendBenchmarkLog(
            nextPaused
                ? $"[PAUSA] Pausa solicitada para {tracker.Letter} · {tracker.Model} ({tracker.Effort})."
                : $"[PAUSA] Reanudando {tracker.Letter} · {tracker.Model} ({tracker.Effort})…",
            $"[{tracker.Letter}]");
        RenderLiveProgressStrip();
    }

    private async Task WaitWhileTrialPausedAsync(LiveTrialTracker tracker, string stepTag, CancellationToken token)
    {
        if (!benchmarkAllPaused && !tracker.PausedByUser) return;
        await Dispatcher.InvokeAsync(RenderLiveProgressStrip);
        SetBenchmarkLivePhase($"[PAUSA] En pausa ({stepTag}) · esperando reanudación…");
        while ((benchmarkAllPaused || tracker.PausedByUser) && !stopBenchmarkSuite && !token.IsCancellationRequested)
            await Task.Delay(350, token).ConfigureAwait(false);
    }

    private void StartBenchmarkClock(string initialPhase)
    {
        benchmarkRunStartedAt = DateTimeOffset.UtcNow;
        benchmarkLastSignal = benchmarkRunStartedAt;
        benchmarkLivePhase = initialPhase;
        benchmarkElapsedTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        benchmarkElapsedTimer.Tick -= UpdateBenchmarkClockTick;
        benchmarkElapsedTimer.Tick += UpdateBenchmarkClockTick;
        benchmarkElapsedTimer.Start();
        UpdateBenchmarkClockTick(null, EventArgs.Empty);
    }

    private void StopBenchmarkClock() => benchmarkElapsedTimer?.Stop();

    private void SetBenchmarkLivePhase(string phase)
    {
        benchmarkLivePhase = phase;
        Dispatcher.InvokeAsync(() => UpdateBenchmarkClockTick(null, EventArgs.Empty));
    }

    private void UpdateBenchmarkClockTick(object? sender, EventArgs e)
    {
        if (!benchmarkSuiteRunning) return;
        var elapsed = DateTimeOffset.UtcNow - benchmarkRunStartedAt;
        var time = elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : elapsed.ToString(@"mm\:ss");
        if (RunUi.BenchmarkLiveClock is not null) RunUi.BenchmarkLiveClock.Text = time;
        RunUi.BenchmarkRunStatus.Text = benchmarkLivePhase;
        var quietFor = DateTimeOffset.UtcNow - benchmarkLastSignal;
        var waiting = quotaWaits.Count > 0;
        var stale = quietFor >= TimeSpan.FromMinutes(2) && !benchmarkAllPaused && !waiting && !stopBenchmarkSuite;
        RunUi.BenchmarkSignal.Text = waiting
            ? quotaWaits.Count == 1 ? "1 grupo en pausa por cuota" : $"{quotaWaits.Count} grupos en pausa por cuota"
            : stale ? $"Sin señal nueva desde las {benchmarkLastSignal.ToLocalTime():HH:mm:ss} · revisá el registro"
            : $"Última señal · {benchmarkLastSignal.ToLocalTime():HH:mm:ss}";
        RunUi.BenchmarkSignal.SetResourceReference(TextBlock.ForegroundProperty, stale ? "AccentAmber" : "TextMuted");
    }

    private void FlushBenchmarkLogUi()
    {
        benchmarkLogFlushTimer?.Stop();
        if (!benchmarkLogDirty || RunUi.BenchmarkLogBox is null) return;
        if (!RunUi.BenchmarkLogBox.IsVisible) return;
        benchmarkLogDirty = false;
        var log = RunUi.BenchmarkLogBox;
        var text = string.Join("\n", benchmarkLogLines);
        if (!benchmarkSuiteRunning && benchmarkLastFailure is { } failure)
        {
            // Conservar el fallo si las corridas siguientes ya desplazaron esa línea del registro en vivo.
            if (!benchmarkLogLines.Contains(failure)) text = $"{failure}\n…\n{text}";
            log.Text = text;
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (benchmarkSuiteRunning || !log.IsVisible || log.Text.Length == 0) return;
                var offset = log.Text.LastIndexOf(failure, StringComparison.Ordinal);
                if (offset >= 0) log.ScrollToLine(Math.Max(0, log.GetLineIndexFromCharacterIndex(offset) - 1));
            }, System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        log.Text = text;
        log.ScrollToEnd();
    }

    private void AppendBenchmarkLog(string line, string? prefix = null) => QueueBenchmarkLog(line, prefix);

    private void QueueBenchmarkLog(string line, string? prefix = null, bool failure = false)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var trimmed = line.TrimEnd();
        var isPhase = trimmed.StartsWith("[FASE]", StringComparison.Ordinal)
            || trimmed.StartsWith("[PASO", StringComparison.Ordinal)
            || trimmed.StartsWith("[TURNO", StringComparison.Ordinal)
            || trimmed.StartsWith("[EVAL]", StringComparison.Ordinal)
            || trimmed.StartsWith("[SKILL]", StringComparison.Ordinal)
            || trimmed.StartsWith("[PAUSA]", StringComparison.Ordinal)
            || trimmed.StartsWith("[CUOTA]", StringComparison.Ordinal);
        var display = string.IsNullOrEmpty(prefix) ? trimmed : $"{prefix} {trimmed}";
        if (isPhase) benchmarkLivePhase = display;
        var stamped = $"[{DateTime.Now:HH:mm:ss}] {display}";
        Dispatcher.InvokeAsync(() =>
        {
            benchmarkLastSignal = DateTimeOffset.UtcNow;
            if (failure) benchmarkLastFailure = stamped;
            benchmarkLogLines.Enqueue(stamped);
            while (benchmarkLogLines.Count > 180) benchmarkLogLines.Dequeue();
            benchmarkLogDirty = true;
            if (isPhase) UpdateBenchmarkClockTick(null, EventArgs.Empty);
            if (RunUi.BenchmarkLogBox is not null && RunUi.BenchmarkLogBox.IsVisible)
            {
                if (benchmarkLogFlushTimer is { IsEnabled: false }) benchmarkLogFlushTimer.Start();
            }
        });
    }

    private System.Windows.Threading.DispatcherTimer CreateBenchmarkLogFlushTimer()
    {
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        t.Tick += (_, _) => FlushBenchmarkLogUi();
        if (RunUi.BenchmarkLogBox is not null)
            RunUi.BenchmarkLogBox.IsVisibleChanged += (_, _) => { if (RunUi.BenchmarkLogBox.IsVisible) FlushBenchmarkLogUi(); };
        return t;
    }

    private void ClearBenchmarkLog()
    {
        // También hay que suscribirse si se abre el registro recién después del último evento.
        benchmarkLogFlushTimer ??= CreateBenchmarkLogFlushTimer();
        benchmarkLogLines.Clear();
        benchmarkLastFailure = null;
        benchmarkLogDirty = false;
        benchmarkLogFlushTimer?.Stop();
        RunUi.BenchmarkLogBox.Text = "";
    }
}

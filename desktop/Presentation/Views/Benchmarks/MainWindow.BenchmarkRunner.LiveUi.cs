using System.IO;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Shared;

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

        RunUi.BenchmarkLiveHeadline.Text = !benchmarkSuiteRunning
            ? done == total ? "Prueba finalizada" : "Prueba interrumpida"
            : benchmarkAllPaused
                ? $"En pausa · {done} de {total} completadas"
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
            RunUi.BenchmarkPauseAllButton.Content = benchmarkAllPaused ? "Reanudar todo" : "Pausar todo";
            RunUi.BenchmarkPauseAllButton.SetResourceReference(Ui.HeaderIconProperty, benchmarkAllPaused ? "IconPlayGeo" : "IconPauseGeo");
            RunUi.BenchmarkPauseAllButton.Style = Ui.FindStyle(benchmarkAllPaused ? "SuccessButton" : "WarningButton");
            RunUi.BenchmarkPauseAllButton.ToolTip = benchmarkAllPaused
                ? "Reanuda todas las corridas pausadas desde el estado guardado en disco."
                : "Pausa las corridas en curso guardando el avance en disco, y detiene el inicio de las pendientes hasta reanudar.";
        }

        RunUi.BenchmarkContenderProgress.Children.Clear();
        RunUi.BenchmarkLiveTrialsPanel.Children.Clear();
        if (!benchmarkSuiteRunning) return;
        foreach (var group in liveTrialTrackers.GroupBy(t => t.Letter))
        {
            var contender = group.First();
            var completed = group.Count(t => t.State is not ("running" or "paused" or "pending"));
            var count = group.Count();
            var panel = new StackPanel { Margin = new Thickness(0, 0, 18, 6), MinWidth = 172 };
            var title = new TextBlock
            {
                Text = $"{group.Key} · {contender.Model} ({contender.Effort}) · {completed}/{count}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            panel.Children.Add(title);
            panel.Children.Add(new ProgressBar
            {
                Height = 4, Margin = new Thickness(0, 5, 0, 0), Maximum = count, Value = completed,
            });
            RunUi.BenchmarkContenderProgress.Children.Add(panel);
        }

        foreach (var t in liveTrialTrackers)
        {
            var isPaused = t.State == "paused" || (t.State is "running" or "pending" && (benchmarkAllPaused || t.PausedByUser));
            var effectiveState = isPaused && t.State is "running" or "pending" or "paused" ? "paused" : t.State;
            var (icon, state, bgKey, fgKey) = effectiveState switch
            {
                "passed" => ("IconCheckGeo", "Aprobada", "BgSuccessTint", "AccentSuccess"),
                "failed" => ("IconFailureGeo", "Fallida", "BgDangerTint", "AccentDanger"),
                "timeout" => ("IconTimerGeo", "Tiempo agotado", "BgWarningTint", "AccentAmber"),
                "paused" => ("IconPauseGeo", "En pausa", "BgWarningTint", "AccentAmber"),
                "running" => ("IconPulseGeo", "En curso", "BgSurfaceTint", "AccentPrimary"),
                "pending" => ("IconClockGeo", "Pendiente", "BgSurface", "TextMuted"),
                _ => ("IconTaskGeo", "Sin evaluar", "BgSurface", "TextMuted"),
            };
            var trial = $"{t.Letter} · corrida {t.Index + 1} · {(t.WithSkills ? "con skills" : "sin skills")}";
            var score = string.IsNullOrEmpty(t.ScoreText) ? "" : $" · {t.ScoreText}";
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(Ui.Icon(icon, Ui.Theme(fgKey), size: 13, thickness: 1.7));
            var label = new TextBlock
            {
                Text = $"{trial} · {state}{score}",
                FontSize = 11.5,
                FontWeight = effectiveState is "running" or "paused" ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            row.Children.Add(label);

            if (benchmarkSuiteRunning && t.State is "running" or "pending" or "paused")
            {
                var captured = t;
                var pauseBtn = new Button
                {
                    Content = Ui.Icon(isPaused ? "IconPlayGeo" : "IconPauseGeo", Ui.Theme(fgKey), size: 9, margin: new Thickness(0), thickness: 1.9),
                    Padding = new Thickness(5, 2, 5, 2),
                    MinHeight = 18,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = isPaused
                        ? $"Reanudar {captured.Letter} · {captured.Model}"
                        : captured.SupportsMidRunPause
                            ? $"Pausar {captured.Letter} · {captured.Model} (guarda el avance en disco)"
                            : $"Pausar {captured.Letter} antes de iniciarse",
                };
                System.Windows.Automation.AutomationProperties.SetName(pauseBtn,
                    $"{(isPaused ? "Reanudar" : "Pausar")} {trial} · {captured.Model}");
                pauseBtn.Click += (_, _) => ToggleSingleTrialPause(captured);
                row.Children.Add(pauseBtn);
            }

            var pill = new Border
            {
                Style = Ui.FindStyle("Badge"),
                Margin = new Thickness(0, 0, 6, 5),
                ToolTip = $"{t.Letter} · {t.Model} ({t.Effort})" + (t.WithSkills ? " · Con skills" : " · Sin skills"),
                Child = row,
            };
            pill.SetResourceReference(Border.BackgroundProperty, bgKey);
            if (effectiveState is "pending" or "passed") pill.Background = System.Windows.Media.Brushes.Transparent;
            RunUi.BenchmarkLiveTrialsPanel.Children.Add(pill);
        }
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
        if (!benchmarkSuiteRunning) return;
        benchmarkAllPaused = !benchmarkAllPaused;
        foreach (var t in liveTrialTrackers)
        {
            if (t.State is not ("running" or "pending" or "paused")) continue;
            t.PausedByUser = benchmarkAllPaused;
            SyncTrialPauseFlag(t, benchmarkAllPaused);
            if (benchmarkAllPaused && t.State == "running") t.State = "paused";
            else if (!benchmarkAllPaused && t.State == "paused") t.State = "running";
        }
        AppendBenchmarkLog(benchmarkAllPaused
            ? "[PAUSA] Se solicitó pausar todas las corridas (el avance en disco se conserva)."
            : "[PAUSA] Reanudando todas las corridas pausadas…");
        RenderLiveProgressStrip();
    }

    private void ToggleSingleTrialPause(LiveTrialTracker tracker)
    {
        if (!benchmarkSuiteRunning || tracker.State is not ("running" or "pending" or "paused")) return;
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
        tracker.State = "paused";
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

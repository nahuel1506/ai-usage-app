using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Pricing;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed record ValueRow(
        string Task,
        string Model,
        string Effort,
        string Skills,
        string SkillsHint,
        string ApiPerRun,
        string ApiHint,
        string Real5h,
        string RunsPer5h,
        string RealWeek,
        string RunsPerWeek,
        string WindowHint,
        string PlanMultiple,
        string MultipleHint)
    {
        public string ModelEffort => ModelLabel(Model, Effort);
    }

    private readonly Dictionary<string, BenchmarkApiCost> benchmarkApiCosts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BenchmarkTokenUsage?> billingTokenCache = new(StringComparer.Ordinal);
    private string? benchmarkApiCostsKey;
    private int benchmarkPriceRevision;
    private BenchmarkRun[]? pricedSnapshot;
    private string? pricedStamp;

    private async Task EnsureBenchmarkApiCostsAsync(IReadOnlyList<BenchmarkRun> runs)
    {
        var pricingStamp = BenchmarkApiCostCache.ComputePricingFingerprint();
        // The store reuses the same snapshot until history changes.
        if (benchmarkApiCostsKey != null && ReferenceEquals(pricedSnapshot, runs) && pricedStamp == pricingStamp) return;
        var eligible = runs.Where(r => r.RunId is not null).ToArray();
        pricedSnapshot = runs as BenchmarkRun[];
        pricedStamp = pricingStamp;
        var key = pricingStamp + "|" + string.Join(';', eligible.OrderBy(r => r.RunId, StringComparer.Ordinal)
            .Select(r => $"{r.RunId}@{BenchmarkApiCostCache.ComputeRunInputKey(r, null)}:{r.Attempt.Ended.UtcTicks}:{r.Attempt.TokensTotal}"));
        if (benchmarkApiCostsKey == key) return;
        benchmarkApiCostsKey = key;
        benchmarkApiCosts.Clear();
        benchmarkPriceRevision++;

        if (eligible.Length == 0) return;

        BenchmarkApiCost?[] priced;
        try
        {
            priced = await Task.Run(() => PlanValueEngine.EstimateRunsApiCostAsync(eligible, ReadCachedBillingTokens)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or JsonException or OperationCanceledException or Win32Exception or InvalidOperationException)
        {
            await Dispatcher.InvokeAsync(() => { if (benchmarkApiCostsKey == key) benchmarkApiCostsKey = null; });
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (benchmarkApiCostsKey != key) return;
            benchmarkPriceRevision++;
            for (var i = 0; i < Math.Min(eligible.Length, priced.Length); i++)
            {
                if (priced[i] is { } cost && eligible[i].RunId is { } id)
                    benchmarkApiCosts[id] = cost;
            }
            if (ActivityDialogs.CurrentContent is SkillCardView card && card.BenchmarkSlot.Child is SkillComparisonView skill)
                skill.UpdatePrices(benchmarkApiCosts);
            if (ActivityDialogs.CurrentContent is EffortGuideView guide)
                guide.Controller.UpdatePrices(benchmarkApiCosts);
            if (activePage == "benchmarks")
            {
                if (IsVersusVisible) RenderVersus();
                if (BenchmarksUi.BmReportTab.IsSelected) BenchmarksUi.Report.RenderPrices(benchmarkApiCosts);
                if (BenchmarksUi.BmDetailTab.IsSelected && BenchmarksUi.Journal.Attempts.SelectedItem is JournalAttempt attempt)
                    RenderExperimentAttempt(attempt);
                if (BenchmarksUi.BmResultsTab.IsSelected || BenchmarksUi.BmLibraryTab.IsSelected) RenderBenchmarks();
            }
            else if (IsPlanVisible)
            {
                UpdatePlanCalibration();
                RefreshBenchmarkValueTable();
            }
        });
    }

    private BenchmarkTokenUsage? ReadCachedBillingTokens(BenchmarkRun run)
    {
        if (run.Attempt.BillingTokens is { } stored) return stored;
        if (run.RunId is null) return null;
        var cacheKey = $"{run.RunId}@{run.Attempt.Ended.UtcTicks}";
        lock (billingTokenCache)
        {
            if (billingTokenCache.TryGetValue(cacheKey, out var cached)) return cached;
        }
        var loaded = RecordedBillingTokens(run);
        lock (billingTokenCache)
        {
            if (billingTokenCache.Count > 512) billingTokenCache.Clear();
            billingTokenCache[cacheKey] = loaded;
        }
        return loaded;
    }

    private static BenchmarkTokenUsage? RecordedBillingTokens(BenchmarkRun run)
    {
        if (run.Attempt.BillingTokens is { } stored) return stored;
        if (BenchmarkStore.AttemptFile(run.RunId, ".json") is not { } path) return null;
        try
        {
            var saved = BenchmarkStore.ReadNativeResult(run, path);
            if (saved is null && BenchmarkCatalog.Tasks.FirstOrDefault(t => t.Id == run.Task) is { UsesDocker: true, HarborTask: { } harborTask })
                saved = BenchmarkExecutionService.ReadHarborAttempt(run, harborTask, taskRef: null);
            return saved?.Attempt.BillingTokens;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    // Reuse the run prices already loaded for the simulator. Group and render only
    // while the comparison is expanded, and always within its selected account.
    private void RefreshBenchmarkValueTable()
    {
        if (!IsPlanVisible || PlanUi.Equivalences.Visibility != Visibility.Visible) return;
        var windows = providers[planProvider].AccountBalance?.AvailableWindows(planPool) ?? default;
        var scopes = planRuns
            .GroupBy(run => (
                run.Task,
                run.TaskVersion,
                run.Evaluation?.Total,
                run.Attempt.Model,
                Effort: EffortLabel(run.Attempt.Effort),
                Skills: run.Attempt.NormalizedSkills,
                run.Attempt.SkillsHash,
                run.Attempt.ExecutionMode))
            .OrderByDescending(g => g.Max(r => r.Attempt.Sent))
            .Select(g =>
            {
                var runs = g.ToArray();
                var (skills, hint) = PlanValueEngine.CompactSkills(g.Key.Skills);
                return new ValueScope(VersusEngine.ShortTaskName(g.Key.Task), g.Key.Model, g.Key.Effort,
                    skills, hint, BenchmarkLeaderboardEngine.MedianObserved(runs, weekly: false), runs);
            }).ToArray();

        PlanUi.BenchmarkValueTableFrame.Visibility = VisibleWhen(scopes.Length > 0);
        PlanUi.BenchmarkValueEmpty.Visibility = VisibleWhen(scopes.Length == 0);
        PlanUi.BenchmarkValueEmpty.Text = planHistoryError
            ? "No se pudo leer el historial local de benchmarks."
            : "Todavía no hay benchmarks evaluados para esta cuenta, grupo y plan.";
        PlanUi.BenchmarkValueStatus.Text = scopes.Length == 0 ? "" :
            $"{CountLabel(scopes.Length, "configuración", "configuraciones")} · El asterisco indica menos de tres lecturas.";
        var since = DateTimeOffset.UtcNow.AddDays(-30);
        var monthly = planPrice ?? 0;
        PlanUi.BenchmarkValueGrid.ItemsSource = scopes.Select(scope =>
        {
            var summary = PlanValueEngine.Summarize(scope, benchmarkApiCosts, since);
            var apiText = summary.PerRun is null ? "—" : MoneyRange(summary.PerRun.Low, summary.PerRun.High);
            var apiHint = summary.PerRun is null
                ? "Faltan tokens detallados o tarifa para este modelo."
                : $"Costo API equivalente por corrida ({summary.Samples} {(summary.Samples == 1 ? "muestra" : "muestras")}).";

            var blockSrc = windows.HasFiveHours
                ? summary.Block.Low.HasValue ? summary.Block : summary.BlockEstimate
                : null;
            var blockPrelim = !summary.Block.Low.HasValue && blockSrc?.Low is not null;
            var runsPer5h = blockSrc?.Attempts is { } att
                ? $"≈ {Fixed(att, "0")}{(blockPrelim ? "*" : "")}"
                : "—";

            var weekSrc = windows.HasWeekly
                ? summary.Week.Low.HasValue ? summary.Week : summary.WeekEstimate
                : null;
            var weekPrelim = !summary.Week.Low.HasValue && weekSrc?.Low is not null;
            var runsPerWeek = weekSrc?.Attempts is { } weekAttempts
                ? $"≈ {Fixed(weekAttempts, "0")}{(weekPrelim ? "*" : "")}"
                : "—";

            var winTipLines = new List<string>();
            if (blockSrc?.Low is not null)
                winTipLines.Add($"100 % de ventana 5 h ≈ {MoneyRange(blockSrc.Low, blockSrc.High)} ({Fixed(blockSrc.Attempts ?? 0, "0")} corridas{(blockPrelim ? ", preliminar" : "")}).");
            if (weekSrc?.Low is not null)
                winTipLines.Add($"100 % semanal ≈ {MoneyRange(weekSrc.Low, weekSrc.High)} ({Fixed(weekSrc.Attempts ?? 0, "0")} corridas{(weekPrelim ? ", preliminar" : "")}).");
            if (winTipLines.Count == 0)
                winTipLines.Add("Requiere al menos una lectura aislada con baja positiva.");

            var multiple = "—";
            var multipleHint = "Requiere cuota semanal medida y abono mensual > $0.";
            if (monthly > 0 && weekSrc?.Low is { } wLow && weekSrc.High is { } wHigh)
            {
                var multText = PlanValueEngine.FormatMultipleRange(
                    wLow * PlanValueEngine.WeeksPerMonth / monthly,
                    wHigh * PlanValueEngine.WeeksPerMonth / monthly);
                multiple = weekPrelim ? $"{multText}*" : multText;
                multipleHint = $"Valor mensual al 100 % semanal ({MoneyRange(wLow * PlanValueEngine.WeeksPerMonth, wHigh * PlanValueEngine.WeeksPerMonth)}) / abono {MoneyCompact(monthly)}."
                    + (weekPrelim ? "\n* Estimación preliminar (n < 3 lecturas)." : "");
            }

            return new ValueRow(
                scope.Task,
                scope.Model,
                scope.Effort,
                string.Equals(scope.SkillsShort, "Sin skills", StringComparison.OrdinalIgnoreCase) ? "—" : scope.SkillsShort,
                scope.SkillsTooltip,
                apiText,
                apiHint,
                scope.Median5h.HasValue ? Percent(scope.Median5h) : "—",
                runsPer5h,
                Percent(BenchmarkLeaderboardEngine.MedianObserved(scope.Runs, weekly: true)),
                runsPerWeek,
                string.Join("\n", winTipLines),
                multiple,
                multipleHint);
        }).ToArray();
    }
}

using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using QuotaLab.Modules.Pricing;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabResultsController
{
    private const string ShortUsage = "Uso 5 h";
    private const string WeekUsage = "Uso semanal";

    private const string ApiLabel = "Equiv. API";
    private Task<Dictionary<string, BenchmarkApiCost>>? projectCosts;
    private sealed record ProviderUsage(ProviderKind Provider, string Label, string Short, string Week, string Duration,
        string UsageLabel, string UsageValue, string TimeLabel, bool ShowShort);

    private void UpdateQuotaNotice(IEnumerable<LabResult> copies, IReadOnlyDictionary<string, BenchmarkApiCost>? costs = null)
    {
        view.QuotaNotice.Update(copies.Where(r => r.Slot != "Original")
            .Select(r => new BenchmarkQuotaSplit.Entry(r.Slot, r.ShortReading, r.WeekReading,
                string.IsNullOrWhiteSpace(r.Error) ? costs?.GetValueOrDefault(r.Slot) : null)).ToArray());
    }

    private async Task RefreshProjectCostsAsync(Proposal[] proposals)
    {
        var experiment = current;
        Dictionary<string, BenchmarkApiCost> costs;
        try
        {
            projectCosts ??= Task.Run(() => PlanValueEngine.EstimateProjectApiCostAsync(experiment));
            costs = await projectCosts;
        }
        catch (Exception error) when (error is IOException or JsonException or OperationCanceledException or Win32Exception or InvalidOperationException)
        {
            // Price lookup is optional. Keep the measured tokens available offline.
            return;
        }
        if (costs.Count == 0 || !ReferenceEquals(view.Proposals.ItemsSource, proposals) || Blind) return;
        view.UsageHeader.Text = ApiLabel;
        UpdateQuotaNotice(experiment.Results, costs);
        view.ProviderTotals.ItemsSource = UsageByProvider(experiment.Results, costs).ToArray();
        var icon = (Geometry)view.FindResource("IconDollarGeo");
        foreach (var proposal in proposals)
            proposal.ShowPrice(costs.GetValueOrDefault(proposal.Slot), icon);
    }

    private static string UsageLabel(BenchmarkReading? reading, string fallback = "")
    {
        if (reading?.ObservedDrop is { } observed) return Percent(observed);
        var label = reading is null ? fallback : LabResult.FormatQuota(reading);
        return label switch
        {
            null or "" => "—",
            "Actividad compartida" => "Compartida",
            "Lectura parcial" => "Parcial",
            _ => label.Replace(" % observado", " %", StringComparison.Ordinal)
        };
    }

    private IEnumerable<ProviderUsage> UsageByProvider(IEnumerable<LabResult> results,
        IReadOnlyDictionary<string, BenchmarkApiCost>? costs = null)
    {
        // The Gemini and Claude/GPT balances in Antigravity are independent.
        var groups = results.Where(r => r.Slot != "Original").GroupBy(r => r.Candidate?.QuotaGroup());
        foreach (var group in groups)
        {
            if (group.Key is not (var provider, var pool)) continue;
            var name = provider == ProviderKind.Antigravity
                ? $"{provider.DisplayName()} · {Ui.PoolLabel(pool)}" : provider.DisplayName();
            var planChanged = group.Select(r => r.Plan).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
            string Usage(Func<LabResult, BenchmarkReading?> select) =>
                UsageLabel(BenchmarkQuotaSplit.AccountTotal(
                    group.Select(r => select(r) ?? BenchmarkReading.Unavailable).ToArray(), planChanged));
            var duration = group.All(r => r.DurationMs > 0) ? PromptDuration(group.Sum(r => r.DurationMs)) : "—";
            var value = costs is not null
                ? BenchmarkApiCost.Sum(group.Select(r => costs.GetValueOrDefault(r.Slot)))?.FormatCompact() ?? "—"
                : group.All(r => r.Tokens >= 0) ? ShortNumber(group.Sum(r => r.Tokens)) : "—";
            yield return new(provider, name, Usage(r => r.ShortReading), Usage(r => r.WeekReading),
                duration, costs is null ? "Tokens" : ApiLabel, value,
                current.Spec.Parallelism != 1 ? "Tiempo sumado" : "Duración",
                group.Any(r => !string.IsNullOrEmpty(r.ShortQuota)));
        }
    }

    private sealed record ProposalMetric(string Label, string Value, Geometry Icon)
    {
        public string Description => $"{Label} · {Value}";
    }

    private static void AlignMetrics(Proposal[] proposals)
    {
        var labels = proposals.SelectMany(p => p.Metrics).DistinctBy(m => m.Label)
            .OrderBy(m => m.Label switch { ShortUsage => 0, WeekUsage => 1, _ => 2 }).ToArray();
        foreach (var proposal in proposals.Where(p => !p.Failed))
        {
            var values = proposal.Metrics.ToDictionary(m => m.Label);
            proposal.Metrics = labels.Select(m => values.TryGetValue(m.Label, out var metric)
                ? metric : m with { Value = "—" }).ToArray();
        }
    }

    private string? Difference(LabResult[] copies)
    {
        if (copies is not [var a, var b] || Running || !string.IsNullOrWhiteSpace(a.Error) || !string.IsNullOrWhiteSpace(b.Error))
            return null;
        var parts = new List<string>();
        var elapsed = b.DurationMs - a.DurationMs;
        if (a.DurationMs > 0 && b.DurationMs > 0 && Math.Abs(elapsed) >= 1000)
            parts.Add($"{PromptDuration(Math.Abs(elapsed))} {(elapsed > 0 ? "más" : "menos")}");
        if (a.Tokens is long first && b.Tokens is long second && first != second && first >= 0 && second >= 0)
            parts.Add($"{ShortNumber(Math.Abs(second - first))} tokens {(second > first ? "más" : "menos")}");
        return parts.Count == 0 ? null : $"{b.Slot} frente a {a.Slot} · {string.Join(" · ", parts)}";
    }

    private ProposalMetric[] CopyMetrics(LabResult result)
    {
        var rows = new List<ProposalMetric>();
        void Add(string label, string value, string icon) =>
            rows.Add(new(label, value, (Geometry)view.FindResource(icon)));

        if (result.ShortQuota is { Length: > 0 } shortQuota && !string.IsNullOrWhiteSpace(shortQuota))
            Add(ShortUsage, UsageLabel(result.ShortReading, shortQuota), "IconClockGeo");
        if (result.WeekQuota is { Length: > 0 } weekQuota && !string.IsNullOrWhiteSpace(weekQuota))
            Add(WeekUsage, UsageLabel(result.WeekReading, weekQuota), "IconCalendarGeo");
        if (result.DurationMs > 0) Add("Tiempo del agente", PromptDuration(result.DurationMs), "IconTimerGeo");
        var tokens = TokenSummary(result);
        if (tokens != "—") Add("Tokens", tokens, "IconLayersGeo");
        var session = current.Spec.Mode == "session";
        if ((session ? result.Operations : result.Calls) is long steps)
        {
            var label = session ? "Operaciones" : "Pasos";
            Add(label, Number(steps), "IconListGeo");
        }
        if (!string.IsNullOrWhiteSpace(result.Plan)) Add("Plan", result.Plan, "IconModelGeo");
        var grade = Grade(current.Review?.Scores.GetValueOrDefault(result.Slot));
        if (grade != "—") Add("Tu nota", $"{grade} / 10", "IconCheckGeo");
        return rows.ToArray();
    }

    private static bool? Outcome(LabCheck check)
    {
        // Some older runs marked a successful shell command as a passing suite without a count.
        if (check.Status is "unverified" or "error" || check.Missing > 0) return null;
        if (check.Name == "Rendimiento") return check.Passed;
        if (check.Total is not > 0 || check.Completed is null || check.Completed < 0 || check.Completed > check.Total)
            return null;
        if (check.Skipped > 0 && check.Completed + (long)check.Skipped >= check.Total) return null;
        return check.Passed && check.Completed == check.Total;
    }

    private static CheckRow DescribeCheck(LabCheck check, LabCheck? baseline, bool blind)
    {
        var outcome = Outcome(check);
        var status = (baseline is null ? null : Outcome(baseline), outcome) switch
        {
            _ when check.Missing == 1 => "Falta 1 prueba original",
            _ when check.Missing > 1 => $"Faltan {check.Missing} pruebas originales",
            _ when check.Status == "error" || check.Name == "Evaluación incompleta" => "Error de ejecución",
            _ when check.Name == "Rendimiento" => outcome == true ? "Tiempo medido" : "Medición incompleta",
            (_, null) => "Sin verificar",
            (true, false) => "Regresión · antes pasaba",
            (false, false) => "También fallaba en el original",
            (false, true) => "Aprobada · antes fallaba",
            (_, true) => "Aprobada",
            _ => "Falló"
        };
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(check.Reason) && check.Missing is not > 0) lines.Add(check.Reason);
        if (check.Name == "Rendimiento")
        {
            if (check.Passed) lines.Add(Performance(check, baseline, detail: true));
        }
        else if (check.Name != "Evaluación incompleta")
        {
            if (check.Total.HasValue || baseline?.Total is not null)
            {
                static string Count(LabCheck c) => c.Total switch
                {
                    0 => "sin pruebas",
                    > 0 when c.Completed.HasValue => $"{c.Completed}/{c.Total}" + (c.Skipped switch
                    {
                        1 => " (1 omitida)",
                        > 1 => $" ({c.Skipped} omitidas)",
                        _ => ""
                    }),
                    _ => "sin conteo"
                };
                lines.Add(check.Total is null && baseline is not null
                    ? $"Original · {Count(baseline)} aprobadas"
                    : $"Aprobadas · {Count(check)}" + (baseline is null ? "" : $" · original {Count(baseline)}"));
            }
            if (baseline != null && check is { Compared: > 0, Regressions: int lost, Fixes: int fixedCount })
            {
                var regressions = lost == 1 ? "1 regresión" : $"{lost} regresiones";
                var fixes = fixedCount == 1 ? "1 corrección" : $"{fixedCount} correcciones";
                var common = check.Compared == 1 ? "1 prueba coincidente" : $"{check.Compared} pruebas coincidentes";
                lines.Add($"{regressions} y {fixes} en {common}");
            }
            if (check.LineCoverage.HasValue || baseline?.LineCoverage is not null)
            {
                static string Coverage(double? n) => n.HasValue ? $"{n:0.##} %" : "sin dato";
                var reference = baseline is null ? "" : $" · original {Coverage(baseline.LineCoverage)}";
                var delta = check.LineCoverage - baseline?.LineCoverage;
                lines.Add($"Cobertura de líneas · {Coverage(check.LineCoverage)}{reference}" +
                    (delta.HasValue ? $" ({delta:+0.##;-0.##;0} pp)" : ""));
            }
            lines.Add($"Tiempo de pruebas · {check.DurationMs:N0} ms" +
                (baseline == null ? "" : $" · original {baseline.DurationMs:N0} ms"));
        }
        return new(check.Name, status, outcome, blind ? "" : check.Log, string.Join(Environment.NewLine, lines));
    }

    private static string Performance(LabCheck? check, LabCheck? baseline, bool detail = false)
    {
        if (check is null) return "—";
        if (Outcome(check) != true) return "Medición incompleta";
        static bool Repeated(LabCheck item) => item.SamplesMs is { Length: 5 } samples &&
            samples.All(ms => ms > 0) && samples.Order().ElementAt(2) == item.DurationMs;
        static string Description(LabCheck item, bool detail)
        {
            var duration = $"{item.DurationMs:N0} ms";
            if (!Repeated(item)) return duration;
            var samples = item.SamplesMs!;
            return detail ? $"Mediana {duration} · {samples.Min():N0}–{samples.Max():N0} ms · 5 muestras" : duration;
        }

        var current = Description(check, detail);
        if (baseline == null)
            return Repeated(check) ? current : $"{current} · medición única, no concluyente";
        if (Outcome(baseline) != true || baseline.DurationMs <= 0 || check.DurationMs <= 0)
            return $"{current} · sin referencia comparable";
        var delta = 100d * (check.DurationMs - baseline.DurationMs) / baseline.DurationMs;
        var result = detail ? $"{current}\nOriginal · {Description(baseline, true)}" : current;
        if (!Repeated(check) || !Repeated(baseline))
            return $"{result} ({delta:+0.#;-0.#;0} %) · sin repeticiones comparables, no concluyente";
        // Report only an observed time difference. A fast command can still produce incorrect results.
        var overlap = check.SamplesMs!.Min() <= baseline.SamplesMs!.Max() &&
            baseline.SamplesMs!.Min() <= check.SamplesMs!.Max();
        return overlap ? $"{result} · rangos superpuestos, no concluyente"
            : $"{result} · {delta:+0.#;-0.#;0} % frente al original";
    }
}

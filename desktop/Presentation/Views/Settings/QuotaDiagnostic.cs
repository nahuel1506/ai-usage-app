using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Settings;

internal sealed record QuotaLogEntry(string Title, string Value, string Detail, string Icon, string Color, string? Time = null);

internal sealed record QuotaDiagnostic(double? Used, string Status, bool Fresh, string Note,
    QuotaBreakdown? Parts = null, string Period = "", QuotaLogEntry[]? Events = null)
{
    internal static QuotaDiagnostic For(ProviderState state, string pool, int minutes, DateTimeOffset now,
        IReadOnlyList<BenchmarkRun> runs)
    {
        var sample = state.AccountBalance;
        var live = sample?.Window(minutes, state.Kind == ProviderKind.Codex ? null : pool) ?? default;
        var reset = live.Date("resetsAt");
        if (sample is null || state.StaleDesktopAt is not null || sample.ValidUntil <= now || reset <= now ||
            sample.At > now || live.Number("usedPercent") is not (>= 0 and <= 100 and var used))
            return new(null, "Sin lectura vigente", false, "Consultá la cuota para obtener el último saldo de la cuenta.");

        var fresh = state.HasFreshReading(now);
        var passive = state.HasPassiveReading(now);
        var status = (fresh ? "Al día" : passive ? "Último informe" : "Lectura anterior")
            + " · " + ShortLocalTime(sample.At, now);
        var events = new List<QuotaLogEntry>();
        QuotaDiagnostic AccountOnly(string reason) => new(used, status, fresh, reason, Events: events.ToArray());
        if (!sample.AccountComparable || string.IsNullOrWhiteSpace(sample.AccountScope))
            return AccountOnly("Sin cuenta verificada. Solo se muestra el saldo del último informe.");
        if (live.Text("pool") != pool)
            return AccountOnly("La lectura no identifica el grupo de cuota principal. Se muestra sin repartirla entre chats.");
        if (state.QuotaRevision != state.AnalyticsRevision)
            return AccountOnly("Esperando el desglose de esta lectura.");

        var weeks = state.CurrentAnalytics.Get("periods").Get("30d").Rows("quotaHierarchy")
            .Where(w => w.Text("pool") == pool).ToArray();
        if (passive && LaterPrompts(weeks, sample.At, now) is { } pending) events.Add(pending);
        if (reset is null)
            return AccountOnly("El informe no indica el reinicio. El reparto por fecha en Chats puede cubrir otro período.");
        var window = QuotaHierarchyService.CurrentWindow(weeks, sample, pool, minutes, now);
        if (window.Number("exactPp") is null || window.Date("startsAt") is not { } start || window.Date("endsAt") is not { } end ||
            sample.At < start || window.Number("usedPct") is not { } total || Math.Abs(total - used) > .005)
            return AccountOnly("Todavía no hay un desglose que coincida con esta lectura.");

        var weekly = minutes == 10080;
        var benchmarks = BenchmarkWindowMatcher.MatchForWindow(runs, state.Kind, pool, start, end,
            window.Date("resetsAt"), weekly, state.AccountScope, window.Text("plan"));
        var allocation = ActivityAllocationData.From(window, weekly, null, null, benchmarkPp: benchmarks.AttributedDropPp);
        // A cap can conceal overlapping estimates or a meter that moved backwards.
        // Keep the provider's balance, never rescale the attribution to make it fit.
        if (!allocation.Reconciles || allocation.Estimated > allocation.Unassigned + .005 ||
            benchmarks.AttributedDropPp > allocation.Benchmarks + .005)
            return AccountOnly("El reparto no coincide con el consumo informado. Se conserva el total de la cuenta.");

        var measured = total - allocation.Unassigned - allocation.Benchmarks;
        var parts = QuotaBreakdown.FromTotals(measured, window.Number("partialPp") ?? 0, allocation.EstimatedAccount)
            with { Unassigned = allocation.RemainingAfterEstimates, Benchmarks = allocation.Benchmarks };
        var period = weekly ? QuotaHierarchyService.FormatShortWeekRange(start, end)
            : QuotaHierarchyService.Format5hRange(start, end);
        AddAttribution(events, window, parts, weekly);
        if (LargestGap(state.Balances.Series(sample, pool, minutes, now), start, now) is { } gap) events.Add(gap);

        var previous = QuotaHierarchyService.OfficialWindows(weeks, minutes)
            .FirstOrDefault(w => w.Text("pool") == pool && w.Date("endsAt") == start &&
                string.Equals(w.Text("plan"), window.Text("plan"), StringComparison.OrdinalIgnoreCase));
        var range = previous.Get("earlyResetRange");
        if (previous.Date("earlyResetObservedAt") is not null || range.Date("to") is not null)
        {
            var when = range.Date("from") is { } from ? $"Entre {LocalTime(from)} y {LocalTime(start)}" : LocalTime(start);
            events.Add(new("Reinicio anticipado", weekly ? "Nueva semana" : "Nueva ventana",
                $"{when} · El consumo previo se conserva en el historial del período anterior.",
                "IconResetGeo", "AccentPurple", ShortLocalTime(start, now)));
        }
        return new(used, status, fresh, "La cuenta informa el total. El reparto indica qué parte se pudo asociar a cada chat.",
            parts, period, events.ToArray());
    }

    private static QuotaLogEntry? LaterPrompts(JsonElement[] weeks, DateTimeOffset at, DateTimeOffset now)
    {
        // Weekly and 5 h hierarchies can both include a turn. A calendar week may
        // also contain turns for which Claude Desktop provided no reset time.
        static IEnumerable<JsonElement> Projects(JsonElement week) =>
            QuotaHierarchyService.WeekProjects(week, null).Concat(week.Rows("blocks5h").SelectMany(b => b.Rows("projects")));
        var count = weeks.SelectMany(Projects).SelectMany(p => p.Rows("chats")).SelectMany(c => c.Rows("items"))
            .Where(p => p.Date("at") is { } sent && sent > at && sent <= now)
            .Select(p => p.Text("reference")).OfType<string>().Distinct(StringComparer.Ordinal).Count();
        return count == 0 ? null : new("Actividad posterior al informe", CountLabel(count, "prompt"),
            $"El saldo corresponde al {LocalTime(at)}. Los prompts posteriores siguen visibles en Chats, pendientes de otra lectura.",
            "IconClockGeo", "AccentAmber");
    }

    private static void AddAttribution(List<QuotaLogEntry> events, JsonElement window, QuotaBreakdown parts, bool weekly)
    {
        if (parts.Unassigned > 0)
        {
            var hint = QuotaEvidence.Describe(window, parts.Unassigned, parts.Benchmarks);
            events.Add(new("Consumo sin atribuir", Percent(parts.Unassigned),
                (hint is null ? "" : hint + ". ") + "Este consumo ya está incluido en la cuenta y queda fuera del reparto.",
                "IconInfoGeo", "AccentAmber"));
        }
        if (parts.Estimated > 0)
        {
            var projects = weekly ? QuotaHierarchyService.WeekProjects(window, null)
                : QuotaHierarchyService.ProjectRows(window, "projects", null);
            var shares = projects.Select(p => (Name: p.Text("project") ?? "Sin proyecto",
                    Amount: p.Number(weekly ? "estimatedWeekPp" : "estimated5hPp") ?? 0))
                .Where(p => p.Amount > 0).OrderByDescending(p => p.Amount).Take(3)
                .Select(p => $"{p.Name} {QuotaEstimate.Format(p.Amount)}");
            events.Add(new("Lecturas compartidas", QuotaEstimate.Format(parts.Estimated),
                "El consumo se repartió entre prompts según su actividad. Las partes individuales son estimaciones. " +
                string.Join(" · ", shares), "IconCommunityGeo", "AccentSecondary"));
        }
        if (parts.Partial > 0)
            events.Add(new("Medición parcial", Percent(parts.Partial),
                "El total medido incluye estos tramos. Las lecturas cubren solo una parte de cada prompt.",
                "IconClockGeo", "TextMuted"));
        if (parts.Unassigned == 0)
            events.Add(new("Cobertura de la ventana", "Sin diferencias",
                "El reparto coincide con el total informado por la cuenta. Las estimaciones se indican con ≈.",
                "IconCheckGeo", "AccentSuccess"));
    }

    private static QuotaLogEntry? LargestGap(List<BalancePoint> points, DateTimeOffset start, DateTimeOffset now)
    {
        // A gap in the local chart isn't proof that a particular prompt caused a change.
        var drop = 0d;
        BalancePoint first = default, last = default;
        for (var i = 1; i < points.Count; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            if (a.At < start || a.Reset is null || a.Reset != b.Reset || a.Reset <= b.At ||
                b.At - a.At <= TimeSpan.FromMinutes(5) || a.Value - b.Value <= drop) continue;
            drop = a.Value - b.Value;
            (first, last) = (a, b);
        }
        if (drop < .005) return null;
        return new("Pausa entre lecturas", $"{(int)(last.At - first.At).TotalMinutes} min",
            $"{LocalTime(first.At)} · {Percent(first.Value)} → {LocalTime(last.At)} · {Percent(last.Value)} disponible. " +
            "El historial local no tiene saldos intermedios. La diferencia puede incluir consumo ya atribuido.",
            "IconPauseGeo", "AccentAmber", ShortLocalTime(last.At, now));
    }
}

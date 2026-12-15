using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Modules.Analytics;

// Build the user-visible rows independently of the grid and the account totals.
internal static class ChatPromptRows
{
    internal static InteractionRow[] Build(IEnumerable<JsonElement> turns, string? pool, bool weekly,
        JsonElement block, ChatBlockSelection? activeBlock, HashSet<string>? calendar)
    {
        var questions = turns.Select(turn => InteractionAnalyticsService.TurnForPool(turn, pool))
            .Where(turn => turn.ValueKind == JsonValueKind.Object && turn.Text("kind") == "question");
        var shortTurns = block.Get("short").Rows("turns").ToDictionary(t => t.Text("reference") ?? "");
        var weekWindows = activeBlock?.Minutes == 10080 ? new[] { block } : block.Rows("weekly").ToArray();
        var weeklyTurns = weekWindows.SelectMany(w => w.Rows("turns").Select(turn => (
            Turn: turn, Reset: w.Date("resetsAt")))).ToLookup(r => r.Turn.Text("reference") ?? "");

        var filteredTurns = activeBlock is not null
            ? questions.Where(t => t.Text("reference") is { } id && (calendar?.Contains(id) ??
                (activeBlock.Minutes == 300 ? shortTurns.ContainsKey(id) : weeklyTurns.Contains(id))))
            : questions;

        return filteredTurns.Select(turn =>
        {
            var id = turn.Text("reference") ?? "";
            return SessionRow(turn, pool, weekly, activeBlock,
                shortTurns.GetValueOrDefault(id), weeklyTurns[id].ToArray());
        }).ToArray();
    }

    internal static bool Matches(InteractionRow row, string query) =>
        row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.Model.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.Effort.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        row.Skills.Any(skill => skill.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
        row.Raw.Rows("messages").Any(m => m.Text("preview")?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);

    internal static string? AvailableReading(JsonElement point) =>
        point.Number("usedPercent") is { } used ? Percent(100 - used) : null;

    private static InteractionRow SessionRow(JsonElement turn, string? pool, bool weekly, ChatBlockSelection? activeBlock,
        JsonElement shortSlice, (JsonElement Turn, DateTimeOffset? Reset)[] weekSlices)
    {
        var filtered = activeBlock is { CalendarWeek: false };
        var time = turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("lastRequestAt");
        var label = CleanPromptPreview(turn.Text("promptPreview"));
        var extra = Math.Max(0, (turn.Count("messageCount") ?? turn.Rows("messages").Count()) - 1);
        var suffix = extra > 0 ? $"[+{Number(extra)}]" : "";
        var effort = turn.Rows("reasoningEfforts").Where(v => v.ValueKind == JsonValueKind.String)
            .Select(v => v.GetString()).Where(v => !string.IsNullOrWhiteSpace(v) && v != "unspecified")
            .Select(EffortLabel).Distinct().ToArray();
        var running = turn.Text("status") == "end-unobserved";

        var shortQuota = shortSlice.ValueKind == JsonValueKind.Object
            ? QuotaCell(shortSlice, running, "5 h · tramo de la ventana elegida")
            : QuotaCell(InteractionAnalyticsService.TurnImpact(turn, 300, pool), running, "5 h");
        var weeklyImpact = weekSlices.FirstOrDefault();
        var weeklyQuota = filtered ? QuotaCell(weeklyImpact.Turn, running, "Semanal · tramo de la ventana elegida")
            : QuotaCell(InteractionAnalyticsService.TurnImpact(turn, 10080, pool), running, "Semanal");
        if (weekSlices.Length > 1)
        {
            var segments = weekSlices.OrderBy(slice => slice.Reset).Select(slice =>
            {
                var cell = QuotaCell(slice.Turn, running, "Semanal");
                var label = cell.Value.HasValue ? $"{cell.Text} · {cell.DisplayStatus}" : cell.DisplayStatus;
                return $"{label} · reinicio {slice.Reset?.ToLocalTime():dd/MM HH:mm}";
            });
            weeklyQuota = new PromptQuotaCell(null, $"{weekSlices.Length} tramos", "Reinicio",
                "Semanal · el turno abarcó más de una semana de cuota.\n" + string.Join("\n", segments), CrossedReset: true);
        }

        var duration = turn.Count("durationMs");
        if (duration < 0 || duration >= TimeSpan.MaxValue.TotalMilliseconds) duration = null;
        // Use calls inside this window for usage, but retain the entire turn for the technical detail.
        var slice = (weekly ? weeklyImpact.Turn : shortSlice).Get("usage");
        var usage = filtered && slice.ValueKind == JsonValueKind.Object ? slice : turn;
        var calls = usage.Count("observedRequests");
        var totalTokens = usage.Count("tokensObserved") ?? 0;
        var tokenSamples = usage.Count("tokenSamples") ?? 0;
        var tokens = tokenSamples == 0 ? "—" : ShortNumber(totalTokens) + (tokenSamples < calls ? " · parcial" : "");
        var price = ApiPriceCoverage.Read(usage);
        return new InteractionRow(
            turn.Text("reference") ?? "", time, time is { } stamp ? LocalTime(stamp) : "—",
            label, suffix, InteractionAnalyticsService.JoinLabels(turn, "configuredModels"), effort.Length == 0 ? "—" : string.Join(", ", effort),
            calls, tokens, totalTokens, price.Usd, shortQuota, weeklyQuota,
            weekly, duration, turn) { PartialCost = price.IsPartial, ApiCost = usage.Get("apiCost"),
                Skills = SkillUsage.Read(turn, activeBlock) };
    }

    private static PromptQuotaCell QuotaCell(JsonElement impact, bool running, string window)
    {
        var shared = impact.Text("status") == "shared" || impact.Count("otherTurns") is > 0;
        var rawDelta = impact.Number("deltaPp");
        var delta = shared || impact.Text("status") is not ("observed" or "partial") ? null : rawDelta;
        var fluctuated = impact.Get("fluctuated").ValueKind == JsonValueKind.True;
        var crossedReset = impact.Get("crossedReset").ValueKind == JsonValueKind.True;
        if (crossedReset) delta = null;
        var status = shared ? "Compartida" : crossedReset ? "Reinicio" : delta is null ? "Sin lectura" : impact.Text("status") switch
        {
            "observed" when !fluctuated => "Medida",
            "observed" or "partial" => "Parcial",
            _ => "Sin lectura",
        };
        var accountDelta = shared && !crossedReset ? impact.Number("accountDeltaPp") ?? rawDelta : null;
        var explanation = status switch
        {
            "Reinicio" => "El turno cruzó un reinicio. Elegí cada ventana para consultar su tramo por separado.",
            "Medida" => "Hay lecturas comparables antes y después del turno. No se detectó otra actividad local.",
            "Compartida" => "Hay varios turnos entre las lecturas." + (accountDelta.HasValue ? $" La cuenta bajó {Percent(accountDelta)} en conjunto. No se suma al prompt." : ""),
            "Parcial" when fluctuated && impact.Get("before").Text("source") == "agy-cli" =>
                "Las lecturas de Antigravity fluctuaron. Se muestra la baja neta del tramo medido.",
            "Parcial" when fluctuated => "La cuota fluctuó levemente. Se muestra la baja neta del tramo con lecturas.",
            "Parcial" => "Se pudo medir un tramo del turno.",
            _ when impact.Text("status") == "coverage-incomplete" => "Faltan registros locales en ese tramo para atribuir la baja.",
            _ when impact.Text("status") == "discontinuity" => "Las lecturas no son comparables por un reinicio, cambio de cuenta o salto del saldo.",
            _ when running => "El turno sigue en curso y faltan lecturas comparables.",
            _ => "Faltan dos lecturas comparables para calcular la baja.",
        };

        var before = AvailableReading(impact.Get("before"));
        var after = AvailableReading(impact.Get("after"));
        var readings = before is not null && after is not null ? $"\nCuota disponible · {before} → {after}" : "";
        var integerWeekNote = impact.Count("minutes") == 10080 && delta is 0 or 1
            && impact.Get("before").Text("source") is "app-server" or "rollout"
            ? "\nNota: Codex reporta la cuota en enteros de 1 %, por lo que 0 % o 1 % puede arrastrar fracción de turnos previos."
            : "";
        if (QuotaEstimate.Read(impact) is { } estimate)
            return new(null, estimate.Amount, "Estimada",
                $"{window} · {estimate.Amount} del prompt\n{estimate.Hint}\nCuenta · {Percent(accountDelta)} en conjunto{readings}",
                IsShared: true, AccountDelta: accountDelta, Estimate: estimate);
        var displayText = accountDelta.HasValue ? $"Cuenta {Percent(accountDelta)}" : delta.HasValue ? Percent(delta) : status;
        var statusLabel = status == "Medida" ? "Completa" : status;
        return new PromptQuotaCell(delta, displayText, status, $"{window} · {statusLabel}\n{explanation}{readings}{integerWeekNote}", IsShared: shared,
            CrossedReset: crossedReset, AccountDelta: accountDelta);
    }
}

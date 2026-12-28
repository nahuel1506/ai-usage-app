using System.Text.Json;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Settings;

internal sealed record AgentReading(string Label, bool? Complete = null, string? Hint = null);

internal sealed record AgentModelCoverage(string Names, string Missing, bool Unidentified)
{
    // A name in a transcript proves use, not that a tariff exists for that date.
    internal static AgentModelCoverage Read(JsonElement period)
    {
        var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unpriced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unidentified = false;
        foreach (var row in period.Rows("byModelEffort"))
        {
            var name = row.Text("model")?.Trim();
            if (string.IsNullOrEmpty(name) || name is "Sin identificar" or "—" || IsModelCode(name))
            {
                unidentified = true;
                continue;
            }
            models.Add(name);
            if (row.Number("tokens") > 0 && (row.Get("usd").ValueKind == JsonValueKind.Null ||
                row.Count("pricedRequests") < row.Count("tokenSamples")))
                unpriced.Add(name);
        }
        return new(models.Count == 0 ? "" : ShortList(models.ToArray()),
            unpriced.Count == 0 ? "" : ShortList(unpriced.ToArray()), unidentified);
    }
}

internal sealed record AgentSourceRow(ProviderKind Provider, AgentReading Quota, AgentReading Chats, AgentReading Pricing,
    string LastRead, string Title, string Message, string MissingModels, AgentModelCoverage Models)
{
    public string Name => Provider.DisplayName();
    public string AccessibleName => $"{Name}. Cuota {Quota.Label}. Chats {Chats.Label}. Con tarifa API {Pricing.Label}. Última lectura {LastRead}.";
    public bool HasMissingModels => MissingModels.Length > 0;

    internal static AgentSourceRow For(ProviderState state, DateTimeOffset now)
    {
        var name = state.Kind.DisplayName();
        if (!state.Detected)
            return new(state.Kind, new("Sin detectar"), new("—"), new("—"), "—", $"{name} sin detectar",
                "Indicá la ubicación del agente o volvé a buscarlo después de instalarlo.", "", new("", "", false));

        var sample = state.AccountBalance;
        var hasQuota = sample?.AvailableWindows().Any == true;
        var current = hasQuota && state.HasFreshReading(now) && sample!.HasActiveWindow(now);
        var passive = hasQuota && state.HasPassiveReading(now);
        var lastRead = state.StaleDesktopAt ?? (hasQuota ? sample?.At : null);
        var waiting = state.Kind == ProviderKind.ClaudeCode && state.StatusLevel == ProviderStatusLevel.Neutral &&
            state.QuotaFailure is not null;
        var quota = passive ? new AgentReading("Último informe", true, "Se muestra el saldo de la última captura local de Claude.")
            : new AgentReading(current ? "Disponible" : lastRead is not null ? "Anterior" : "Sin lectura",
                waiting ? null : current, state.StatusMessage);
        var stamp = lastRead is { } last ? ShortLocalTime(last, now) : "—";
        var history = state.SourceEvidence.Get("historyCoverage");
        var period = state.CurrentAnalytics.Get("periods").Get("30d");
        var models = AgentModelCoverage.Read(period);
        var partial = history.Count("scannedFiles") < history.Count("discoveredFiles") ||
            history.Count("truncatedFiles") > 0 || history.Count("skippedFiles") > 0;
        var sessions = period.Count("observedSessions");
        var chats = partial ? new AgentReading("Parcial", false)
            : sessions is null or < 0 || state.AnalyticsRevision != state.QuotaRevision
                ? new AgentReading(state.AvailableSessions.Length > 0 ? "Locales" : "Sin datos")
            : sessions == 0 ? new AgentReading("Sin chats") : new AgentReading("Al día", true);

        var coverage = ApiPriceCoverage.Read(period);
        var valid = coverage.TotalRequests is > 0 && coverage.PricedRequests >= 0 &&
            coverage.PricedRequests <= coverage.TotalRequests;
        var total = coverage.TotalRequests.GetValueOrDefault();
        var covered = coverage.PricedRequests.GetValueOrDefault();
        var gap = valid ? total - covered : 0;
        var percent = valid ? Math.Round(100d * covered / total, 1) : 0;
        var pricing = valid
            ? new AgentReading(gap > 0 && percent == 100 ? "> 99,9 %" : covered > 0 && percent == 0 ? "< 0,1 %" : Percent(percent),
                gap == 0, coverage.CoverageLabel)
            : new AgentReading("—", Hint: "Sin llamadas comparables en los últimos 30 días.");

        string title, message;
        if (passive)
        {
            title = $"Último informe de {name}";
            message = sample!.FromClaudeDesktop
                ? $"Claude Desktop informó el saldo el {LocalTime(sample.At)}. El reparto por chat se estima entre informes cercanos." +
                  (state.ClaudeUsageStatus is null ? " Para consultar los reinicios, abrí /usage en la terminal de Claude Code." : "")
                : sample.AccountComparable
                ? $"Claude Code informó la cuota el {LocalTime(sample.At)}. Se actualizará cuando vuelva a responder."
                : "Claude Code informó la cuota local. No se pudo confirmar la cuenta para estimar el saldo.";
            if (gap > 0) message += $" También hay {CountLabel(gap, "llamada")} sin equivalente API.";
        }
        else if (!hasQuota || !current)
        {
            title = lastRead is not null ? $"Última lectura de {name}" : $"Sin lectura de cuota en {name}";
            message = lastRead is { } at && state.QuotaFailure != "claude-desktop-stale"
                ? $"La lectura del {LocalTime(at)} ya no está vigente." : "";
            if (state.Kind == ProviderKind.ClaudeCode)
                message = (message + " " + (MainWindow.ClaudeUsageHelp(state.ClaudeUsageStatus) ?? state.QuotaFailure switch
                {
                    "claude-sign-in-required" => "Iniciá sesión en la terminal de Claude Code y tocá Consultar.",
                    "claude-missing" => "Ubicá el ejecutable de Claude Code. Si usás Claude Desktop, abrí Uso y tocá Consultar.",
                    "claude-timeout" or "claude-unavailable" => "La terminal de Claude Code no respondió. Verificá que se pueda abrir y tocá Consultar.",
                    _ => MainWindow.ClaudeDesktopHelp(state.QuotaFailure)
                        ?? "En Claude Desktop abrí Uso. Si usás la terminal, verificá statusLine y completá un turno."
                })).Trim();
            else if (!hasQuota) message = "Revisá la conexión del agente y su sesión iniciada.";
            if (gap > 0) message += $" También hay {CountLabel(gap, "llamada")} sin equivalente API.";
        }
        else if (gap > 0)
        {
            title = $"{CountLabel(gap, "llamada")} sin equivalente API en {name}";
            message = ApiPriceCoverage.ExplainGap(period.Get("apiCost")) ??
                "Faltan tarifas o datos de uso para calcular el equivalente de esas llamadas.";
        }
        else
        {
            title = partial ? $"Historial parcial de {name}" : $"Cuota disponible en {name}";
            message = (partial ? "No se pudo leer todo el historial. " : "") +
                (valid ? $"El equivalente API incluye {CountLabel(total, "llamada")} de los últimos 30 días."
                    : "Todavía no hay llamadas con datos suficientes para calcular la cobertura de precios.");
        }
        return new(state.Kind, quota, chats, pricing, stamp, title, message, valid && gap == 0 ? "" : models.Missing, models);
    }
}

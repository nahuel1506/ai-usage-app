using System.Text.Json;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;

namespace QuotaLab.Core.Models;

internal sealed record PromptSkill(string Name, DateTimeOffset At, string Origin, string Evidence);

internal sealed record InteractionRow(
    string Key,
    DateTimeOffset? At,
    string Time,
    string Label,
    string ExtraMessages,
    string Model,
    string Effort,
    long? Count,
    long? TotalTokens,
    double? CostUsd,
    PromptQuotaCell ShortQuota,
    PromptQuotaCell WeeklyQuota,
    bool Weekly,
    long? DurationMs,
    JsonElement Raw)
{
    public PromptQuotaCell Quota => Weekly ? WeeklyQuota : ShortQuota;
    internal PromptSkill[] Skills { get; init; } = [];
    public int SkillCount => Skills.Length;
    public string? SkillHint => Skills.Length == 0 ? null : string.Join(" · ", Skills.Select(skill => skill.Name));
    public string Clock => At?.ToLocalTime().ToString("HH:mm", Formatters.Locale) ?? Time;
    public string? Day => At?.ToLocalTime().ToString("d MMM", Formatters.Locale);
    public bool PartialTokens { get; init; }
    public string TokensShort => Formatters.ShortNumber(TotalTokens);
    public string TokenAmount => TokensShort + (PartialTokens ? "*" : "");
    public bool PartialCost { get; init; }
    internal JsonElement ApiCost { get; init; }
    public string ApiAmount => Formatters.Money(CostUsd).TrimStart('$') + (PartialCost ? "*" : "");
    internal string? ApiIssue => ApiPriceCoverage.ExplainGap(ApiCost, Model);
    public string ApiHint => ApiIssue ?? (!CostUsd.HasValue ? "Sin tarifa o datos suficientes" : PartialCost
        ? "Equivalente parcial. Hay llamadas sin precio." : "Referencia en USD según las tarifas de API.");
    public string Duration => Formatters.PromptDuration(DurationMs);
    public string ModelAndEffort => Formatters.ModelLabel(Model, Effort);
    public string Metadata
    {
        get
        {
            var parts = new List<string>(3) { ModelAndEffort };
            if (Count is { } count) parts.Add(Formatters.CountLabel(count, "llamada"));
            if (TotalTokens.HasValue) parts.Add($"{TokensShort} tokens" + (PartialTokens ? " · parcial" : ""));
            return string.Join(" · ", parts);
        }
    }

    public string? TimeHint => At?.ToLocalTime().ToString("dd/MM HH:mm:ss", Formatters.Locale);
}

internal sealed record QuotaEstimate(double Pp, bool Calibrated, long Training, long Validation, double? Error,
    bool FromDesktop = false)
{
    internal static QuotaEstimate? Read(JsonElement impact)
    {
        var item = impact.Get("estimate");
        return item.Number("pp") is > 0 and <= 100 and var pp &&
            impact.Get("crossedReset").ValueKind != JsonValueKind.True &&
            (impact.Text("status") == "shared" || impact.Count("otherTurns") > 0)
            ? FromEvidence(pp, item) : null;
    }

    internal static QuotaEstimate FromEvidence(double pp, JsonElement item) =>
        new(pp, item.Text("method") == "calibrated", item.Count("training") ?? 0,
            item.Count("validation") ?? 0, item.Number("maePp"), item.Text("method") == "desktop-api");

    internal static string Format(double pp) => pp < 0.005 ? "< 0,01 %" : $"≈ {Formatters.Percent(pp)}";
    internal string Amount => Format(Pp);
    internal string Method => FromDesktop ? "Claude Desktop · Proporcional al costo API"
        : Calibrated ? "Calibrada con tu historial" : "Proporcional al costo API";
    internal string Reliability => FromDesktop ? "El saldo puede incluir otras actividades de la cuenta."
        : Validation > 0 && Error.HasValue
        ? $"Error medio de calibración · {Error.Value.ToString("0.###", Formatters.Locale)} pp en {Validation} pruebas"
        : "Sin validación suficiente";
    internal string Hint => FromDesktop ? $"{Method}\nSe reparte el consumo entre informes cercanos. {Reliability}"
        : $"{Method} · {Training} muestras previas\n{Reliability}\n" +
        "La validación usa prompts aislados. No mide el error del reparto entre chats simultáneos.";
}

// A shared reading belongs to the account. Its estimate, if available, belongs to the prompt.
internal enum ActivityReading { Complete, Partial, Shared, Missing, Inactive }

internal sealed record PromptQuotaCell(
    double? Value, ActivityReading Reading, string Hint, bool CrossedReset = false,
    double? AccountDelta = null, QuotaEstimate? Estimate = null, int Segments = 0)
{
    public bool IsShared => Reading == ActivityReading.Shared;
    public bool Partial => Reading == ActivityReading.Partial && Value.HasValue && !CrossedReset;
    internal bool Complete => Reading == ActivityReading.Complete && Value.HasValue && !CrossedReset;
    public double? Attributed => Complete || Partial ? Value : Estimate?.Pp;

    internal static string Label(ActivityReading reading, bool crossedReset = false) => reading switch
    {
        ActivityReading.Shared => "Compartida",
        _ when crossedReset => "Reinicio",
        ActivityReading.Complete => "Medida",
        ActivityReading.Partial => "Parcial",
        _ => "Sin lectura",
    };

    public string Status => Estimate is not null ? "Estimada" : Label(Reading, CrossedReset);
    public string DisplayStatus => Complete ? "Completa" : Status;
    public string Text => Segments > 1 ? $"{Segments} tramos"
        : Estimate is not null ? Estimate.Amount
        : AccountDelta.HasValue ? $"Cuenta {Formatters.Percent(AccountDelta)}"
        : Value.HasValue ? Formatters.Percent(Value) : Status;
    public string ListAmount => Attributed.HasValue || CrossedReset ? Text : Status;
}

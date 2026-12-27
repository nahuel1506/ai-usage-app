using System.Globalization;
using System.Text.RegularExpressions;
using QuotaLab.Core.Models;

namespace QuotaLab.Core.Formatting;

internal static class Formatters
{
    internal static readonly CultureInfo Locale = CultureInfo.GetCultureInfo("es-UY");
    internal static readonly StringComparer TextOrder = StringComparer.Create(Locale, ignoreCase: true);

    private static readonly Regex CodexAttachPrefix = new(
        @"^#\s*Files mentioned by the user:\s*(?:##\s*[^\r\n]+)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string CleanPromptPreview(string? raw)
    {
        var trimmed = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed)) return "Prompt sin vista previa";
        if (CodexAttachPrefix.IsMatch(trimmed))
        {
            var rest = CodexAttachPrefix.Replace(trimmed, "").Trim();
            return string.IsNullOrWhiteSpace(rest) ? "[Adjunto] Captura o archivo" : $"[Adjunto] {rest}";
        }
        return trimmed;
    }

    internal static string LocalTime(DateTimeOffset time) =>
        time.ToLocalTime().ToString("dd/MM HH:mm", Locale);

    internal static string ShortLocalTime(DateTimeOffset time, DateTimeOffset now) =>
        time.LocalDateTime.ToString(time.LocalDateTime.Date == now.LocalDateTime.Date ? "HH:mm" : "dd/MM", Locale);

    internal static string ClockTime(DateTimeOffset time) =>
        time.ToLocalTime().ToString("HH:mm:ss", Locale);

    internal static string Percent(double? value) =>
        value is { } number ? number.ToString("0.##", Locale) + " %" : "—";

    internal static string UsdAmount(double? usd, bool partial = false) =>
        usd is null ? "—" : "US" + Money(usd) + (partial ? " · parcial" : "");

    internal static string Money(double? usd) => usd switch
    {
        null => "—",
        0 => "$0,00",
        < 0.01 => "$" + usd.Value.ToString("0.0000", Locale),
        < 1 => "$" + usd.Value.ToString("0.000", Locale),
        _ => "$" + usd.Value.ToString("N2", Locale),
    };

    internal static string MoneyCompact(double? usd) => usd switch
    {
        null => "—",
        0 => "$0",
        < 0.01 => "$" + usd.Value.ToString("0.0000", Locale),
        < 100 => "$" + usd.Value.ToString("0.00", Locale),
        _ => "$" + usd.Value.ToString("N0", Locale),
    };

    internal static string MoneyRange(double? low, double? high)
    {
        if (low is null || high is null) return "—";
        var a = MoneyCompact(Math.Min(low.Value, high.Value));
        var b = MoneyCompact(Math.Max(low.Value, high.Value));
        return a == b ? a : $"{a}–{b}";
    }

    internal static string Number(long? value) =>
        value?.ToString("N0", Locale) ?? "—";

    internal static string CountLabel(long count, string singular, string? plural = null) =>
        $"{Number(count)} {(count == 1 ? singular : plural ?? singular + "s")}";

    internal static string ShortNumber(long? value) => value switch
    {
        null => "—",
        >= 1_000_000 => (value.Value / 1_000_000.0).ToString("0.#", Locale) + " M",
        >= 1_000 => (value.Value / 1_000.0).ToString("0.#", Locale) + " k",
        _ => value.Value.ToString("N0", Locale),
    };

    internal static string WindowName(long? minutes) => minutes switch
    {
        300 => "5 horas",
        10080 => "Semanal",
        _ => $"{Number(minutes)} min",
    };

    internal static string FormatCountdown(DateTimeOffset resetAt)
    {
        var remaining = resetAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return $"Reinicia {LocalTime(resetAt)}";
        if (remaining.TotalDays >= 1)
            return $"Reinicia en {(int)remaining.TotalDays} d {remaining.Hours} h";
        if (remaining.TotalHours >= 1)
            return $"Reinicia en {(int)remaining.TotalHours} h {remaining.Minutes} m";
        return $"Reinicia en {Math.Max(1, remaining.Minutes)} m";
    }

    internal static int? EffortOrder(string? value) => NormalizeEffortKey(value) switch
    {
        "none" => 0,
        "minimal" => 1,
        "low" => 2,
        "medium" => 3,
        "high" => 4,
        "xhigh" => 5,
        "max" => 6,
        "ultra" => 7,
        "persistent" => 8,
        "unspecified" => 9,
        _ => null,
    };

    internal static int EffortRank(string? value) => EffortOrder(value) ?? 50;

    internal static string NormalizeEffortKey(string? value)
    {
        var norm = (value ?? "").Trim().ToLowerInvariant();
        return norm switch
        {
            "none" or "sin esfuerzo" => "none",
            "minimal" or "mínimo" or "minimo" => "minimal",
            "low" or "bajo" => "low",
            "medium" or "medio" => "medium",
            "high" or "alto" => "high",
            "xhigh" or "muy alto" => "xhigh",
            "max" or "máximo" or "maximo" => "max",
            "ultra" => "ultra",
            "persistent" or "persistente" => "persistent",
            "" or "—" or "por defecto" or "default" or "sin especificar" or "predeterminado"
                or "estándar" or "estandar" => "unspecified",
            _ => norm,
        };
    }

    internal static string EffortLabel(string? value) => NormalizeEffortKey(value) switch
    {
        "unspecified" => "Predeterminado",
        "none" => "Sin esfuerzo", "minimal" => "Mínimo", "low" => "Bajo", "medium" => "Medio",
        "high" => "Alto", "xhigh" => "Muy alto", "max" => "Máximo", "ultra" => "Ultra",
        "persistent" => "Persistente",
        _ => value ?? "—",
    };

    internal static string ShortList(IReadOnlyList<string> names) => names.Count switch
    {
        <= 2 => string.Join(" y ", names),
        3 => $"{names[0]}, {names[1]} y {names[2]}",
        _ => $"{names[0]}, {names[1]}, {names[2]} y {Number(names.Count - 3)} más"
    };

    internal static bool IsModelCode(string model)
    {
        if (!model.StartsWith("MODEL_", StringComparison.OrdinalIgnoreCase)) return false;
        var code = model.AsSpan(6);
        if (code.StartsWith("M", StringComparison.OrdinalIgnoreCase)) code = code[1..];
        return !code.IsEmpty && !code.ContainsAnyExceptInRange('0', '9');
    }

    internal static string ModelLabel(string model, string? effort = null)
    {
        var name = IsModelCode(model) ? $"Modelo sin identificar · {model[6..]}" : model;
        return effort is null or "" or "—" ? name : $"{name} · {EffortLabel(effort)}";
    }

    private static long? ElapsedSeconds(long? ms) =>
        ms >= 0 && ms <= long.MaxValue / TimeSpan.TicksPerMillisecond ? ms / 1000 : null;

    internal static string FormatDuration(long? ms, bool longFormat = false)
    {
        if (ms is not > 0 || ElapsedSeconds(ms) is not { } seconds) return "—";
        return longFormat || seconds >= 3600
            ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
            : $"{seconds / 60}:{seconds % 60:00}";
    }

    internal static string PromptDuration(long? ms)
    {
        if (ElapsedSeconds(ms) is not { } total) return "—";
        if (total < 60) return $"{total} s";
        var hours = total / 3600;
        var minutes = total / 60 % 60;
        var seconds = total % 60;
        var parts = new List<string>(3);
        if (hours > 0) parts.Add($"{hours} h");
        if (minutes > 0) parts.Add($"{minutes} min");
        if (seconds > 0) parts.Add($"{seconds} s");
        return string.Join(" ", parts);
    }

    internal static string CompactTokens(long tokens) => $"{ShortNumber(tokens)} tok";

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024L) return $"{(bytes / 1024.0).ToString("0.#", Locale)} KB";
        if (bytes < 1024L * 1024L * 1024L) return $"{(bytes / (1024.0 * 1024.0)).ToString("0.##", Locale)} MB";
        return $"{(bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.##", Locale)} GB";
    }

    internal static string Fixed(double value, string format = "0.##") =>
        value.ToString(format, Locale);

    /// <summary>
    /// Parses user-entered decimal numbers tolerant of both Rioplatense ("1.500,50", "2,50")
    /// and US ("1,500.50", "2.50") formatting without corrupting thousands separators.
    /// </summary>
    internal static bool TryParseUserDecimal(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim().Replace("$", "").Replace(" ", "");
        if (s.Length == 0) return false;

        var lastDot = s.LastIndexOf('.');
        var lastComma = s.LastIndexOf(',');
        string normalized;
        if (lastDot >= 0 && lastComma >= 0)
        {
            normalized = lastComma > lastDot
                ? s.Replace(".", "").Replace(',', '.')
                : s.Replace(",", "");
        }
        else if (lastComma >= 0)
        {
            var commaCount = s.Count(c => c == ',');
            normalized = commaCount > 1 ? s.Replace(",", "") : s.Replace(',', '.');
        }
        else if (lastDot >= 0)
        {
            var dotCount = s.Count(c => c == '.');
            normalized = dotCount > 1 ? s.Replace(".", "") : s;
        }
        else
        {
            normalized = s;
        }

        return double.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    internal static string FormatPlanLabel(string? rawPlan, bool weeklyOnly, ProviderKind provider)
    {
        if (provider == ProviderKind.Antigravity)
            return weeklyOnly ? "Antigravity · Solo semanal" : "Antigravity";
        var norm = (rawPlan ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
        if (provider == ProviderKind.ClaudeCode)
        {
            var claudeBase = norm switch
            {
                "" or "claude" => "Claude Code",
                "free" => "Claude Free",
                "pro" => "Claude Pro",
                "max" => "Claude Max",
                "max5x" => "Claude Max 5×",
                "max20x" => "Claude Max 20×",
                "team" => "Claude Team",
                "enterprise" => "Claude Enterprise",
                "api" => "Claude API",
                _ => $"Claude {rawPlan!.Trim()}",
            };
            return weeklyOnly ? $"{claudeBase} · Solo semanal" : claudeBase;
        }
        var baseName = norm switch
        {
            "" => "ChatGPT",
            "free" => "ChatGPT Free",
            "plus" => "ChatGPT Plus",
            "pro" => "ChatGPT Pro",
            "prolite" or "pro100" or "prostandard" => "ChatGPT Pro 100",
            "promax" => "ChatGPT Pro Max",
            "team" => "ChatGPT Team",
            "business" => "ChatGPT Business",
            "enterprise" => "ChatGPT Enterprise",
            "edu" => "ChatGPT Edu",
            "go" => "ChatGPT Go",
            _ => "ChatGPT " + Locale.TextInfo.ToTitleCase(rawPlan!.Trim().Replace('_', ' ').Replace('-', ' ')),
        };
        return weeklyOnly ? $"{baseName} · Solo semanal" : baseName;
    }
}

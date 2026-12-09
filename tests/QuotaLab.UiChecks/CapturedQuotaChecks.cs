using System.Text.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Execution;

internal static class CapturedQuotaChecks
{
    internal static void Run()
    {
        var mixed = JsonSerializer.Deserialize<JsonElement>("""
            {
              "kind":"question", "sentAt":"2026-12-01T10:00:00Z", "endedAt":"2026-12-01T10:00:10Z",
              "quotaPools":["gemini","claude_gpt"], "observedRequests":2, "tokensObserved":570,
              "byPool":{
                "gemini":{
                  "kind":"question", "sentAt":"2026-12-01T10:00:00Z", "endedAt":"2026-12-01T10:00:10Z",
                  "quotaPools":["gemini"], "configuredModels":["Gemini"], "reasoningEfforts":["high"],
                  "observedRequests":1, "tokensObserved":160,
                  "observedCounts":{"input_tokens":100,"cached_input_tokens":30,"cache_write_input_tokens":10},
                  "tokenComposition":{"samples":1,"freshInput":100,"cacheRead":30,"cacheWrite":10,"output":20},
                  "quota":[{"pool":"gemini","minutes":300,"status":"observed","deltaPp":2,
                    "before":{"at":"2026-12-01T09:59:55Z"},"after":{"at":"2026-12-01T10:00:15Z"},
                    "resetsAt":"2026-12-01T11:00:00Z"}]
                },
                "claude_gpt":{
                  "kind":"question", "sentAt":"2026-12-01T10:00:00Z", "endedAt":"2026-12-01T10:00:10Z",
                  "quotaPools":["claude_gpt"], "configuredModels":["GPT"], "observedRequests":1, "tokensObserved":410,
                  "tokenComposition":{"samples":1,"freshInput":400,"cacheRead":0,"output":10}, "quota":[]
                }
              }
            }
            """);
        var other = JsonSerializer.Deserialize<JsonElement>("""
            {"kind":"question","quotaPools":["claude_gpt"],"sentAt":"2026-12-01T10:02:00Z",
             "observedRequests":3,"tokensObserved":999}
            """);
        var gemini = BenchmarkExecutionService.BuildCapturedCandidate([mixed, other], "Chat", ProviderKind.Antigravity, "gemini");
        if (gemini is not { Pool: "gemini", Model: "Gemini", Effort: "Alto", Calls: 1, TokensTotal: 160,
            CachedTokens: 30, CacheHitPct: 21.4, Short.ObservedDrop: 2, DurationMs: 10000 })
            throw new InvalidOperationException("La captura mezcló grupos o excluyó las escrituras del contexto de caché.");

        var gpt = BenchmarkExecutionService.BuildCapturedCandidate([mixed], "Chat", ProviderKind.Antigravity, "claude_gpt");
        if (gpt is not { Pool: "claude_gpt", Model: "GPT", Calls: 1, TokensTotal: 410,
            CachedTokens: 0, CacheHitPct: 0, Short.Status: "unavailable" })
            throw new InvalidOperationException("Se perdieron llamadas sin cuota o se tomó el saldo de otro grupo.");
        if (BenchmarkExecutionService.BuildCapturedCandidate([mixed, other], "Chat", ProviderKind.Antigravity, "claude_gpt") is not null)
            throw new InvalidOperationException("Se aceptó un turno abierto del grupo seleccionado.");
        if (BenchmarkExecutionService.BuildCapturedCandidate([mixed], "Chat", ProviderKind.Antigravity, null) is not null)
            throw new InvalidOperationException("Se atribuyó un chat mixto sin grupo elegido a un único saldo.");

        var codex = JsonSerializer.Deserialize<JsonElement>("""
            {"kind":"question","sentAt":"2026-12-01T10:00:00Z","endedAt":"2026-12-01T10:00:10Z",
             "observedRequests":2,"tokensObserved":155,
             "observedCounts":{"input_tokens":120,"cached_input_tokens":50},
             "tokenComposition":{"samples":1,"freshInput":60,"cacheRead":30,"cacheWrite":10,"output":20}}
            """);
        var crossing = JsonSerializer.Deserialize<JsonElement>("""
            {"kind":"question","sentAt":"2026-12-01T10:00:00Z","endedAt":"2026-12-01T10:00:10Z",
             "quota":[{"pool":"codex","minutes":300,"status":"observed","deltaPp":5,"crossedReset":true,
              "before":{"at":"2026-12-01T09:59:55Z"},"after":{"at":"2026-12-01T10:00:15Z"},
              "resetsAt":"2026-12-01T15:00:05Z"},
              {"pool":"codex","minutes":10080,"status":"observed","deltaPp":0,
              "before":{"at":"2026-12-01T09:59:55Z"},"after":{"at":"2026-12-01T10:00:15Z"},
              "resetsAt":"2026-12-04T15:00:05Z"}]}
            """);
        var captured = BenchmarkExecutionService.BuildCapturedCandidate([crossing], "Prompt", ProviderKind.Codex, null);
        if (captured is not { Short.Status: "reset", Short.Drop: null, Week.ObservedDrop: 0 })
            throw new InvalidOperationException("La captura sumó dos ventanas separadas por un reinicio.");
        var idle = JsonSerializer.Deserialize<JsonElement>("""
            {"kind":"question","sentAt":"2026-12-01T10:00:00Z","endedAt":"2026-12-01T10:00:10Z",
             "quota":[{"pool":"codex","minutes":300,"status":"observed","deltaPp":3.45,"activatedFromIdle":true,
              "before":{"at":"2026-12-01T09:59:55Z"},"after":{"at":"2026-12-01T10:00:15Z"},
              "resetsAt":"2026-12-01T15:00:02Z"}]}
            """);
        var fresh = BenchmarkExecutionService.BuildCapturedCandidate([idle], "Prompt", ProviderKind.Codex, null);
        if (fresh?.Measurement(false).ObservedDrop != 3.45)
            throw new InvalidOperationException("Se confundió la primera activación capturada del chat con un reinicio.");
        var next = fresh.Short with { Before = fresh.Short.After, After = fresh.Short.After!.Value.AddSeconds(20),
            ActivatedFromIdle = false, Drop = 1 };
        var combined = BenchmarkExecutionService.CombineReadings([next, fresh.Short], false);
        if (!combined.ActivatedFromIdle || combined.ObservedDrop != 4.45)
            throw new InvalidOperationException("Combinar la primera activación con otro turno perdió la fecha de inicio.");
        var first = gemini.Short;
        var second = first with { Before = first.After, After = first.After!.Value.AddSeconds(10) };
        foreach (var invalid in new[] { first with { Drop = -1 }, first with { Drop = 99 }, first with { After = first.Before } })
            if (BenchmarkExecutionService.CombineReadings([invalid, second], false).ObservedDrop.HasValue)
                throw new InvalidOperationException("Una combinación inválida produjo una baja observada.");
        if (BenchmarkExecutionService.CombineReadings([first, second], false).ObservedDrop != 4)
            throw new InvalidOperationException("Se descartaron lecturas consecutivas de la misma ventana.");

        var prompt = BenchmarkExecutionService.BuildCapturedCandidate([codex], "Prompt", ProviderKind.Codex, null);
        if (prompt is not { Pool: "codex", TokensTotal: 155, CachedTokens: 30, CacheHitPct: 30 })
            throw new InvalidOperationException("La captura debe conservar los totales y calcular la caché solo sobre las llamadas con desglose.");
    }
}

using System.IO;
using System.Text.Json;
using QuotaLab;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Collection;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Shared;

internal static class ModelCatalogChecks
{
    private static void CheckModelGrouping()
    {
        var catalog = new Dictionary<ProviderKind, BenchmarkModelOption[]>
        {
            [ProviderKind.Antigravity] = new[] { "Futuro", "o3-mini", "Sonnet", "Orchestrator Gemini", "Gemini Flash" }
                .Select(name => new BenchmarkModelOption(name, name, null, [new("default", name)])).ToArray(),
        };
        var options = VersusEngine.CollectOptions(new Dictionary<ProviderKind, JsonElement>(), [], catalog);
        var actual = options.Select(o => (o.Model, o.FamilyLabel, Ui.KnownModelMark(o.Model), o.QuotaPool));
        (string, string, string?, string)[] expected =
        [
            ("Orchestrator Gemini", "Antigravity · Gemini", "GeminiModelMark", "unknown"),
            ("Gemini Flash", "Antigravity · Gemini", "GeminiModelMark", "gemini"),
            ("Sonnet", "Antigravity · Claude", "ClaudeModelMark", "claude_gpt"),
            ("o3-mini", "Antigravity · GPT", "OpenAiModelMark", "claude_gpt"),
            ("Futuro", "Antigravity · Otros", null, "unknown"),
        ];
        if (!actual.SequenceEqual(expected) || Ui.KnownModelMark("Gemini, GPT") is not null)
            throw new Exception("El catálogo mezcló la familia visual con la cuota atribuible al modelo.");
    }

    internal static void Run()
    {
        CheckModelGrouping();
        const ProviderKind provider = ProviderKind.Codex;
        var unassigned = new VersusOption("new", ProviderKind.Antigravity, "", "", "Flux V2", "default", "", "flux-v2");
        if (unassigned.QuotaPool != "unknown" ||
            (unassigned with { Model = "Orchestrator Gemini" }).QuotaPool != "unknown" ||
            (unassigned with { Model = "Claude Sonnet" }).QuotaPool != "claude_gpt" ||
            (unassigned with { Pool = "gemini" }).QuotaPool != "gemini" ||
            new LabCandidate("Antigravity", "flux-v2", "", unassigned.QuotaPool).QuotaGroup() != null)
            throw new Exception("Una variante sin grupo comprobable no debe consumir la cuota de Gemini en los informes.");
        foreach (var alias in new[] { "default", "unspecified", "Sin especificar", "predeterminado", "Estándar", "Por defecto" })
            if (QuotaLab.Core.Formatting.Formatters.NormalizeEffortKey(alias) != "unspecified" ||
                QuotaLab.Core.Formatting.Formatters.EffortOrder(alias) != QuotaLab.Core.Formatting.Formatters.EffortOrder("unspecified"))
                throw new Exception($"El esfuerzo {alias} aparece como otra configuración en el historial.");
        var first = ModelCatalog.Parse(JsonSerializer.Deserialize<JsonElement>("""
            {"models":[
                {"id":"gpt-demo","label":"GPT Demo","efforts":[{"id":"low","variant":"gpt-demo"}]},
                {"id":"GPT-DEMO","label":"Alias","efforts":[{"id":"low","variant":"gpt-demo"},{"id":"high","variant":"gpt-demo"}]},
                {"id":"malo","efforts":[{"id":"bad","variant":"--mal"}]},
                {"id":"otro","efforts":[{"id":"-fallo","variant":"otro"}]},
                {"id":"--mal","efforts":[{"id":"high","variant":"otro"}]}
            ]}
            """));
        if (first is not { Length: 1 } || first[0].Label != "GPT Demo" || first[0].Efforts.Length != 2)
            throw new Exception("El catálogo debe consolidar modelos y conservar las variantes válidas.");
        var empty = ModelCatalog.Parse(JsonSerializer.Deserialize<JsonElement>("""{"models":[]}"""));
        if (empty is not { Length: 0 } || ModelCatalog.Parse(default) is not null ||
            ModelCatalog.Parse(JsonSerializer.Deserialize<JsonElement>("""{"models":[{"id":"--mal"}]}""")) is not null)
            throw new Exception("Una respuesta incompleta no debe borrar la lista, una lista vacía explícita sí.");
        var sharedLabel = ModelCatalog.Parse(JsonSerializer.Deserialize<JsonElement>("""
            {"models":[
                {"id":"a","label":"Duplicado","efforts":[{"variant":"a"}]},
                {"id":"b","label":"Duplicado","efforts":[{"variant":"b"}]},
                {"id":"c","label":"a","efforts":[{"variant":"c"}]},
                {"id":"c","label":"Desactualizado","source":"pricing","efforts":[{"variant":"incorrecto","id":"ultra"}]}
            ]}
            """));
        if (sharedLabel is not { Length: 3 } || !sharedLabel.Select(m => m.Label).SequenceEqual(["a", "b", "c"]) ||
            sharedLabel[2].Efforts.Length != 1)
            throw new Exception("Modelos distintos no deben fusionarse por nombre ni tomar variantes de la tabla de precios.");
        string? Record(string account, params BenchmarkModelOption[] options) =>
            ModelCatalogStore.Record(provider, account, options);
        var next = new BenchmarkModelOption("gpt-example", "GPT Example", null, [new("default", "gpt-example")]);
        if (Record("a", first) is not null || Record("a", first[0] with { Label = "Otro nombre" }) is not null ||
            Record("a", first[0], next with { Source = "pricing" }) is not null || Record("a") is not null)
            throw new Exception("La referencia inicial, un alias, una tarifa y un fallo de lectura no son lanzamientos.");
        var notice = Record("a", first[0], next);
        if (notice is null || !notice.Contains("GPT Example") || !notice.Contains("Codex") || notice.Contains("Demo") ||
            Record("a", next) is not null || Record("a", next, first[0]) is not null || Record("b", next, first[0]) is not null ||
            ModelCatalogStore.Record(ProviderKind.Antigravity, "a", [next]) is not null)
            throw new Exception("El aviso de modelo nuevo debe aparecer una vez y respetar la cuenta y el proveedor.");
        var local = ModelCatalog.DescribeNew(ProviderKind.ClaudeCode, [next with { Source = "local" }]);
        var configured = ModelCatalog.DescribeNew(ProviderKind.ClaudeCode, [next with { Source = "configured" }]);
        if (local?.Contains("historial") != true || configured?.Contains("configuración") != true)
            throw new Exception("Un modelo recién visto en un chat o en la configuración no confirma que el proveedor lo ofrezca.");
        var agent = new ProviderState(provider)
        {
            CurrentAnalytics = JsonSerializer.Deserialize<JsonElement>("""
                {"periods":{"30d":{"byModelEffort":[
                    {"model":"gpt-uno","tokens":200,"usd":0},{"model":"gpt-uno","tokens":10,"usd":0.1},
                    {"model":"gpt-dos","tokens":50,"usd":null},{"model":"MODEL_M977","tokens":10,"usd":null},
                    {"model":"gpt-tres","tokens":80,"usd":0.3,"tokenSamples":3,"pricedRequests":2}
                ]}}}
                """)
        };
        var sources = MainWindow.DescribeSource(agent);
        if (!sources.Contains("gpt-uno, gpt-dos y gpt-tres") || sources.Contains("MODEL_M977") ||
            !sources.Contains("sin modelo identificado") || !sources.Contains("algunas llamadas · gpt-dos y gpt-tres"))
            throw new Exception("Agentes debe distinguir un precio cero, un costo ausente y una llamada sin identificar.");
        agent.CurrentAnalytics = default;
        if (MainWindow.DescribeSource(agent) != "")
            throw new Exception("Una cuenta nueva no debe heredar modelos de la anterior.");
        agent.SourceEvidence = JsonSerializer.Deserialize<JsonElement>("""
            {"historyCoverage":{"scannedFiles":1,"discoveredFiles":1},
             "tokenRecords":{"sameAccount":{"observedRequests":1}}}
            """);
        var activity = MainWindow.DescribeSource(agent);
        if (!activity.Contains("Archivos leídos · 1 de 1") || !activity.Contains("1 llamada en 24 h"))
            throw new Exception($"El recuento de actividad no respeta el singular. {activity}");
        var prices = MainWindow.DescribePricing(JsonSerializer.Deserialize<JsonElement>("""
            {"builtInVersion":"2026-12-15","externalModels":1,"syncedAt":"2026-12-21T21:00:00Z"}
            """));
        if (!prices.Contains("15/12/2026") || !prices.Contains("Precios externos para 1 modelo ·") ||
            !prices.Contains("Última sincronización") ||
            prices.Contains("modelos actualizados"))
            throw new Exception($"La cobertura de precios no es un recuento de modelos nuevos. {prices}");
        if (MainWindow.DescribePricing(default).Contains("modelo"))
            throw new Exception("Sin una lista de precios externa no se conoce su cobertura.");
        var custom = MainWindow.DescribePricing(JsonSerializer.Deserialize<JsonElement>("""
            {"builtInVersion":"local-2","externalModels":0,"syncedAt":"2026-12-21T21:00:00Z"}
            """));
        if (!custom.Contains("local-2") || !custom.Contains("Sin precios externos"))
            throw new Exception("Una versión personalizada debe conservar su nombre y su cobertura real.");
        var known = Directory.GetFiles(Path.Combine(AppConfig.Current.DataDir, "config", "models"), "Codex-*.json");
        if (known.Length != 2 || known.Any(path => File.ReadAllText(path).Contains("GPT Example")))
            throw new Exception("La referencia del catálogo debe conservar solo identificadores técnicos separados por cuenta.");
        foreach (var path in known) File.WriteAllText(path, "{");
        if (Record("a", first[0], next, next with { Id = "otro" }) is not null)
            throw new Exception("Una referencia ilegible debe reconstruirse sin presentar novedades falsas.");
    }
}

using System.IO;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;

namespace QuotaLab.Modules.Benchmarks.Domain;

/// <summary>
/// Dynamically loads the benchmark task catalog from externalized config/benchmarks.json
/// (with optional user override in %LOCALAPPDATA%\QuotaLab\config\benchmarks.json)
/// and enriches tasks with local observed pass history.
/// </summary>
internal static class BenchmarkCatalog
{
    private static readonly Lazy<TaskTemplate[]> LoadedTasks = new(LoadTasks);

    internal static TaskTemplate[] Tasks => LoadedTasks.Value;

    internal static TaskTemplate[] GetEnriched(IEnumerable<BenchmarkRun> runs, Func<TaskTemplate, bool> predicate)
    {
        var byTask = runs
            .GroupBy(r => r.Task, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        return Tasks
            .Where(predicate)
            .Select(task =>
            {
                var result = byTask.TryGetValue(task.Id, out var history) ? BenchmarkDecisions.Difficulty(history) : null;
                return task with { EmpiricalSummary = result };
            })
            .OrderBy(t => t.DifficultyRank)
            .ToArray();
    }

    private static TaskTemplate[] LoadTasks()
    {
        if (AppConfig.FindConfigFile("benchmarks.json") is { } path)
        {
            var parsed = ParseCatalogFile(path);
            if (parsed.Length > 0) return [.. parsed, .. LoadHard51()];
        }
        return [FallbackCustomTask()];
    }

    private static TaskTemplate[] LoadHard51()
    {
        if (AppConfig.FindConfigFile("hard51.json") is not { } path) return [];
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(path));
            var cases = manifest.RootElement.Rows("tasks").ToArray();
            if (cases.Length != 51) return [];
            return cases.Select((item, index) =>
            {
                var key = $"hard51-{index + 1:00}";
                var name = $"{item.Text("repo")} · {item.Text("title")}";
                var checks = $"Docker local · {item.Get("mb")} MiB de descarga inicial. Hasta 50 min por modelo, en serie. " +
                    "El caso pasa si se cumplen todas las verificaciones en una segunda copia limpia.";
                var source = $"https://github.com/scaleapi/SWE-bench_Pro-os/blob/{manifest.RootElement.Text("revision")}/v2/tasks/{item.Text("id")}/instruction.md";
                return new TaskTemplate($"native/{key}", name, source, checks, NativeTask: key,
                    DifficultyRank: 3, DifficultyLabel: "HARD-51 · Local", Category: "HARD-51",
                    Methodology: "SWE-bench Pro V2 · Protocolo local sin red en los contenedores. El resultado no es oficial.",
                    RequiredRuntime: "docker", QueueLabel: name);
            }).ToArray();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    internal static TaskTemplate[] ParseCatalogFile(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return [];

            var tbVersion = root.Text("terminalBenchVersion") ?? AppConfig.Current.Benchmarks.HarborTerminalBenchVersion;
            var tbUrlTpl = root.Text("terminalBenchUrlTemplate") ?? "https://github.com/harbor-framework/terminal-bench/tree/v{version}/tasks/{task}";
            var atlasRev = root.Text("sweAtlasRevision") ?? "";
            var atlasUrlTpl = root.Text("sweAtlasUrlTemplate") ?? "https://huggingface.co/datasets/ArtificialAnalysis/SWE-Atlas-QnA-AA/tree/{revision}";

            var methods = root.Get("methodologies");
            var nativeMethod = methods.Text("native") ?? "Entorno temporal aislado sin red con tests ocultos.";
            var dockerMethod = methods.Text("docker") ?? "Verificador oficial en contenedor separado sin red.";
            var manualNetMethod = methods.Text("manualNetwork") ?? "Captura manual en entorno local.";
            var atlasMethod = methods.Text("sweAtlas") ?? "Evaluación manual contra la rúbrica oficial de SWE-Atlas.";
            var customMethod = methods.Text("custom") ?? "Copia el proyecto a un entorno temporal aislado.";

            var list = new List<TaskTemplate>();
            foreach (var item in root.Rows("tasks"))
            {
                var kind = (item.Text("kind") ?? "").Trim().ToLowerInvariant();
                var key = (item.Text("key") ?? "").Trim();
                var label = (item.Text("label") ?? "").Trim();
                var checks = (item.Text("checks") ?? "").Trim();
                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(label)) continue;

                var rank = (int)(item.Count("difficultyRank") ?? 2);
                var diffLabel = item.Text("difficultyLabel") ?? "Media";
                var needsNet = item.Get("needsLocalNetwork").ValueKind == JsonValueKind.True;
                var supportsAgy = item.Get("supportsAntigravity").ValueKind != JsonValueKind.False;
                var criteria = item.Count("criteria") is { } c ? (int?)c : null;
                var customMethodology = item.Text("methodology");
                var category = item.Text("category")?.Trim() is { Length: > 0 } name ? name : "Otras tareas";
                var explicitRuntime = (item.Text("runtime") ?? "").Trim().ToLowerInvariant();
                var inferredRuntime = !string.IsNullOrEmpty(explicitRuntime)
                    ? explicitRuntime
                    : label.Contains("(Node", StringComparison.OrdinalIgnoreCase) ? "node"
                    : label.Contains("(Python", StringComparison.OrdinalIgnoreCase) ? "python"
                    : "any";

                switch (kind)
                {
                    case "native":
                        list.Add(new TaskTemplate(
                            $"native/{key}", label, "", checks,
                            NativeTask: key,
                            DifficultyRank: rank,
                            DifficultyLabel: diffLabel,
                            Category: category,
                            Methodology: customMethodology ?? nativeMethod,
                            SupportsAntigravity: supportsAgy,
                            RequiredRuntime: inferredRuntime,
                            QueueLabel: item.Text("queueLabel")));
                        break;

                    case "custom":
                        list.Add(new TaskTemplate(
                            key, label, "", checks,
                            IsCustom: true,
                            DifficultyRank: rank,
                            DifficultyLabel: diffLabel,
                            Category: category,
                            Methodology: customMethodology ?? customMethod,
                            SupportsAntigravity: supportsAgy,
                            RequiredRuntime: "any"));
                        break;

                    case "terminal":
                        var source = tbUrlTpl.Replace("{version}", tbVersion, StringComparison.Ordinal)
                            .Replace("{task}", key, StringComparison.Ordinal);
                        list.Add(new TaskTemplate(
                            $"terminal-bench@{tbVersion}/{key}", label, source, checks,
                            HarborTask: key,
                            NeedsLocalNetwork: needsNet,
                            DifficultyRank: rank,
                            DifficultyLabel: diffLabel,
                            Category: category,
                            Methodology: customMethodology ?? (needsNet ? manualNetMethod : dockerMethod),
                            SupportsAntigravity: supportsAgy,
                            RequiredRuntime: "docker",
                            QueueLabel: item.Text("queueLabel")));
                        break;

                    case "atlas":
                        var atlasSource = atlasUrlTpl.Replace("{revision}", atlasRev, StringComparison.Ordinal);
                        var fullChecks = criteria.HasValue
                            ? $"Buscá la fila {key} y usá su commit fijado. {checks} Rúbrica oficial de {criteria} criterios."
                            : checks;
                        list.Add(new TaskTemplate(
                            $"swe-atlas-qna-aa@{atlasRev}/{key}", label, atlasSource, fullChecks,
                            Criteria: criteria ?? 9,
                            DifficultyRank: rank,
                            DifficultyLabel: diffLabel,
                            Category: category,
                            Methodology: customMethodology ?? atlasMethod,
                            SupportsAntigravity: supportsAgy));
                        break;
                }
            }
            return [.. list];
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static TaskTemplate FallbackCustomTask() => new(
        "custom/user-task",
        "[Personalizado] Desde cero con tests ocultos o revisión visual",
        "",
        "Escribí una consigna para empezar desde cero. Para comparar cambios en un proyecto existente, abrilo en Laboratorio.",
        IsCustom: true,
        DifficultyRank: 4,
        DifficultyLabel: "Personalizada",
        Methodology: "Parte de una carpeta vacía. Reserva los tests para la evaluación o guarda archivos para revisar. Toma lecturas de cuota antes y después.");
}

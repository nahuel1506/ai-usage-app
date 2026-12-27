using System.IO;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;

internal static class ProviderDiscoveryChecks
{
    internal static void Run()
    {
        CheckIdentities();
        CheckReaderAvailability();
        CheckRuntimeSelection();
        CheckConcurrentLookup().GetAwaiter().GetResult();
        CheckFailedLookup().GetAwaiter().GetResult();
        CheckSupersededFailure().GetAwaiter().GetResult();
    }

    private static void CheckIdentities()
    {
        var contracts = new Dictionary<ProviderKind, (string Tag, string Name, string Cli, string Pool, string Flag)>
        {
            [ProviderKind.Codex] = ("codex", "Codex", "Codex", "codex", "--codex"),
            [ProviderKind.Antigravity] = ("antigravity", "Antigravity", "Antigravity", "gemini", "--agy"),
            [ProviderKind.ClaudeCode] = ("claude", "Claude Code", "Claude", "claude", "--claude"),
        };
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            var contract = contracts[kind];
            var tool = ProviderCli.For(kind);
            if ((kind.Tag(), kind.DisplayName(), kind.CliName(), kind.DefaultPool(), tool.Argument) != contract)
                throw new InvalidOperationException($"Cambió la identidad de {kind}.");
            foreach (var name in new[] { contract.Tag, contract.Cli, contract.Name, kind.ToString() })
                if (!ProviderKindExtensions.TryParseName(name, out var parsed) || parsed != kind)
                    throw new InvalidOperationException($"No se reconoció {name} como {kind}.");
        }
        if (ProviderKindExtensions.TryParseName("futuro", out _) ||
            !ProviderKindExtensions.TryParseName("claude-code", out var alias) || alias != ProviderKind.ClaudeCode ||
            ProviderKind.Antigravity.ModelPool("futuro") is not null)
            throw new InvalidOperationException("Una identidad desconocida no acredita un grupo de cuota.");
    }

    private static void CheckReaderAvailability()
    {
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            var state = new ProviderState(kind) { Detected = true, SetupError = "Configuración" };
            if (!state.NeedsReader) throw new InvalidOperationException("El historial local no acredita un ejecutable.");
            state.RecordReaderResult(true, null);
            if ((kind == ProviderKind.Antigravity) != state.ReaderAvailable || state.SetupError is not null)
                throw new InvalidOperationException("Solo agy puede confirmar el lector sin una ruta local.");
            state.SetCliPath("lector");
            state.RecordReaderResult(false, "temporal");
            if (state.NeedsReader) throw new InvalidOperationException("Un error temporal descartó el ejecutable.");
            state.RecordReaderResult(false, ProviderCli.For(kind).MissingReason);
            if (state.CliPath is not null || !state.NeedsReader || !state.Detected)
                throw new InvalidOperationException("La ausencia del lector debe conservar el origen y su historial.");
        }
    }

    private static void CheckRuntimeSelection()
    {
        var folder = Directory.CreateTempSubdirectory("quotalab-discovery-");
        var key = "TEST_" + Guid.NewGuid().ToString("N");
        string Create(string name)
        {
            var file = Path.Combine(folder.FullName, name + ".exe");
            File.WriteAllText(file, "fixture");
            return file;
        }
        static IEnumerable<string> UnexpectedScan() =>
            Enumerable.Range(0, 1).Select<int, string>(_ => throw new InvalidOperationException("Búsqueda innecesaria en disco."));

        try
        {
            var selected = Create("manual");
            var portable = Create("portable");
            var installed = Create("system");
            Environment.SetEnvironmentVariable($"AIUSAGE_{key}_BIN", selected);
            Environment.SetEnvironmentVariable($"QUOTALAB_{key}_BIN", installed);
            var paths = new RuntimeDiscovery(key, selected, portable, UnexpectedScan());
            if (paths.SelectInterpreter(path => path == portable) != (installed, portable) ||
                paths.Source(installed) != "Variable de entorno" || !paths.HasManualOverride)
                throw new InvalidOperationException("La ruta explícita debe poder diferir de la ruta del sandbox.");

            Environment.SetEnvironmentVariable($"QUOTALAB_{key}_BIN", null);
            paths = new RuntimeDiscovery(key, null, portable, UnexpectedScan());
            if (paths.First != selected || paths.HasManualOverride)
                throw new InvalidOperationException("Se perdió la variable de entorno anterior.");

            Environment.SetEnvironmentVariable($"AIUSAGE_{key}_BIN", null);
            paths = new RuntimeDiscovery(key, selected, portable, [selected, installed]);
            var calls = new List<string>();
            var result = paths.SelectInterpreter(path => { calls.Add(path); return false; });
            if (result != (selected, (string?)null) || !calls.SequenceEqual([selected, portable, installed]) ||
                paths.Source(selected) != "Ruta manual")
                throw new InvalidOperationException("Cambió la prioridad o se revisaron permisos dos veces.");

            paths = new RuntimeDiscovery(key, "missing-" + key, portable, [installed]);
            if (paths.SelectInterpreter(path => path == installed) != (installed, installed) ||
                paths.SelectInterpreter(_ => false) != (portable, (string?)null) ||
                paths.First != portable || paths.Source(portable) != "Portable QuotaLab")
                throw new InvalidOperationException("Se perdió el respaldo de la instalación portable o del sistema.");
        }
        finally
        {
            Environment.SetEnvironmentVariable($"QUOTALAB_{key}_BIN", null);
            Environment.SetEnvironmentVariable($"AIUSAGE_{key}_BIN", null);
            folder.Delete(recursive: true);
        }
    }

    private static async Task CheckConcurrentLookup()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var searches = 0;
        var cache = new CliPathCache(() =>
        {
            Interlocked.Increment(ref searches);
            started.TrySetResult();
            return pending.Task;
        }, path => path is "manual" or "fresh");
        var first = cache.GetAsync();
        var second = cache.GetAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        cache.Set(" manual ");
        pending.SetResult("outdated");
        if (await first.ConfigureAwait(false) != "manual" || await second.ConfigureAwait(false) != "manual" ||
            await cache.GetAsync().ConfigureAwait(false) != "manual" || searches != 1)
            throw new InvalidOperationException("Un escaneo pendiente reemplazó la selección manual o se inició dos veces.");
        pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        cache.Set(null);
        var rescan = cache.GetAsync();
        pending.SetResult("fresh");
        if (await rescan.ConfigureAwait(false) != "fresh" || searches != 2)
            throw new InvalidOperationException("La búsqueda explícita conservó la ruta anterior.");
    }

    private static async Task CheckSupersededFailure()
    {
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new CliPathCache(() => pending.Task, path => path == "manual");
        var scan = cache.GetAsync();
        cache.Set("manual");
        pending.SetException(new IOException("Falló la detección automática que ya se reemplazó."));
        if (await scan.ConfigureAwait(false) != "manual")
            throw new InvalidOperationException("La selección manual debe prevalecer ante un error del escaneo anterior.");
    }

    private static async Task CheckFailedLookup()
    {
        var attempts = 0;
        var cache = new CliPathCache(() => ++attempts switch
        {
            1 => throw new IOException("Prueba"),
            2 => Task.FromResult<string?>(null),
            _ => Task.FromResult<string?>("found"),
        }, path => path is "found");
        try
        {
            await cache.GetAsync().ConfigureAwait(false);
            throw new InvalidOperationException("Se ocultó el error de lectura.");
        }
        catch (IOException) { }
        if (await cache.GetAsync().ConfigureAwait(false) is not null ||
            await cache.GetAsync().ConfigureAwait(false) != "found" ||
            await cache.GetAsync().ConfigureAwait(false) != "found" || attempts != 3)
            throw new InvalidOperationException("Los fallos se deben poder reintentar y la ruta válida se debe reutilizar.");
    }
}

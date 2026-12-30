using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;

namespace QuotaLab.Modules.Collection;

internal sealed class Collector
{
    internal static int IntervalSeconds => AppConfig.Current.Collector.IntervalSeconds;

    private readonly ProviderKind provider;
    private readonly string script;

    internal Collector(ProviderKind provider)
    {
        this.provider = provider;
        script = FindScript(provider.Tag() + "-poc.mjs");
    }

    internal static string FindScript(string fileName) =>
        AppConfig.FindBundledFile("poc", fileName)
        ?? throw new FileNotFoundException($"No se encontró la sonda {fileName} en la carpeta del proyecto.");

    internal async Task<Process> StartAsync(bool watch, bool quotaOnly = false, bool benchmarkModels = false)
    {
        // Collectors run locally. The benchmark sandbox may prefer an older system Node.
        var nodeBin = AppConfig.Current.ResolveNode();
        if (!File.Exists(nodeBin))
            nodeBin = RuntimeManager.InspectById("node").ExecutablePath ?? nodeBin;
        var start = new ProcessStartInfo(nodeBin)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(script)!,
        };
        start.Environment["QUOTALAB_DATA_DIR"] = AppConfig.Current.DataDir;
        start.ArgumentList.Add(script);
        start.ArgumentList.Add("--json");
        if (benchmarkModels) start.ArgumentList.Add("--benchmark-models");
        else if (quotaOnly) start.ArgumentList.Add("--quota-only");
        else
        {
            start.ArgumentList.Add("--details");
            start.ArgumentList.Add("--question-previews");
            start.ArgumentList.Add("--session-view");
            start.ArgumentList.Add("--desktop-stream");
            if (watch) start.ArgumentList.Add("--reuse-reports");
        }
        if (watch)
        {
            start.ArgumentList.Add("--watch");
            start.ArgumentList.Add("--interval");
            start.ArgumentList.Add(IntervalSeconds.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--stop-on-stdin-close");
        }
        var cli = ProviderCli.For(provider);
        if (await cli.GetPathAsync().ConfigureAwait(false) is { } path)
        {
            start.ArgumentList.Add(cli.Argument);
            start.ArgumentList.Add(path);
        }
        if (cli.FindHome() is { } home)
        {
            start.ArgumentList.Add("--home");
            start.ArgumentList.Add(home);
        }
        return Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el colector.");
    }

    internal static async Task StopAsync(Process process)
    {
        if (process.HasExited) return;
        try { process.StandardInput.Close(); } catch (IOException) { }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(AppConfig.Current.Collector.StopTimeoutSeconds));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
    }

    internal static JsonDocument? OpenFrame(string line)
    {
        if (string.IsNullOrEmpty(line) || line.Length > AppConfig.Current.Collector.MaxJsonLineBytes) return null;
        try
        {
            var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
            return null;
        }
        catch (JsonException) { return null; }
    }
}

using System.Windows;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;

namespace QuotaLab;

public partial class MainWindow
{
    private bool requestedVersusCatalogs;
    private Task? catalogRefresh;
    private bool LoadingVersusCatalogs => catalogRefresh is not null;
    private string catalogNotice = "";

    private void ForgetModelCatalog(ProviderKind? provider = null)
    {
        requestedVersusCatalogs = false;
        if (provider.HasValue) versusLiveCatalogs.Remove(provider.Value);
        else versusLiveCatalogs.Clear();
        catalogNotice = "";
        labEditor?.InvalidateCatalog();
        if (IsVersusVisible && !benchmarkSuiteRunning) RenderVersus();
    }

    // Both editors await the same read, including when switching tabs mid-refresh.
    private async Task EnsureVersusCatalogsAsync(bool reload = false)
    {
        if (catalogRefresh is { } pending)
        {
            await pending;
            return;
        }
        if (benchmarkSuiteRunning || requestedVersusCatalogs && !reload) return;
        catalogRefresh = ReadModelCatalogsAsync(reload);
        UpdateBenchmarkControls();
        try { await catalogRefresh; }
        finally
        {
            catalogRefresh = null;
            if (IsVersusVisible) RenderVersus();
            else UpdateBenchmarkControls();
        }
    }

    private async Task ReadModelCatalogsAsync(bool reload)
    {
        var messages = new List<string>();
        do
        {
            requestedVersusCatalogs = true;
            messages.Clear();
            var fetches = DetectedProviders().Select(s => s.Kind).Where(CanRunProvider).Select(async kind =>
            {
                var root = await BenchmarkExecutionService.ReadProviderAsync(kind, models: true, GetOrCreateCollector);
                return (kind, options: ModelCatalog.Parse(root));
            });
            var catalogs = await Task.WhenAll(fetches);
            if (!requestedVersusCatalogs) continue; // Account changed while the CLI was running.
            foreach (var (kind, options) in catalogs)
            {
                if (!requestedVersusCatalogs) break;
                if (options is null)
                {
                    var fallback = versusLiveCatalogs.GetValueOrDefault(kind) is { Length: > 0 }
                        ? " Se conserva la última lista." : " Revisá la conexión y volvé a intentar.";
                    messages.Add($"No se pudo actualizar el catálogo de {kind.DisplayName()}.{fallback}");
                    continue;
                }
                versusLiveCatalogs[kind] = options;
                if (options.Length == 0)
                {
                    messages.Add($"{kind.DisplayName()} no informó modelos en esta consulta.");
                    continue;
                }
                var account = providers[kind].AccountScope;
                var notice = await Task.Run(() => ModelCatalogStore.Record(kind, account, options));
                if (notice is not null) messages.Add(notice);
                var priceOnly = options.Where(m => m.Source == "pricing").ToArray();
                if (priceOnly.Length > 0)
                    messages.Add($"Solo en la lista de precios de {kind.DisplayName()} · {ModelCatalog.DescribeNames(priceOnly)}. Acceso sin confirmar.");
            }
            if (catalogs.Length == 0) messages.Add("No se detectaron proveedores. Revisá la conexión en Configuración.");
        }
        while (!requestedVersusCatalogs && !closing);
        catalogNotice = messages.Count > 0 ? string.Join(Environment.NewLine, messages)
            : reload ? "Catálogo actualizado. No se detectaron modelos nuevos." : "";
    }
}

using System.IO;
using System.Text.Json;
using System.Windows;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;

namespace QuotaLab;

public partial class MainWindow
{
    private static string ChatTaskName(string id)
    {
        var task = BenchmarkCatalog.Tasks.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        return task?.QueueLabel ?? task?.Label ?? VersusEngine.ShortTaskName(id);
    }

    private void OpenEffortGuide(HierarchyRenderer.EffortRequest request) =>
        OpenEffortGuide((FrameworkElement)request.OriginalSource, request.Model, request.Weekly);

    private void OpenEffortGuide(FrameworkElement anchor, string? model, bool weekly, string? task = null)
    {
        var guide = new EffortGuideController(model, activeProvider, weekly, ChatTaskName, task).View;
        if (!ActivityDialogs.IsOpen)
        {
            guide.Back.Visibility = Visibility.Collapsed;
            guide.Heading.HorizontalAlignment = HorizontalAlignment.Left;
            guide.Heading.Margin = default;
        }
        guide.Back.Click += (_, _) => ActivityDialogs.Back();
        guide.Close.Click += (_, _) => ActivityDialogs.Close();
        ActivityDialogs.Open(anchor, "Comparar esfuerzos", 810, guide);
        LoadEffortGuide(guide);
    }

    private void LoadEffortGuide(EffortGuideView guide)
    {
        var controller = guide.Controller;
        var revision = controller.BeginLoad();
        LoadChatComparison(() => ActivityDialogs.CurrentContent == guide && controller.Revision == revision,
            runs => ModelPerformance.ByEffort(BenchmarkComparisons.LatestRounds(runs, null)),
            groups => controller.Populate(groups, benchmarkApiCosts), controller.Unavailable);
    }

    private void LoadSkillBenchmarks(SkillCardView card)
    {
        var name = card.SkillName.Text;
        var slot = card.BenchmarkSlot;
        var loading = RankingTable.Text("Buscando pruebas comparables…", 12, "TextMuted");
        slot.Child = loading;
        LoadChatComparison(() => ActivityDialogs.CurrentContent == card && slot.Child == loading,
            runs => BenchmarkComparisons.ForSkill(name, runs, null), cases =>
            {
                var comparison = new SkillComparisonView(cases, ChatTaskName);
                comparison.TrialRequested += run => OpenSkillTrial(card, name, run);
                slot.Child = comparison;
                if (cases.Length > 0) comparison.UpdatePrices(benchmarkApiCosts);
            }, error => slot.Child = RankingTable.Text(error, 12, "TextMuted"));
    }

    // Open the local journal on demand without mounting Benchmarks. Ignore results
    // if navigation or an account change superseded this particular request.
    private async void LoadChatComparison<T>(Func<bool> active, Func<IEnumerable<BenchmarkRun>, T[]> select,
        Action<T[]> show, Action<string> unavailable)
    {
        try
        {
            var local = await Task.Run(() => BenchmarkStore.ReadResultScopes().Local).ConfigureAwait(false);
            var current = await Dispatcher.InvokeAsync(() => !closing && active() ? local.Where(IsCurrentBenchmark).ToArray() : null);
            if (current == null) return;
            var results = await Task.Run(() =>
            {
                var excluded = GeneralRanking.Unfinished(local);
                return select(current.Where(r => !excluded.ContainsKey(r)));
            }).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (closing || !active()) return;
                if (results.Length != 0) _ = EnsureBenchmarkApiCostsAsync(local);
                show(results);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (!closing && active()) unavailable("No se pudo leer el historial de Benchmarks.");
            });
        }
    }
}

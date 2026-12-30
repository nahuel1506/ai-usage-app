using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkBatchReport : UserControl
{
    private IReadOnlyDictionary<string, BenchmarkApiCost> costs = new Dictionary<string, BenchmarkApiCost>();
    internal BenchmarkRun[] Runs { get; private set; } = [];
    internal TaskTemplate[] Tasks { get; private set; } = [];
    internal event Action<BenchmarkRun>? AttemptRequested;

    private bool partial;

    public BenchmarkBatchReport()
    {
        InitializeComponent();
        QuotaNotice.Changed += RenderModels;
    }

    internal void Clear()
    {
        Runs = [];
        Tasks = [];
        costs = new Dictionary<string, BenchmarkApiCost>();
        Models.Children.Clear();
        AccountTotals.Children.Clear();
        SkillComparison.Child = null;
        QuotaNotice.Update([]);
        partial = false;
        Metadata.Text = Caption.Text = "";
    }

    internal void Show(BenchmarkRun[] runs, IReadOnlyDictionary<string, BenchmarkApiCost> prices)
    {
        if (runs.Length == 0) return;
        QuotaNotice.Update([]);
        Runs = runs = BenchmarkBatch.Latest(runs);
        var ids = runs.Select(r => r.Task).Distinct().ToArray();
        Tasks = BenchmarkCatalog.Tasks.Where(t => ids.Contains(t.Id)).ToArray();
        var count = ids.Length == 1 ? "1 prueba" : $"{ids.Length} pruebas";
        var attempts = runs.Length == 1 ? "1 corrida" : $"{runs.Length} corridas";
        var reason = BenchmarkBatch.IncompleteReason(runs);
        partial = reason != null;
        if (runs.Max(r => r.Trial?.SuiteSize) is { } total && total > runs.Length)
            attempts = $"{runs.Length} de {total} corridas";
        Metadata.Text = (partial ? $"{reason} · " : "") + $"{count} · {runs.Min(r => r.Attempt.Sent).ToLocalTime():dd/MM/yyyy HH:mm} · {attempts}";
        Criteria.Visibility = Tasks.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RepeatButton.Visibility = !partial && Tasks.Select(t => t.Id).Distinct().Count() == ids.Length &&
            Tasks.All(t => t.CanRunIsolated && !t.IsCustom) && runs.All(r => r.Origin == BenchmarkRun.Suite)
            ? Visibility.Visible : Visibility.Collapsed;
        Caption.Text = partial ? "Consumo de las corridas registradas. Falta completar la tanda para calcular el resultado global."
            : runs.Select(r => r.IsOptimization).Distinct().Count() > 1
            ? "Aciertos y calidad se muestran por separado. El consumo corresponde a todas las corridas."
            : (runs[0].IsOptimization ? "Calidad media" : "Aciertos medios") + " por prueba y consumo total de cada configuración";
        SkillComparison.Child = partial ? null : PairedSkill(runs);
        RenderPrices(prices);
        Scroll.ScrollToTop();
    }

    private SkillComparisonView? PairedSkill(BenchmarkRun[] runs)
    {
        if (runs.Any(r => r.Trial?.ComparesSkills != true || r.Trial.SkillNames is { Length: > 1 })) return null;
        var names = runs.SelectMany(r => r.Trial!.SkillNames ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (names is not [var skill]) return null;
        var cases = BenchmarkComparisons.ForSkill(skill, runs, null).Where(c => c.Without != null).ToArray();
        if (cases.Length == 0) return null;
        return new SkillComparisonView(cases,
            id => Tasks.FirstOrDefault(t => t.Id == id)?.QueueLabel ?? VersusEngine.ShortTaskName(id), skill);
    }

    internal void RenderPrices(IReadOnlyDictionary<string, BenchmarkApiCost> prices)
    {
        costs = prices;
        if (SkillComparison.Child is SkillComparisonView skill) skill.UpdatePrices(prices);
        AccountTotals.Children.Clear();
        QuotaNotice.Update(Runs.Select(r => new BenchmarkQuotaSplit.Entry(r.RunId ?? "",
            r.Attempt.Short, r.Attempt.Week, r.RunId != null && string.IsNullOrEmpty(r.RunStatus)
                ? prices.GetValueOrDefault(r.RunId) : null)).ToArray());
        foreach (var scope in Runs.GroupBy(BenchmarkBatch.Scope))
            AccountTotals.Children.Add(UsageStrip(scope.ToArray(), prices));
        RenderModels();
    }

    private void RenderModels()
    {
        Models.Children.Clear();
        foreach (var group in Runs.GroupBy(GeneralRanking.ConfigurationId))
            Models.Children.Add(ModelRow(group.ToArray()));
    }

    private Border ModelRow(BenchmarkRun[] runs)
    {
        var attempt = runs[0].Attempt;
        var values = BenchmarkBatch.Sum(runs, costs);
        var group = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var score = BenchmarkBatch.Score(runs);
        var labelText = score == null ? "—" : runs[0].IsOptimization
            ? Fixed(score.Value, "0.##") + " / 100" : Fixed(score.Value, "0.#") + " %";
        var result = Text(labelText, 17, "AccentPrimary");
        result.Margin = new Thickness(16, 0, 0, 0);
        DockPanel.SetDock(result, Dock.Right);
        if (!partial) header.Children.Add(result);
        var model = Model(attempt);
        model.Margin = new Thickness(0, 0, 16, 0);
        var name = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(model);
        if (attempt.HasSkills) name.Children.Add(Text(SkillSummary(runs[0]) + "   ", 12, "TextMuted"));
        var parts = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        string Quota(BenchmarkReading reading, bool weekly)
        {
            if (runs.Length == 1 && runs[0].RunId is { } id && QuotaNotice.Estimates?.Get(id, weekly) is { } share)
                return "≈ " + Percent(share);
            return Ui.FormatReading(reading);
        }
        if (HasShort(runs)) parts.Children.Add(Text($"5 h   {Quota(values.Short, false)}      ", 12));
        parts.Children.Add(Text($"Semanal   {Quota(values.Week, true)}      ", 12));
        parts.Children.Add(Text($"Equiv. API   {Api(values.Api?.Low, values.Api?.High)}", 12));
        var summary = new Grid();
        summary.ColumnDefinitions.Add(new());
        summary.ColumnDefinitions.Add(new());
        Grid.SetColumn(parts, 1);
        summary.Children.Add(name);
        summary.Children.Add(parts);
        header.Children.Add(summary);
        group.Children.Add(header);

        var cards = new System.Windows.Controls.Primitives.UniformGrid();
        void Resize(double width) => cards.Columns = Math.Min(runs.Length, Math.Clamp((int)(width / 250), 1, 3));
        Resize(ActualWidth - 44);
        cards.SizeChanged += (_, e) => { if (e.WidthChanged) Resize(e.NewSize.Width); };
        var titles = Tasks.DistinctBy(t => t.Id).ToDictionary(t => t.Id);
        foreach (var run in runs.OrderBy(r => r.Attempt.Sent))
        {
            var title = titles.TryGetValue(run.Task, out var task) ? GuideTask.Describe(task).Name : run.Task;
            if (run.Trial is { Rounds: > 1 } info) title += $" · Ronda {info.Round}";
            var content = new DockPanel();
            var icon = Ui.Icon("IconChevronRightGeo", "TextMuted", 12, new Thickness(5, 0, 6, 0));
            DockPanel.SetDock(icon, Dock.Right);
            content.Children.Add(icon);
            var value = Text(Score(run), 13, "AccentPrimary");
            DockPanel.SetDock(value, Dock.Right);
            content.Children.Add(value);
            content.Children.Add(Ui.Icon(GuideTask.Icon(task?.Category), "TextMuted", 13, new Thickness(0, 0, 6, 0)));
            var label = Text(title);
            label.Margin = new Thickness(0, 0, 7, 0);
            var details = new StackPanel { Children = { label } };
            if (runs.Length > 1 && QuotaNotice.Estimates is { } estimates && run.RunId is { } runId)
            {
                var amounts = new List<string>();
                if (estimates.Get(runId, false) is { } h) amounts.Add("5 h ≈ " + Percent(h));
                if (estimates.Get(runId, true) is { } w) amounts.Add("Semanal ≈ " + Percent(w));
                if (amounts.Count != 0) details.Children.Add(Text(string.Join(" · ", amounts), 12, "TextMuted"));
            }
            content.Children.Add(details);
            var link = Link(content, () => AttemptRequested?.Invoke(run));
            link.Padding = new Thickness(0, 8, 5, 8);
            link.Tag = run;
            AutomationProperties.SetName(link, $"{title} · {value.Text}");
            cards.Children.Add(link);
        }
        group.Children.Add(cards);
        var row = new Border { Child = group, Padding = new Thickness(0, 13, 0, 10), BorderThickness = new Thickness(0, 0, 0, 1) };
        row.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        return row;
    }

    private static bool HasShort(IEnumerable<BenchmarkRun> runs) => runs.Any(r =>
        r.Attempt.Short.Status is not ("unavailable" or "outside" or "") || r.Attempt.Short.Before != null);

    internal static Border UsageStrip(BenchmarkRun[] runs, IReadOnlyDictionary<string, BenchmarkApiCost> prices)
    {
        var amount = BenchmarkBatch.Sum(runs, prices, accountTotal: true);
        var attempt = runs[0].Attempt;
        var account = new StackPanel { MinWidth = 104, Margin = new Thickness(0, 2, 12, 2), VerticalAlignment = VerticalAlignment.Center };
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        if (ProviderKindExtensions.TryParseName(attempt.Provider, out var provider))
        {
            var mark = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 7, 0) };
            mark.SetResourceReference(Image.SourceProperty, Ui.ProviderMarkKey(provider));
            title.Children.Add(mark);
            title.Children.Add(Text(provider.DisplayName(), strong: true));
        }
        else title.Children.Add(Text(attempt.Provider, strong: true));
        account.Children.Add(title);
        account.Children.Add(Text(provider == ProviderKind.Antigravity ? Ui.PoolLabel(attempt.Pool) : "Uso de la prueba", 12, "TextMuted"));
        var grid = new DockPanel { LastChildFill = true };
        var amounts = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        void Field(string label, string value) => amounts.Children.Add(new StackPanel
        {
            Margin = new Thickness(12, 2, 0, 2),
            Children = { Text(label, 11.5, "TextMuted"), Text(value, 13, strong: true) }
        });
        if (HasShort(runs)) Field("Cuota de 5 h", Ui.FormatReading(amount.Short));
        Field("Semanal", Ui.FormatReading(amount.Week));
        Field(runs.Any(r => r.Trial?.Parallelism is 0 or > 1) ? "Tiempo sumado" : "Duración", Duration(amount.DurationMs));
        Field("Equiv. API", Api(amount.Api?.Low, amount.Api?.High));
        grid.Children.Add(account);
        grid.Children.Add(amounts);
        var strip = new Border { Child = grid, Padding = new Thickness(13, 10, 15, 10), CornerRadius = new(8), Margin = new(0, 5, 0, 10) };
        strip.SetResourceReference(Border.BackgroundProperty, "BgSurfaceTint");
        return strip;
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;
using Efforts = QuotaLab.Modules.Benchmarks.Domain.ModelPerformance.Efforts;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class EffortGuideController
{
    internal EffortGuideView View { get; }
    private sealed record ModelOption(string Name, Efforts[] Samples);
    private sealed record TestOption(string Name, Efforts Sample);
    private readonly PaginatorState pages = new(6);
    private readonly string? preferredModel;
    private readonly string? preferredTask;
    private readonly ProviderKind preferredProvider;
    private readonly Func<string, string> taskName;
    private bool weekly, rounds;
    private Efforts? sample;
    private IReadOnlyDictionary<string, BenchmarkApiCost>? prices;
    internal int Revision { get; private set; }

    internal EffortGuideController(string? model, ProviderKind provider, bool weekly, Func<string, string> taskName,
        string? task = null)
    {
        View = new(this);
        View.Short.Click += PickQuota;
        View.Week.Click += PickQuota;
        preferredModel = model;
        preferredTask = task;
        preferredProvider = provider;
        if (!string.IsNullOrEmpty(model)) View.Back.Content = "Volver al modelo";
        this.weekly = weekly;
        this.taskName = taskName;
        View.Models.SelectionChanged += (_, _) =>
        {
            if (View.Models.SelectedItem is not ModelOption option) return;
            View.Status.Visibility = Visibility.Collapsed;
            var tests = option.Samples.Select(item => new TestOption(taskName(item.Sample.Task), item)).ToArray();
            var previous = (View.Tasks.SelectedItem as TestOption)?.Sample.Sample.Task ?? preferredTask;
            View.Tasks.ItemsSource = tests;
            View.Tasks.SelectedItem = tests.FirstOrDefault(t => t.Sample.Sample.Task == previous) ?? tests[0];
        };
        View.Tasks.SelectionChanged += (_, _) =>
        {
            if (View.Tasks.SelectedItem is not TestOption option) return;
            sample = option.Sample;
            RefreshAmounts();
            rounds = false;
            pages.Reset();
            ShowContext();
            Render();
        };
        View.Goal.ValueChanged += (_, _) => Render();
        View.Detail.Click += (_, _) => { rounds = !rounds; pages.Reset(); Render(); };
    }

    internal int BeginLoad()
    {
        sample = null;
        Unavailable("Buscando pruebas comparables…");
        return ++Revision;
    }

    internal void Unavailable(string message)
    {
        View.Goal.IsEnabled = false;
        View.Body.Visibility = Visibility.Collapsed;
        View.Status.Visibility = Visibility.Visible;
        View.Status.Text = message;
    }

    internal void Populate(Efforts[] groups, IReadOnlyDictionary<string, BenchmarkApiCost> costs)
    {
        if (groups.Length == 0)
        {
            Unavailable("En Biblioteca, probá dos niveles de esfuerzo del mismo modelo sin skills. Usá la misma cuenta, prueba y cantidad de rondas para comparar sus resultados acá.");
            return;
        }
        prices = costs;
        bool Matches(ModelOption option) =>
            option.Samples[0].Model.Equals(preferredModel, StringComparison.OrdinalIgnoreCase)
            || option.Samples[0].Sample.Protocol?.Variant.Equals(preferredModel, StringComparison.OrdinalIgnoreCase) == true;
        var models = groups.GroupBy(g => (g.Model, g.Rows[0].QuotaScope)).ToArray();
        var options = models.Select(g =>
            {
                var scope = models.Count(m => m.Key.Model == g.Key.Model) > 1 ? " · " + ScopeName(g.First().Rows[0]) : "";
                return new ModelOption(g.Key.Model + scope, g.ToArray());
            })
            .OrderByDescending(o => o.Samples.Any(item => item.Sample.Task == preferredTask))
            .ThenByDescending(o => o.Samples[0].Sample.Attempt.IsProvider(preferredProvider))
            .ThenByDescending(Matches)
            .ToArray();
        View.Models.ItemsSource = options;
        View.Models.SelectedIndex = 0;
        View.Body.Visibility = Visibility.Visible;
        View.Goal.IsEnabled = true;
        if (!string.IsNullOrEmpty(preferredModel) && (!Matches(options[0]) ||
            !options[0].Samples[0].Sample.Attempt.IsProvider(preferredProvider)))
        {
            View.Status.Text = $"Faltan resultados comparables para {preferredModel} en {preferredProvider.DisplayName()}. Se muestran las alternativas disponibles.";
            View.Status.Visibility = Visibility.Visible;
        }
        else if (preferredTask != null && preferredTask != sample?.Sample.Task)
        {
            View.Status.Text = $"Faltan resultados comparables para {taskName(preferredTask)}. Se muestran otras pruebas.";
            View.Status.Visibility = Visibility.Visible;
        }
    }

    internal void UpdatePrices(IReadOnlyDictionary<string, BenchmarkApiCost> costs)
    {
        prices = costs;
        RefreshAmounts();
        if (sample != null && !rounds) Render();
    }

    // The slider changes the target only. Keep all per-round medians until the task or prices change.
    private void RefreshAmounts()
    {
        if (sample != null)
            sample = new Efforts(sample.Rows.Select(row => row with { Amounts = RankingAmounts.Median(row.Runs, prices) }).ToArray());
    }

    private bool Weekly => weekly || sample is { HasShort: false };

    private void PickQuota(object sender, RoutedEventArgs e)
    {
        weekly = sender == View.Week;
        Render();
    }

    private void ShowContext()
    {
        var group = sample!;
        View.Context.Children.Clear();
        void Add(string icon, string value, string color)
        {
            var field = new DockPanel { Margin = new(0, 3, 13, 3) };
            field.Children.Add(Ui.Icon(icon, color, 14, new Thickness(0, 0, 5, 0)));
            field.Children.Add(Text(value, 12, "TextMuted"));
            View.Context.Children.Add(field);
        }
        Add("IconLabGeo", ScopeName(group.Rows[0]), "AccentPrimary");
        Add("IconResetGeo", CountLabel(group.Rows[0].Runs.Length, "ronda"), "AccentSecondary");
        if (group.Sample.Evaluation?.Total is > 0 and var n)
            Add("IconListGeo", CountLabel(n, "caso") + " por ronda", "AccentPrimary");
        Add("IconBoltGeo", "Sin skills", "AccentPurple");
        View.WindowChoice.Visibility = group.HasShort ? Visibility.Visible : Visibility.Collapsed;
        View.WeeklyOnly.Visibility = group.HasShort ? Visibility.Collapsed : Visibility.Visible;
        View.GoalLabel.Text = group.Sample.IsOptimization ? "Calidad mínima" : "Mínimo de aciertos";
    }

    private void Render()
    {
        if (sample == null) return;
        var goal = (int)View.Goal.Value;
        View.GoalValue.Text = Percent(goal);
        Ui.SetButtonSelection(View.Week, Weekly);
        Ui.SetButtonSelection(View.Short, !Weekly);
        var selected = sample.Choice(goal, Weekly);
        View.Rows.Children.Clear();
        View.Pages.Children.Clear();
        if (rounds) ShowRounds(sample.Rows, selected);
        else ShowMeasures(sample, selected);
        Explain(sample, selected, goal);
        View.Detail.Content = rounds ? "Ver indicadores" : "Ver rondas";
        AutomationProperties.SetName(View.Detail, (string)View.Detail.Content);
        View.Caption.Text = rounds ? (sample.Sample.IsOptimization ? "Calidad por ronda" : "Casos resueltos por ronda")
            : "Medianas por ronda · Cuota, duración y API";
    }

    private static string Level(Row row) => EffortLabel(row.Runs[0].Attempt.Effort);

    private void ShowMeasures(Efforts group, Row? selected)
    {
        View.Rows.MinWidth = 493;
        var labels = new[] { "Esfuerzo", group.Sample.IsOptimization ? "Calidad" : "Aciertos", Weekly ? "Semanal" : "Cuota 5 h", "Duración", "Equiv. API" };
        View.Rows.Children.Add(ComparisonMetrics.Line(labels.Select(label => Text(label, 12, "TextMuted")).ToArray()));
        var ceiling = group.Rows.Max(r => Efforts.Quota(r, Weekly)) ?? 0;
        foreach (var item in group.Rows)
        {
            var chosen = item == selected;
            var level = new DockPanel();
            level.Children.Add(Ui.Icon("IconEffortGeo", "AccentPurple", 14, new Thickness(0, 0, 6, 0)));
            if (chosen)
            {
                var check = Ui.Icon("IconCheckGeo", "AccentPrimary", 14, new Thickness(3, 0, 0, 0));
                DockPanel.SetDock(check, Dock.Right);
                level.Children.Add(check);
            }
            level.Children.Add(Text(Level(item), 13, chosen ? "AccentPrimary" : "TextPrimary", true));
            var amount = item.Amounts;
            var quota = Efforts.Quota(item, Weekly);
            var line = ComparisonMetrics.Line(level, EffortGuideView.Bar(Percent(item.ScorePct), item.ScorePct, 100, chosen ? "AccentSecondary" : "TextMuted", View.Goal.Value),
                EffortGuideView.Bar(Percent(quota), quota, ceiling, chosen ? "AccentPrimary" : "TextMuted"),
                Text(Duration(amount.DurationMs)), Text(Api(amount.ApiLow, amount.ApiHigh)));
            line.Padding = new Thickness(chosen ? 7 : 10, 13, 0, 13);
            if (chosen)
            {
                line.BorderThickness = new Thickness(3, 0, 0, 0);
                line.SetResourceReference(Border.BorderBrushProperty, "AccentPrimary");
                line.SetResourceReference(Border.BackgroundProperty, "BgCanvas");
            }
            View.Rows.Children.Add(line);
        }
    }

    private void ShowRounds(Row[] levels, Row? selected)
    {
        View.Rows.MinWidth = 90 + 100 * levels.Length;
        var ordered = levels.Select(r => r.Runs.OrderBy(run => run.Trial?.Round).ToArray()).ToArray();
        void Line(string title, Func<int, string> format, bool bold = false)
        {
            View.Rows.Children.Add(ComparisonMetrics.Line([Text(title, 13, strong: bold), .. levels.Select((row, i) =>
                Text(format(i), 13, row == selected ? "AccentPrimary" : "TextPrimary", bold))]));
        }
        Line("Ronda", i => Level(levels[i]));
        foreach (var n in Page(View.Pages, pages, Enumerable.Range(0, ordered[0].Length).ToArray(), "rondas", Render))
            Line(Number(n + 1), i => Score(ordered[i][n]));
        Line(levels[0].Runs[0].IsOptimization ? "Promedio" : "Total", i =>
            ComparisonMetrics.Cases(levels[i]) is { } c ? $"{Number(c.Hits)} / {Number(c.Total)}" : Percent(levels[i].ScorePct), true);
    }

    private void Explain(Efforts group, Row? selected, int goal)
    {
        var reached = group.Rows.Where(row => row.ScorePct + 1e-8 >= goal).ToArray();
        if (reached.Length == 0)
        {
            var best = group.Rows.MaxBy(row => row.ScorePct)!;
            View.Choice.Text = $"Ningún nivel llegó al {Percent(goal)}.";
            View.Reason.Text = $"{Level(best)} obtuvo el mejor resultado con {Percent(best.ScorePct)}.";
            return;
        }
        if (selected == null)
        {
            View.Choice.Text = "Faltan mediciones para comparar el consumo.";
            View.Reason.Text = "Solo se usa la cuota observada en rondas completas. Las lecturas compartidas o parciales aparecen con una raya.";
            return;
        }

        var cost = Efforts.Quota(selected, Weekly)!.Value;
        var tie = reached.Count(row => Efforts.Quota(row, Weekly) == cost) > 1;
        var label = Level(selected);
        View.Choice.Text = reached.Length == 1 ? $"{label} es el único que alcanza el objetivo."
            : tie ? $"{label} comparte el menor consumo observado entre los niveles que llegan al objetivo."
            : $"{label} es el nivel de menor consumo que llega al objetivo.";
        var others = group.Rows.Where(row => row != selected);
        var other = others.OrderByDescending(row => row.ScorePct).First();
        var result = $"{Level(other)} obtuvo {Percent(other.ScorePct)}.";
        if (ComparisonMetrics.Cases(selected) is { } a && ComparisonMetrics.Cases(other) is { } b && a.Total == b.Total && a.Hits != b.Hits)
            result = $"{Level(other)} acertó {CountLabel(Math.Abs(a.Hits - b.Hits), "caso")} {(b.Hits > a.Hits ? "más" : "menos")} de {Number(a.Total)}.";
        var otherCost = Efforts.Quota(other, Weekly);
        View.Reason.Text = cost == 0 ? result + " Un 0 % observado puede deberse al redondeo del proveedor."
            : otherCost > cost ? result + $" Usó {Fixed(otherCost.Value / cost)} veces la cuota de {label} por ronda."
            : result + $" Cuota de {label} por ronda · {Percent(cost)}.";
    }
}

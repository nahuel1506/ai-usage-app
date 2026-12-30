using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;
using Trend = QuotaLab.Modules.Benchmarks.Domain.ModelPerformance.Trend;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class ModelEvolutionController
{
    private readonly ModelEvolutionView view;
    private sealed record Family(string Name, Trend[] Trends);
    private sealed record Level(string Id, string Name, Trend Trend);
    private readonly Func<string, string> taskName;
    private readonly bool general;
    private string axis = "score";
    private Trend? current;
    private int baseline;
    private double?[] heights = [];

    internal ModelEvolutionController(ModelEvolutionView view, string scope, Func<string, string> taskName)
    {
        this.view = view;
        this.taskName = taskName;
        general = scope == "";
        view.Accuracy.Content = BenchmarkRun.IsOptimizationTask(scope) ? "Calidad" : "Aciertos";
        view.Scope.Text = (general ? "3 pruebas" : taskName(scope)) + " · Sin skills";
        view.Empty.Text = general
            ? "Para ver la evolución, completá las tres pruebas del ranking general con dos versiones de la misma familia, sin skills, con el mismo esfuerzo y las mismas rondas. También podés elegir una sola prueba en Resultados."
            : $"Faltan dos versiones comparables en {taskName(scope)}. Probá la misma familia con igual esfuerzo y cantidad de rondas, sin skills y en la misma cuenta.";
        foreach (Button metric in view.Metrics.Children)
            metric.Click += (_, _) => { axis = (string)metric.Tag; Render(); };
        view.Families.SelectionChanged += (_, _) =>
        {
            if (view.Families.SelectedItem is not Family family) return;
            var levels = family.Trends.OrderBy(t => EffortRank(t.Effort))
                .Select(t => new Level(t.Effort, EffortLabel(t.Effort), t)).ToArray();
            view.Levels.ItemsSource = levels;
            view.Levels.SelectedItem = levels.FirstOrDefault(level => level.Id == (current?.Effort ?? "high")) ?? levels[0];
        };
        view.Levels.SelectionChanged += (_, _) =>
        {
            if (view.Levels.SelectedItem is not Level level) return;
            current = level.Trend;
            baseline = current.Versions.Length - 2;
            if (current.Versions.Length > 4) view.PlotScroll.ScrollToRightEnd();
            Render();
        };
        view.Chart.SizeChanged += (_, _) => view.DrawLines(heights, baseline);
    }

    internal void Show(Trend[] trends)
    {
        // Price calculations may finish after the user changed the metric or reference.
        if (current != null)
        {
            var old = current.Versions[baseline].Tasks[0].Id;
            var fresh = trends.FirstOrDefault(t => t.Versions[^1].Tasks[0].Id == current.Versions[^1].Tasks[0].Id);
            if (fresh != null)
            {
                current = fresh;
                baseline = Array.FindIndex(fresh.Versions, v => v.Tasks[0].Id == old);
                if (baseline < 0) baseline = fresh.Versions.Length - 2;
            }
        }
        view.Empty.Visibility = trends.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        view.Body.Visibility = trends.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (trends.Length == 0) return;

        var groups = trends.GroupBy(t => (t.Family, t.Versions[0].Tasks[0].QuotaScope)).ToArray();
        var options = groups.Select(g =>
        {
            var suffix = groups.Count(a => a.Key.Family == g.Key.Family) > 1 ? " · " + ScopeName(g.First().Versions[0].Tasks[0]) : "";
            return new Family(g.Key.Family + suffix, g.ToArray());
        }).ToArray();
        var prior = current;
        var index = baseline;
        view.Families.ItemsSource = options;
        view.Families.SelectedItem = options.FirstOrDefault(o => prior != null && o.Trends.Contains(prior)) ?? options[0];
        if (current == prior) { baseline = index; Render(); }
    }

    private double? Value(Row row) => axis switch
    {
        "score" => row.ScorePct,
        "time" => row.Amounts.DurationMs,
        "api" => row.Amounts.ApiLow == row.Amounts.ApiHigh ? row.Amounts.ApiLow : null,
        _ => row.Amounts.Metric(axis)
    };

    private string Format(double? value) => axis switch
    {
        "time" => Duration(value),
        "api" => Api(value, value),
        _ => Percent(value)
    };

    private void Render()
    {
        if (current is not { } trend) return;
        var versions = trend.Versions;
        var hasShort = versions.Any(v => v.Tasks.Any(t => t.Runs.Any(r => r.Attempt.Short.Status != "unavailable")));
        view.Short.Visibility = hasShort ? Visibility.Visible : Visibility.Collapsed;
        if (!hasShort && axis == "5h") axis = "week";
        Ui.ApplySegmentedSelection(axis, view.Metrics.Children.Cast<Button>().ToArray());

        var means = versions.Select(v => v.Mean(Value)).ToArray();
        DrawPoints(trend, means);
        var first = versions[baseline];
        var last = versions[^1];
        view.Results.Children.Clear();
        var titles = new[] { "Prueba", first.Version, last.Version, "Cambio" };
        view.Results.Children.Add(ComparisonMetrics.Line(titles.Select(t => Text(t, 12, "TextMuted")).ToArray()));
        for (var i = 0; i < last.Tasks.Length; i++)
            AddChange(taskName(last.Tasks[i].Runs[0].Task), Value(first.Tasks[i]), Value(last.Tasks[i]));
        if (general) AddChange("Promedio", means[baseline], means[^1], true);
        var rounds = CountLabel(last.Tasks[0].Runs.Length, "ronda");
        view.Note.Text = $"{ScopeName(last.Tasks[0])} · {rounds} por prueba y versión. "
            + (general ? "Cada prueba pesa lo mismo. " : "")
            + (axis == "score" ? "" : "Se usa la mediana de cada prueba. ")
            + (means.Contains(null) ? axis == "api" ? "Una raya indica que falta un precio único."
                : "Una raya indica que falta una medición completa." : "");
    }

    private void AddChange(string label, double? a, double? b, bool average = false)
    {
        var difference = ComparisonMetrics.Delta(b - a,
            value => axis is "time" or "api" ? Format(value) : ComparisonMetrics.Points(value), axis == "score");
        view.Results.Children.Add(ComparisonMetrics.Line(Text(label, strong: average), Text(Format(a), strong: average),
            Text(Format(b), 13, average ? "AccentPrimary" : "TextPrimary", true), difference));
    }

    private void DrawPoints(Trend trend, double?[] values)
    {
        view.Points.Children.Clear();
        view.Chart.MinWidth = values.Length * 153;
        var low = values.Min();
        var high = values.Max();
        heights = values.Select(x => x == null ? null : high == low ? 56d : 74 - 36 * (x - low) / (high - low)).ToArray();
        for (int i = 0; i < values.Length; i++)
        {
            var version = trend.Versions[i];
            var latest = i == values.Length - 1;
            var selected = baseline == i;
            var ink = selected ? "AccentPrimary" : "TextPrimary";
            var row = new StackPanel();
            var y = heights[i] ?? 56;
            var point = new Grid { Height = 90 };
            var label = Text(Format(values[i]), 14, ink, true);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Top;
            label.Margin = new Thickness(0, y - 29, 0, 0);
            point.Children.Add(label);
            if (values[i] != null)
            {
                var dot = new Ellipse { Width = 10, Height = 10, StrokeThickness = 2, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, y - 5, 0, 0) };
                dot.SetResourceReference(Shape.FillProperty, latest ? "AccentPrimary" : "BgCanvas");
                dot.SetResourceReference(Shape.StrokeProperty, selected || latest ? "AccentPrimary" : "TextMuted");
                point.Children.Add(dot);
            }
            row.Children.Add(point);
            var name = Text(version.Model, 13, ink, true);
            name.TextAlignment = TextAlignment.Center;
            row.Children.Add(name);
            var action = Text(latest ? "Más reciente" : selected ? "Referencia" : "Comparar", 12,
                selected ? "AccentPrimary" : "TextMuted");
            action.TextAlignment = TextAlignment.Center;
            action.Margin = new Thickness(0, 3, 0, 0);
            row.Children.Add(action);
            if (latest) view.Points.Children.Add(row);
            else
            {
                var index = i;
                var button = Link(row, () =>
                {
                    baseline = index;
                    Render();
                    view.Points.Children[index].Focus();
                });
                button.Padding = new Thickness(0);
                button.VerticalContentAlignment = VerticalAlignment.Top;
                AutomationProperties.SetName(button, $"Usar {version.Model} como referencia · {Format(values[i])}");
                view.Points.Children.Add(button);
            }
        }
        view.DrawLines(heights, baseline);
    }
}

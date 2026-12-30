using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

// Both the ranking and a skill's detail use exactly the same denominators, units and evidence.
internal sealed class ComparisonMetrics : StackPanel
{
    private readonly PaginatorState pages = new(6);
    private readonly StackPanel table = new();
    private readonly TextBlock insight = Text("", 13);
    private readonly TextBlock note = Text("", 12, "TextMuted");
    private readonly StackPanel pager = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Button toggle;
    private Row left = null!, right = null!;
    private string reference = "", alternative = "";
    private Func<string, string>? taskName;
    private bool details;
    private bool General => taskName != null;
    private bool Quality => left.Runs[0].IsOptimization;
    private bool SameQuota => left.QuotaScope == right.QuotaScope;

    public ComparisonMetrics()
    {
        Children.Add(table);
        Children.Add(pager);
        var summary = new DockPanel();
        summary.Children.Add(Ui.Icon("IconCompareGeo", "AccentPrimary", 16, new Thickness(0, 0, 9, 0)));
        AutomationProperties.SetLiveSetting(insight, AutomationLiveSetting.Polite);
        summary.Children.Add(insight);
        var banner = new Border { Child = summary, CornerRadius = new(6), Padding = new(12, 10, 12, 10), Margin = new(0, 9, 0, 5) };
        banner.SetResourceReference(Border.BackgroundProperty, "BgCanvas");
        Children.Add(banner);
        var footer = new DockPanel();
        toggle = Link("", () => { details = !details; pages.Reset(); Render(); });
        toggle.Padding = new Thickness(10, 7, 0, 7);
        DockPanel.SetDock(toggle, Dock.Right);
        footer.Children.Add(toggle);
        footer.Children.Add(note);
        Children.Add(footer);
    }

    internal void Show(Row a, Row b, string leftLabel, string rightLabel, Func<string, string>? taskLabel = null)
    {
        if (left?.Id != a.Id || right?.Id != b.Id || General != (taskLabel != null) || left.Runs[0].Task != a.Runs[0].Task)
        {
            details = false;
            pages.Reset();
        }
        (left, right) = (a, b);
        (reference, alternative) = (leftLabel, rightLabel);
        taskName = taskLabel;
        Render();
    }

    private void Render()
    {
        table.Children.Clear();
        pager.Children.Clear();
        var caption = details ? "Ver indicadores" : General ? "Ver pruebas" : "Ver rondas";
        AutomationProperties.SetName(toggle, caption);
        toggle.Content = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            Ui.Icon(details ? "IconArrowLeftGeo" : "IconListGeo", "AccentPrimary", 14, new Thickness(0, 0, 5, 0)),
            Text(caption, 12.5, "AccentPrimary")
        }};
        AddLine(Text(details ? General ? "Prueba" : "Ronda" : "Indicador", 12, "TextMuted"),
            Text(reference, 12, "TextMuted"), Text(alternative, 12, "AccentPrimary"), Text("Diferencia", 12, "TextMuted"));
        if (details) Evidence();
        else Indicators();
        insight.Text = Summary();
        note.Text = Notes();
    }

    private void AddLine(FrameworkElement label, FrameworkElement a, FrameworkElement b, FrameworkElement delta) =>
        table.Children.Add(Line(label, a, b, delta));

    internal static Border Line(params FrameworkElement[] cells)
    {
        var grid = new Grid();
        foreach (var element in cells)
        {
            int i = grid.ColumnDefinitions.Count;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(i == 0 ? 1.25 : 1, GridUnitType.Star) });
            Grid.SetColumn(element, i);
            element.VerticalAlignment = VerticalAlignment.Center;
            if (i > 0)
            {
                element.Margin = new Thickness(10, 0, 0, 0);
                if (element is TextBlock text) text.TextAlignment = TextAlignment.Right;
            }
            grid.Children.Add(element);
        }
        var line = new Border { Child = grid, Padding = new(0, 9, 0, 9), BorderThickness = new(0, 0, 0, 1) };
        line.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        return line;
    }

    internal static TextBlock Delta(double? difference, Func<double, string> format, bool higherBetter)
    {
        if (difference is not { } d) return Text("—", 12.5, "TextMuted");
        if (Math.Abs(d) < 1e-8) return Text("Igual", 12.5, "TextMuted");
        return Text((d > 0 ? "+" : "−") + format(Math.Abs(d)), 12.5,
            (d > 0) == higherBetter ? "AccentSuccess" : "AccentAmber");
    }

    internal static string Points(double value) => Fixed(value) + " pp";

    private void Indicators()
    {
        var a = left.Amounts;
        var b = right.Amounts;
        void Metric(string name, string icon, string accent, double? x, double? y, string first, string second,
            Func<double, string> delta, bool comparable = true, bool score = false)
        {
            var label = new DockPanel { Children = { Ui.Icon(icon, accent, 15, new Thickness(0, 0, 6, 0)), Text(name) } };
            var maximum = score ? 100 : Math.Max(x ?? 0, y ?? 0);
            StackPanel Cell(double? value, string text, string color)
            {
                var amount = Text(text, 14, strong: true);
                amount.TextAlignment = TextAlignment.Right;
                var cell = new StackPanel { Children = { amount } };
                if (comparable && x.HasValue && y.HasValue && maximum > 0)
                {
                    var bar = new ProgressBar { Maximum = maximum, Value = value!.Value, Height = 4, Margin = new(0, 5, 0, 0) };
                    bar.SetResourceReference(Control.ForegroundProperty, color);
                    bar.SetResourceReference(Control.BackgroundProperty, "TrackBg");
                    cell.Children.Add(bar);
                }
                return cell;
            }
            AddLine(label, Cell(x, first, "TextMuted"), Cell(y, second, "AccentPrimary"),
                Delta(comparable ? y - x : null, delta, score));
        }

        Metric(Quality ? "Calidad" : "Aciertos", "IconTargetGeo", "AccentSecondary", left.ScorePct, right.ScorePct,
            Percent(left.ScorePct), Percent(right.ScorePct), Points, score: true);
        Metric("Duración", "IconTimerGeo", "AccentSecondary", a.DurationMs, b.DurationMs,
            Duration(a.DurationMs), Duration(b.DurationMs), value => Duration(value));
        if (left.Runs.Concat(right.Runs).Any(r => r.Attempt.Short.Status != "unavailable"))
            Metric("Cuota de 5 h", "IconClockGeo", "AccentPrimary", a.FiveHours, b.FiveHours,
                Percent(a.FiveHours), Percent(b.FiveHours), Points, SameQuota);
        Metric("Cuota semanal", "IconCalendarGeo", "AccentPrimary", a.Weekly, b.Weekly,
            Percent(a.Weekly), Percent(b.Weekly), Points, SameQuota);
        Metric("Equiv. API", "IconDollarGeo", "AccentPurple", a.ApiLow, b.ApiLow,
            Api(a.ApiLow, a.ApiHigh), Api(b.ApiLow, b.ApiHigh), value => Api(value, value),
            a.ApiLow == a.ApiHigh && b.ApiLow == b.ApiHigh);
    }

    private void Evidence()
    {
        void Line(string name, BenchmarkRun? a, BenchmarkRun? b)
        {
            var scoreA = a == null ? null : BenchmarkLeaderboardEngine.RunScorePct(a);
            var scoreB = b == null ? null : BenchmarkLeaderboardEngine.RunScorePct(b);
            AddLine(Text(name), Text(a == null ? "—" : Score(a)), Text(b == null ? "—" : Score(b)),
                Delta(scoreB - scoreA, Points, true));
        }
        if (General)
        {
            foreach (var task in GeneralRanking.CoreTasks)
            {
                BenchmarkRun Find(Row row) => row.Runs.First(r => r.Task.Equals(task, StringComparison.OrdinalIgnoreCase));
                Line(taskName!(task), Find(left), Find(right));
            }
        }
        else
        {
            static int Round(BenchmarkRun run) => run.Trial?.Round ?? 1;
            var first = left.Runs.ToDictionary(Round);
            var second = right.Runs.ToDictionary(Round);
            var rounds = first.Keys.Union(second.Keys).Order().ToArray();
            foreach (var n in Page(pager, pages, rounds, "rondas", EvidencePage))
                Line("Ronda " + n, first.GetValueOrDefault(n), second.GetValueOrDefault(n));
        }
        string Total(Row row) => !General && Cases(row) is { } c ? $"{Number(c.Hits)} / {Number(c.Total)}" : Percent(row.ScorePct);
        AddLine(Text(General || Quality ? "Promedio" : "Total", strong: true),
            Text(Total(left), strong: true), Text(Total(right), strong: true), Delta(right.ScorePct - left.ScorePct, Points, true));
    }

    private void EvidencePage() { Render(); pager.BringIntoView(); }

    internal static (long Hits, long Total)? Cases(Row row)
    {
        if (row.Runs[0].IsOptimization || row.Runs.Any(r => r.Evaluation is not { Completed: not null, Total: > 0 })) return null;
        return (row.Runs.Sum(r => (long)r.Evaluation!.Completed!.Value), row.Runs.Sum(r => (long)r.Evaluation!.Total!.Value));
    }

    private string Summary()
    {
        var diff = right.ScorePct - left.ScorePct;
        var direction = diff > 0 ? "más" : "menos";
        string score;
        if (Math.Abs(diff) < 1e-8) score = Quality ? "Misma calidad." : "Mismo porcentaje de aciertos.";
        else if (!General && Cases(left) is { } a && Cases(right) is { } b && a.Total == b.Total)
            score = $"{CountLabel(Math.Abs(b.Hits - a.Hits), "acierto")} {direction} sobre {Number(a.Total)}.";
        else score = $"{Points(Math.Abs(diff))} {direction} en {(Quality ? "calidad" : "aciertos")}.";
        if (!SameQuota) return score + " Solo se comparan cuotas de la misma cuenta, plan y grupo.";
        if (left.Amounts.Weekly is not { } x || right.Amounts.Weekly is not { } y)
            return score + " Falta una lectura semanal completa en alguna ejecución.";
        if (Math.Abs(x - y) < 1e-8) return score + " Mismo consumo semanal.";
        if (x > 0 && y >= 2 * x)
            return score + $" La segunda opción consume {Fixed(y / x, "0.#")} veces la cuota semanal de la primera.";
        return score + $" La cuota semanal pasa de {Percent(x)} a {Percent(y)}.";
    }

    private string Notes()
    {
        if (General) return "Promedio de las tres pruebas del ranking con el mismo peso.";
        var rounds = left.Runs.Length == right.Runs.Length ? CountLabel(left.Runs.Length, "ronda")
            : $"{CountLabel(left.Runs.Length, "ronda")} frente a {CountLabel(right.Runs.Length, "ronda")}";
        var different = left.Runs[0].BatchId != right.Runs[0].BatchId ? " · Tandas distintas" : "";
        return rounds + different + (Quality ? " · Calidad media" : " · Aciertos totales") + " y medianas por ejecución.";
    }
}

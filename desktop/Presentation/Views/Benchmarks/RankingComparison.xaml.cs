using System.Windows;
using System.Windows.Controls;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal partial class RankingComparison : UserControl
{
    private sealed record Choice(string Id, string Name);
    private readonly Row[] rows;
    private readonly Dictionary<string, string> labels;
    private readonly string title;
    private readonly Action<Row> showHistory;
    private Row selected;
    private string axis = "";
    private bool Quota => axis is "week" or "5h";

    internal RankingComparison(Row[] rows, Dictionary<string, string> descriptions, Row selected, string title,
        bool quality, bool fiveHours, Action<Row> showHistory)
    {
        InitializeComponent();
        this.rows = rows;
        this.title = title;
        this.selected = selected;
        this.showHistory = showHistory;
        ScoreTitle.Text = quality ? "Calidad ↑" : "Aciertos ↑";
        string Label(Row row, int index)
        {
            var a = row.Runs[0].Attempt;
            var summary = descriptions[row.Id] is { Length: > 0 } detail ? detail : "Sin skills";
            return $"{index + 1}. {ModelLabel(ModelName(a), a.Effort)} · {summary}";
        }
        var models = rows.Select((row, i) => new Choice(row.Id, Label(row, i))).ToArray();
        labels = models.ToDictionary(m => m.Id, m => m.Name);
        ModelPicker.ItemsSource = models;
        ModelPicker.SelectedValue = selected.Id;

        var axes = new List<Choice>();
        if (rows.Any(r => r.Amounts.ApiLow.HasValue)) axes.Add(new("api", "Equivalente API"));
        if (fiveHours) axes.Add(new("5h", "Cuota de 5 horas"));
        axes.Add(new("week", "Cuota semanal"));
        axes.Add(new("time", "Tiempo"));
        AxisPicker.ItemsSource = axes;
        AxisPicker.SelectedItem = axes.FirstOrDefault(a => rows.Count(r => r.Amounts.Metric(a.Id).HasValue
            && (a.Id is "api" or "time" || selected.QuotaScope == r.QuotaScope)) >= 2) ?? axes[0];
    }

    private void ChangeAxis(object sender, SelectionChangedEventArgs e)
    {
        if (AxisPicker.SelectedItem is not Choice choice) return;
        axis = choice.Id;
        Plot();
    }

    private void ChangeModel(object sender, SelectionChangedEventArgs e)
    {
        if (ModelPicker.SelectedIndex < 0 || axis.Length == 0) return;
        var previous = selected;
        selected = rows[ModelPicker.SelectedIndex];
        if (Quota && previous.QuotaScope != selected.QuotaScope) Plot();
        else Highlight();
    }

    private string FormatCost(double value) => axis switch
    {
        "time" => Duration(value * 60_000d),
        "api" => Api(value, value),
        _ => Percent(value)
    };

    private void Plot()
    {
        Scope.Text = title + " · " + (Quota ? "Misma cuenta · " + ScopeName(selected) : "Todas las cuentas");
        // Keep the picker number even when another account or an unavailable measurement leaves a gap.
        var scoped = rows.Select((row, index) => (row, index, cost: row.Amounts.Metric(axis)))
            .Where(p => !Quota || p.row.QuotaScope == selected.QuotaScope).ToArray();
        var points = scoped.Where(p => p.cost.HasValue)
            .Select(p => (p.row.Id, (p.index + 1).ToString(Locale), p.cost!.Value, p.row.ScorePct)).ToArray();
        ChartHost.Child = new GeneralParetoChart(points, labels, ((Choice)AxisPicker.SelectedItem).Name, FormatCost,
            id => ModelPicker.SelectedValue = id);
        Legend.Visibility = points.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        var notes = new List<string>();
        if (points.Length == 1) notes.Add("Solo una configuración tiene una medición en este grupo.");
        else if (points.Length > 1 && points.Length < scoped.Length)
            notes.Add($"{points.Length} de {scoped.Length} configuraciones con medición completa.");
        if (axis == "api" && rows.Any(row => row.Amounts.ApiLow != row.Amounts.ApiHigh))
            notes.Add("Para los precios en rango se usa el extremo inferior.");
        Note.Text = string.Join(" ", notes);
        Note.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Highlight();
    }

    private void Highlight()
    {
        var chart = (GeneralParetoChart)ChartHost.Child;
        chart.Highlight(selected.Id);
        var cost = selected.Amounts.Metric(axis);
        Amount.Text = Percent(selected.ScorePct) + " · " + (cost.HasValue ? FormatCost(cost.Value) : "Sin lectura");
        Meaning.Visibility = cost.HasValue && Legend.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        bool efficient = chart.Frontier.Any(p => p.Id == selected.Id);
        Check.Visibility = efficient ? Visibility.Visible : Visibility.Collapsed;
        Efficiency.Text = efficient ? "En la frontera de Pareto" : "Otra configuración consigue el mismo resultado o uno mejor con igual o menor consumo.";
        Efficiency.SetResourceReference(TextBlock.ForegroundProperty, efficient ? "AccentSuccess" : "TextMuted");
    }

    private void ViewHistory(object sender, RoutedEventArgs e) => showHistory(selected);
}

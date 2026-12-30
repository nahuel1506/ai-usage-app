using System.Windows;
using System.Windows.Controls;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal partial class RankingComparison : UserControl
{
    private sealed record Choice(string Id, string Name);
    private Row[] all = [];
    private IReadOnlyDictionary<string, string> descriptions = new Dictionary<string, string>();
    private string axis = "api";
    private string? preferredAxis;
    private bool updating;
    private Row? alternative;
    private bool Quota => axis is "week" or "5h";

    internal Row[] Rows { get; private set; } = [];
    internal Row? FocusedRow { get; private set; }
    internal event Action<Row>? PointSelected;
    internal event Action? ScopeChanged;
    internal event Action<Row>? HistoryRequested;
    internal event Action<Button, Row, Row>? CompareRequested;

    public RankingComparison() => InitializeComponent();

    internal void Show(Row[] rows, IReadOnlyDictionary<string, string> details, Row? selected, bool quality, bool fiveHours)
    {
        all = rows;
        descriptions = details;
        Heading.Text = quality ? "Costo y calidad" : "Costo y aciertos";
        ScoreLabel.Text = quality ? "Calidad" : "Aciertos";
        ScoreTitle.Text = ScoreLabel.Text + " ↑";
        var axes = new List<Choice> { new("api", "Equivalente API"), new("week", "Cuota semanal") };
        if (fiveHours) axes.Add(new("5h", "Cuota de 5 horas"));
        axes.Add(new("time", "Tiempo"));

        // Prefer a populated axis on first use. An explicit choice survives new prices and readings.
        var multipleScopes = rows.Any(r => r.QuotaScope != rows[0].QuotaScope);
        var defaults = axes.Where(a => !multipleScopes || a.Id is "api" or "time");
        var choice = axes.FirstOrDefault(a => a.Id == preferredAxis)
            ?? defaults.FirstOrDefault(a => rows.Where(r => r.Amounts.Metric(a.Id) != null).Take(2).Count() == 2)
            ?? defaults.FirstOrDefault(a => rows.Any(r => r.Amounts.Metric(a.Id) != null)) ?? axes[0];
        updating = true;
        AxisPicker.ItemsSource = axes;
        AxisPicker.SelectedItem = choice;
        updating = false;
        var focus = selected is { Rank: > 0 } ? selected : rows.FirstOrDefault(r => r.Id == FocusedRow?.Id);
        SetAxis(choice, focus);
    }

    private void ChangeAxis(object sender, SelectionChangedEventArgs e)
    {
        if (updating || AxisPicker.SelectedItem is not Choice choice) return;
        preferredAxis = choice.Id;
        SetAxis(choice, FocusedRow);
        ScopeChanged?.Invoke();
    }

    private void SetAxis(Choice choice, Row? focus)
    {
        axis = choice.Id;
        AxisTitle.Text = choice.Name + (axis == "api" ? " (USD)" : "") + " →";
        CostLabel.Text = axis switch { "api" => "Equiv. API", "5h" => "Cuota de 5 h", _ => choice.Name };
        var groups = Quota ? all.GroupBy(row => row.QuotaScope)
            .Where(g => axis != "5h" || g.Any(row => row.Runs.Any(run => run.Attempt.Short.Status != "unavailable")))
            .ToArray() : [];
        var names = groups.Select(group => ScopeName(group.First())).ToArray();
        var accounts = groups.Select((g, i) => new Choice(g.Key, names.Count(n => n == names[i]) > 1
            ? $"Cuenta {i + 1} · {names[i]}" : names[i])).ToArray();
        var key = groups.FirstOrDefault(g => g.Key == focus?.QuotaScope)?.Key
            ?? groups.MaxBy(g => g.Count(r => r.Amounts.Metric(axis) != null))?.Key;

        updating = true;
        AccountPicker.ItemsSource = accounts;
        AccountPicker.SelectedValue = key;
        AccountPicker.Visibility = accounts.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        Account.Text = accounts.Length == 1 ? accounts[0].Name : "";
        Account.Visibility = accounts.Length == 1 ? Visibility.Visible : Visibility.Collapsed;
        updating = false;
        Plot(focus);
    }

    private void ChangeAccount(object sender, SelectionChangedEventArgs e)
    {
        if (updating || AccountPicker.SelectedItem is not Choice) return;
        Plot(null);
        ScopeChanged?.Invoke();
    }

    private void Plot(Row? focus)
    {
        Rows = Quota ? all.Where(r => r.QuotaScope == AccountPicker.SelectedValue as string).ToArray() : all;
        var measured = Rows.Where(r => r.Amounts.Metric(axis) != null).ToArray();
        var labels = RankingTradeoff.Labels(measured, descriptions);
        var points = measured.Select(r => (r.Id, labels[r.Id], r.Amounts.Metric(axis)!.Value, r.ScorePct)).ToArray();
        var captions = measured.ToDictionary(r => r.Id, r => ModelLabel(ModelName(r.Runs[0].Attempt), r.Runs[0].Attempt.Effort)
            + (descriptions[r.Id].Length == 0 ? "" : " · " + descriptions[r.Id]));
        ChartHost.Child = new GeneralParetoChart(points, captions, CostLabel.Text, FormatCost,
            id => PointSelected?.Invoke(measured.First(r => r.Id == id)));
        var notes = new List<string>();
        if (Quota && AccountPicker.Items.Count > 1) notes.Add("Gráfico y tabla para la misma cuenta, plan y grupo.");
        if (points.Length == 1) notes.Add("Una configuración con medición. Hace falta otra para comparar.");
        if (points.Length > 0 && points.Length < Rows.Length)
            notes.Add($"{Rows.Length - points.Length} sin medición en este eje. Se conservan en la tabla.");
        if (axis == "api" && measured.Any(r => r.Amounts.ApiLow != r.Amounts.ApiHigh))
            notes.Add("Para los precios en rango se usa el extremo inferior.");
        Note.Text = string.Join(" ", notes);
        Note.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Inspector.Visibility = Rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        FocusedRow = null;
        alternative = null;
        if (Rows.Length > 0)
            Select(focus != null && Rows.Contains(focus) ? focus : measured.FirstOrDefault() ?? Rows[0]);
    }

    private string FormatCost(double value) => axis switch
    {
        "time" => Duration(value * 60_000d),
        "api" => Api(value, value),
        _ => Percent(value)
    };

    internal void Select(Row row)
    {
        if (row == FocusedRow) return;
        FocusedRow = row;
        var chart = (GeneralParetoChart)ChartHost.Child;
        chart.Highlight(row.Id);
        var attempt = row.Runs[0].Attempt;
        Model.Model = ModelName(attempt);
        Model.Effort = attempt.Effort;
        Variant.Text = descriptions[row.Id];
        Variant.Visibility = Variant.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ScoreValue.Text = Percent(row.ScorePct);
        var value = row.Amounts.Metric(axis);
        CostValue.Text = value.HasValue ? FormatCost(value.Value) : "Sin lectura";
        alternative = RankingTradeoff.Neighbor(row, Rows, axis, chart.Frontier);
        CompareButton.Visibility = alternative == null ? Visibility.Collapsed : Visibility.Visible;
        Difference.Text = alternative != null ? RankingTradeoff.Describe(row, alternative, axis, descriptions)
            : value == null ? "Falta la medición para ubicar este modelo en el gráfico." : "";
    }

    private void Compare(object sender, RoutedEventArgs e)
    {
        if (FocusedRow != null && alternative != null) CompareRequested?.Invoke(CompareButton, FocusedRow, alternative);
    }

    private void ViewHistory(object sender, RoutedEventArgs e)
    {
        if (FocusedRow != null) HistoryRequested?.Invoke(FocusedRow);
    }

    private void Fit(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < 650;
        DockPanel.SetDock(Inspector, narrow ? Dock.Bottom : Dock.Right);
        Inspector.Width = narrow ? double.NaN : 266;
        Inspector.BorderThickness = narrow ? new(0, 1, 0, 0) : new(1, 0, 0, 0);
        Inspector.Padding = narrow ? new(0, 10, 0, 0) : new(18, 2, 0, 0);
        Inspector.Margin = narrow ? new(0, 8, 0, 0) : new(15, 0, 0, 0);
        DockPanel.SetDock(Controls, narrow ? Dock.Bottom : Dock.Right);
        Controls.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Controls.Margin = narrow ? new(0, 7, 0, 0) : default;
        AccountPicker.Margin = Account.Margin = new(8, 0, 0, 0);
    }
}

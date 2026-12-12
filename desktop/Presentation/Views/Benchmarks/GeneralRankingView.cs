using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class GeneralRankingView : StackPanel
{
    private static readonly (string Key, string Text, string Caption)[] Axes =
    [
        ("week", "Semanal", "Uso semanal total · puntos porcentuales"),
        ("5h", "5 h", "Uso total de 5 h · puntos porcentuales"),
        ("api", "API", "Costo API total en USD · mínimo del rango estimado"),
        ("time", "Tiempo", "Tiempo medio · minutos")
    ];

    private readonly Action<string, string?> openTask;
    private GeneralRanking data = new([], [], []);
    private Dictionary<string, string> names = [];
    private readonly Dictionary<string, Lazy<GeneralRanking>> categories = [];
    private string category = "";
    private string? selected;
    private string? expanded;
    private string? preferredAxis;
    private bool narrow;

    internal GeneralRankingView(Action<string, string?> openTask)
    {
        this.openTask = openTask;
        SizeChanged += (_, e) =>
        {
            if (narrow == (e.NewSize.Width < 650)) return;
            narrow = e.NewSize.Width < 650;
            Render();
        };
    }

    internal void Update(BenchmarkRun[] runs, IReadOnlyDictionary<string, BenchmarkApiCost>? costs, LibraryTask[] catalog)
    {
        var tasks = catalog.DistinctBy(t => t.Id).ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        names = tasks.ToDictionary(t => t.Key, t => t.Value.Name, StringComparer.OrdinalIgnoreCase);
        var all = GeneralRanking.Build(runs, costs);
        categories.Clear();
        categories[""] = new(() => all);
        var groups = all.Tasks.GroupBy(id => tasks.GetValueOrDefault(id)?.Group ?? "Otras pruebas")
            .OrderBy(g => g.Key, TextOrder).ToArray();
        if (groups.Length > 1)
            foreach (var group in groups)
            {
                var ids = group.ToHashSet(StringComparer.OrdinalIgnoreCase);
                categories[group.Key] = new(() => GeneralRanking.Build(runs.Where(r => ids.Contains(r.Task)), costs));
            }
        PickCategory(categories.ContainsKey(category) ? category : "");
    }

    private void PickCategory(string key)
    {
        if (category != key) selected = expanded = null;
        category = key;
        data = categories[key].Value;
        if (!data.Ranked.Any(r => r.Id == selected)) selected = null;
        Render();
    }

    private static TextBlock Label(string text, double size = 13, bool muted = false)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = size >= 15 ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextMuted" : "TextPrimary");
        return label;
    }

    private static Button Link(object content, Action action)
    {
        var button = new Button
        {
            Content = content, Style = Ui.FindStyle("SegmentButton"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6)
        };
        button.Click += (_, _) => action();
        return button;
    }

    private void Section(string title)
    {
        var label = Label(title, 15);
        label.Margin = new Thickness(0, 18, 0, 8);
        Children.Add(label);
    }

    private void Render()
    {
        Children.Clear();
        Children.Add(Label("Ranking", 22));
        if (categories.Count > 1)
        {
            var choices = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
            foreach (var key in categories.Keys)
            {
                var button = Link(key == "" ? "Todas" : key, () => PickCategory(key));
                Ui.SetButtonSelection(button, key == category);
                choices.Children.Add(button);
            }
            Children.Add(choices);
        }
        var count = data.Tasks.Length;
        if (count == 0)
        {
            Section("Todavía no hay resultados comparables");
            Children.Add(Label("Elegí una prueba de la biblioteca para empezar. El ranking usa corridas evaluadas de las cuentas y planes actuales.", 13, true));
            return;
        }

        Children.Add(Label((count == 1 ? "1 prueba" : $"{count} pruebas") +
            " · Última corrida evaluada por configuración · Igual peso por prueba", 12, true));
        if (data.Ranked.Length > 0)
        {
            Section("Puntaje y consumo de cuota");
            Children.Add(Columns(null));
            foreach (var row in data.Ranked) AddRow(row, false);
            Children.Add(Label(data.Tasks.Any(BenchmarkRun.IsOptimizationTask)
                ? "Puntaje sobre 100 · Calidad en optimización y porcentaje de aciertos en las demás pruebas."
                : "Puntaje sobre 100 · Promedio de los porcentajes de aciertos.", 12, true));
            if (data.Ranked.Any(r => !r.Total5h.HasValue || !r.TotalWeek.HasValue))
                Children.Add(Label("El uso se suma solo con lecturas completas. Abrí la fila para ver cada medición.", 12, true));
            if (data.Ranked.Length > 1) RenderPlot();
        }
        if (data.Pending.Length == 0) return;
        Section("Pruebas pendientes");
        if (data.Ranked.Length == 0)
            Children.Add(Label("Ninguna configuración cubre todas las pruebas de esta selección. Elegí una fila para ver las que faltan.", 13, true));
        foreach (var row in data.Pending) AddRow(row, true);
    }

    private static string Score(double value) => value.ToString("0.##", Locale) + " / 100";
    private static string Points(double? value) => value is double n ? n.ToString("0.##", Locale) + " pp" : "—";

    private void RenderPlot()
    {
        var available = Axes.Where(a => data.Ranked.Any(r => GeneralRanking.Metric(r, a.Key) != null)).ToArray();
        if (available.Length == 0) return;
        bool HasComparison(string key)
        {
            var measured = data.Ranked.Where(r => GeneralRanking.Metric(r, key).HasValue);
            return key is "5h" or "week"
                ? measured.GroupBy(r => r.QuotaScope).Any(g => g.Skip(1).Any())
                : measured.Skip(1).Any();
        }
        var axis = available.FirstOrDefault(a => a.Key == preferredAxis,
            available.FirstOrDefault(a => HasComparison(a.Key), available[0]));
        var header = new WrapPanel { Margin = new Thickness(0, 18, 0, 4) };
        var title = Label("Puntaje frente a consumo", 15);
        title.Margin = new Thickness(0, 0, 16, 0);
        header.Children.Add(title);
        foreach (var choice in available)
        {
            var button = Link(choice.Text, () => { preferredAxis = choice.Key; Render(); });
            Ui.SetButtonSelection(button, choice.Key == axis.Key);
            header.Children.Add(button);
        }
        Children.Add(header);
        var rows = data.Ranked.Where(r => GeneralRanking.Metric(r, axis.Key).HasValue).ToArray();
        var anchor = rows.FirstOrDefault(r => r.Id == selected) ?? rows.GroupBy(r => r.QuotaScope).MaxBy(group => group.Count())!.First();
        var quota = axis.Key is "5h" or "week";
        if (quota) rows = rows.Where(r => r.QuotaScope == anchor.QuotaScope).ToArray();
        var points = rows.Select(r => (r.Id, r.Label, Cost: GeneralRanking.Metric(r, axis.Key)!.Value, Score: r.ScorePct)).ToArray();
        string Format(double x) => axis.Key switch
        {
            "api" => MoneyCompact(x),
            "time" => x.ToString("0.##", Locale) + " min",
            _ => Points(x)
        };
        if (points.Length > 1)
        {
            selected ??= points.MinBy(p => (p.Cost, -p.Score)).Id;
            var chart = new GeneralParetoChart(points, axis.Caption, Format, selected, id =>
            {
                selected = id;
                expanded = null;
                Render();
            });
            Children.Add(chart);
            var frontier = chart.Frontier;
            var focus = points.FirstOrDefault(p => p.Id == selected);
            if (focus.Id == null)
                Children.Add(Label("La configuración seleccionada no tiene una medición comparable en este eje.", 13, true));
            else
            {
                var other = frontier.Where(p => p.Id != focus.Id && p.Cost <= focus.Cost).LastOrDefault();
                if (other.Id == null) other = frontier.FirstOrDefault(p => p.Id != focus.Id);
                var caption = $"{focus.Label} · {Score(focus.Score)} · {Format(focus.Cost)}";
                if (other.Id != null)
                {
                    var difference = other.Score - focus.Score;
                    var delta = other.Cost - focus.Cost;
                    caption += $"    {other.Label} · " + (delta == 0 ? "igual costo" : $"{Format(Math.Abs(delta))} {(delta > 0 ? "más" : "menos")}")
                        + $" · {difference.ToString("+0.##;-0.##;0", Locale)} puntos";
                }
                Children.Add(Label(caption));
            }
            Children.Add(Label((frontier.Length > 1 ? "La línea une las opciones eficientes (frontera de Pareto)." : "Un solo punto en la frontera de Pareto.") +
                (quota ? $"  {anchor.Entry.PlanLabel} · {anchor.Entry.Runs[0].Attempt.Pool}" : ""), 12, true));
        }
        else Children.Add(Label("Hace falta otra configuración con medición comparable para trazar la frontera.", 12, true));
        if (points.Length < data.Ranked.Length)
            Children.Add(Label($"{points.Length} de {data.Ranked.Length} configuraciones comparables en este eje" +
                (quota ? " · Seleccioná una fila para cambiar de cuenta o grupo." : "."), 12, true));
    }

    private void AddRow(Row row, bool pending)
    {
        var button = Link(Columns(row), () =>
        {
            if (!pending) selected = row.Id;
            expanded = expanded == row.Id ? null : row.Id;
            Render();
        });
        Ui.SetButtonSelection(button, row.Id == selected || row.Id == expanded);
        button.ToolTip = row.Entry.SkillsHint;
        Children.Add(button);
        if (expanded != row.Id) return;
        if (!pending)
        {
            var extra = Label($"Tiempo medio   {FormatDuration((long?)row.MeanDurationMs)}     ·     API total estimada   {MoneyRange(row.TotalApiLow, row.TotalApiHigh)}", 12, true);
            extra.Margin = new Thickness(34, 4, 0, 6);
            Children.Add(extra);
        }
        foreach (var run in row.Entry.Runs)
        {
            var score = BenchmarkLeaderboardEngine.RunScorePct(run);
            var result = score.HasValue ? Score(score.Value) : "—";
            var shortUse = Ui.FormatReading(run.Attempt.Measurement(false));
            var weeklyUse = Ui.FormatReading(run.Attempt.Measurement(true));
            AddTaskLink(row, run.Task, $"{result}   ·   5 h {shortUse}   ·   Semanal {weeklyUse}");
        }
        foreach (var task in row.MissingTasks) AddTaskLink(row, task, "Pendiente");
    }

    private void AddTaskLink(Row row, string task, string score)
    {
        var title = names.GetValueOrDefault(task) ?? VersusEngine.ShortTaskName(task);
        var link = Link(Label($"{title}   ·   {score}   ›", 13), () => openTask(task, row.Id));
        link.Margin = new Thickness(26, 0, 0, 0);
        Children.Add(link);
    }

    private Grid Columns(Row? row)
    {
        var grid = new Grid();
        var pending = row?.MissingTasks.Length > 0;
        var widths = narrow || pending ? new[] { 1.6, 1 } : new[] { 2.8, 1.2, 1, 1.1 };
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
        void Put(int column, FrameworkElement content)
        {
            Grid.SetColumn(content, column);
            content.Margin = new Thickness(3, 3, 4, 3);
            grid.Children.Add(content);
        }
        if (row == null)
        {
            string[] titles = ["Modelo y esfuerzo", "Puntaje", "Uso 5 h", "Uso semanal"];
            for (var i = 0; i < widths.Length; i++) Put(i, Label(titles[i], 12, true));
            grid.Margin = new Thickness(8, 0, 8, 0);
            return grid;
        }
        var name = new StackPanel();
        name.Children.Add(Label((pending ? "" : $"{row.Entry.Rank}.  ") + row.Label));
        name.Children.Add(Label(row.Entry.PlanLabel + (row.Entry.HasSkills ? "" : " · Sin skills"), 12, true));
        var identity = new DockPanel();
        if (QuotaLab.Core.Models.ProviderKindExtensions.TryParseName(row.Entry.Provider, out var provider))
        {
            var logo = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) };
            Ui.SetBrandMarkKey(logo, Ui.ModelMarkKey(row.Entry.Model, provider));
            identity.Children.Add(logo);
        }
        identity.Children.Add(name);
        Put(0, identity);
        if (pending)
        {
            Put(1, Label($"{row.Entry.Runs.Length} de {data.Tasks.Length} pruebas  ›"));
            return grid;
        }
        var score = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        score.Children.Add(Label(Score(row.ScorePct)));
        var bar = new ProgressBar { Maximum = 100, Value = row.ScorePct, Height = 4, Margin = new Thickness(0, 4, 8, 0) };
        bar.SetResourceReference(Control.ForegroundProperty, "AccentPrimary");
        score.Children.Add(bar);
        score.ToolTip = "Promedio por prueba.";
        Put(1, score);
        string Usage(double? total, int count) => total.HasValue ? Points(total)
            : count > 0 && count < row.Entry.Runs.Length ? $"{count}/{row.Entry.Runs.Length} medidas" : "—";
        var shortUse = Usage(row.Total5h, row.Entry.Obs5hCount);
        var weekUse = Usage(row.TotalWeek, row.Entry.ObsWeekCount);
        if (narrow)
        {
            name.Children.Add(Label($"5 h {shortUse} · Semanal {weekUse}"));
        }
        else
        {
            Put(2, Label(shortUse));
            Put(3, Label(weekUse + "   ›"));
        }
        return grid;
    }
}

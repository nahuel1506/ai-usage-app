using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Charts;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal static class MatrixPresentation
{
    internal static string TaskTitle(string id) => BenchmarkCatalog.Tasks.FirstOrDefault(t => t.Id == id)?.QueueLabel
        ?? VersusEngine.ShortTaskName(id);

    internal static string TaskHint(BenchmarkMatrix.TaskKey task) => string.Join("\n", new[]
    {
        task.Name, task.Method, task.Version,
        task.Timeout is > 0 ? $"Límite de {task.Timeout} s" : null,
        task.Clean == false ? "Auditoría incompleta" : null,
    }.Where(s => !string.IsNullOrWhiteSpace(s)));

    internal static string Scope(BenchmarkMatrix.Environment scope) => string.Join(" · ", new[]
    {
        scope.Provider, scope.Plan, scope.Provider == "Antigravity" ? Ui.PoolLabel(scope.Pool) : null,
        scope.Origin switch { BenchmarkRun.Capture => "Capturas", null => "Anteriores", _ => null },
    }.Where(s => !string.IsNullOrWhiteSpace(s)));

    internal static string Units(string mode) => "Puntaje · " + (mode switch
    {
        "api" => "equivalente API", "time" => "tiempo", "week" => "cuota semanal", _ => "cuota de 5 h",
    });

    internal static string Guide(string mode) =>
        "Arriba y a la izquierda, mayor puntaje con " + (mode switch
        {
            "time" => "menos tiempo.", "api" => "menor costo API estimado.", _ => "menos cuota medida.",
        });

    private static string Score(LeaderboardEntry entry) => entry.SingleTaskTestTotal is > 0 && entry.AvgTestsPassed is { } count
        ? $"{Fixed(count, "0.#")}/{entry.SingleTaskTestTotal}" : Percent(entry.ScorePct);

    private static string Metric(LeaderboardEntry entry, string mode)
    {
        if (mode == "api") return MoneyCompact(entry.MedianApiLow);
        if (mode == "time") return entry.MedianDurationMs > 0 ? entry.DurationDisplay : "—";
        if (BenchmarkMatrix.Metric(entry, mode) is { } value) return Percent(value);
        if (entry.Runs.Length > 1) return "Incompleta";
        var reading = entry.Runs[0].Attempt.Measurement(mode == "week");
        return reading.Status switch
        {
            "shared" => "Compartida", "partial" => "Parcial", "combined" => "Combinada",
            _ => Ui.FormatReading(reading),
        };
    }

    private static TextBlock Text(string text, string color = "TextPrimary", double size = 12, bool strong = false) =>
        new()
        {
            Text = text, Foreground = Ui.Theme(color), FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        };

    internal static Button? Table(BenchmarkResultsTabView ui, BenchmarkMatrix matrix, BenchmarkMatrix.Row[] rows,
        BenchmarkMatrix.TaskKey? activeTask, string selectedKey, string mode,
        IReadOnlyDictionary<string, SolidColorBrush> colors, bool byEffort, Action<BenchmarkMatrix.TaskKey?, string?, bool> choose,
        Action<BenchmarkMatrix.TaskKey, LeaderboardEntry> prepare)
    {
        var table = ui.MatrixGrid;
        table.Children.Clear();
        table.RowDefinitions.Clear();
        table.ColumnDefinitions.Clear();
        var cellStyle = (Style)ui.FindResource("MatrixCell");
        var header = Ui.Theme("BgSurfaceAlt");
        var divider = Ui.Theme("BorderSubtle");
        var columns = matrix.Columns;
        var common = activeTask is null && matrix.CommonEntries.Length > 0;
        const double minWidth = 90;
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.9, GridUnitType.Star), MinWidth = 168, MaxWidth = 410 });
        foreach (var _ in columns)
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = minWidth });
        for (var i = 0; i < rows.Length + (common ? 3 : 2); i++)
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        void Place(FrameworkElement child, int row, int col, int span = 1)
        {
            Grid.SetRow(child, row);
            Grid.SetColumn(child, col);
            Grid.SetColumnSpan(child, span);
            table.Children.Add(child);
        }
        Border Head(UIElement label, bool edge = false) => new()
        {
            Background = header, BorderBrush = divider, BorderThickness = new Thickness(edge ? 1 : 0, 0, 0, 0),
            Padding = new Thickness(8, 5, 8, 5), Child = label,
        };
        var corner = Head(Text("Tarea", "TextMuted"));
        Grid.SetRowSpan(corner, 2);
        Place(corner, 0, 0);
        int col = 1;
        var aliases = columns.GroupBy(c => (c.Model, c.Effort))
            .Where(g => g.Select(BenchmarkMatrix.Variant).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var group in columns.GroupBy(c => (c.Model, c.Effort, Variant: BenchmarkMatrix.Variant(c))))
        {
            var key = byEffort ? group.Key.Effort : group.Key.Model;
            var content = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(new Ellipse
            {
                Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center,
                Fill = colors.TryGetValue(key, out var brush) ? brush : Ui.Theme("AccentPrimary"), Margin = new Thickness(0, 0, 6, 0),
            });
            var model = aliases.Contains((group.Key.Model, group.Key.Effort)) && group.Key.Variant.Length > 0
                ? group.Key.Variant : group.Key.Model;
            var name = new ModelMetadata { Model = model, Effort = group.Key.Effort, IsEmphasized = true,
                ToolTip = $"{model} · {group.Key.Effort}" };
            content.Children.Add(name);
            Place(Head(content, true), 0, col, group.Count());
            var packs = group.Count(c => c.HasSkills);
            var first = true;
            foreach (var config in group)
            {
                var pack = config.Runs[0].Attempt;
                var label = !config.HasSkills ? "Sin skills" : packs == 1 ? "Con skills"
                    : pack.SkillsHash is { Length: >= 5 } hash ? $"Skills · {hash[..5]}" : pack.NormalizedSkills;
                var sub = Text(label, "TextMuted", 11.5);
                sub.MaxWidth = 175;
                sub.TextAlignment = TextAlignment.Center;
                sub.ToolTip = config.SkillsHint;
                Place(Head(sub, first), 1, col++);
                first = false;
            }
        }

        Button? selected = null;
        var rowIndex = 2;
        var repeated = matrix.Rows.GroupBy(r => r.Task.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        void AddRow(BenchmarkMatrix.TaskKey? task, LeaderboardEntry[] results)
        {
            var active = task == activeTask;
            var line = new Border
            {
                BorderBrush = divider, BorderThickness = new Thickness(0, 0, 0, 1),
                Background = active ? Ui.Theme("BgSurfaceTint") : Brushes.Transparent, IsHitTestVisible = false,
            };
            Place(line, rowIndex, 0, columns.Length + 1);
            var title = task is null ? "Promedio en común" : TaskTitle(task.Name);
            var head = new DockPanel();
            var icon = new Path
            {
                Data = (Geometry)ui.FindResource(active ? "IconTrendGeo" : "IconChevronRightGeo"),
                Width = 12, Height = 12, Stretch = Stretch.Uniform, StrokeThickness = 1.5,
                Stroke = Ui.Theme(active ? "AccentPrimary" : "TextMuted"), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            head.Children.Add(icon);
            var name = new StackPanel { MaxWidth = 345 };
            name.Children.Add(Text(title, active ? "AccentPrimary" : "TextPrimary", 13, active));
            if (task is not null && repeated.Contains(task.Name))
            {
                var date = results.Max(e => e.Runs[0].Attempt.Sent).ToLocalTime();
                var ver = task.Version?.Replace("sha256:", "") ?? "Sin versión";
                name.Children.Add(Text($"{date:dd/MM HH:mm} · {ver[..Math.Min(10, ver.Length)]}", "TextMuted", 11.5));
            }
            head.Children.Add(name);
            var rowButton = new Button
            {
                Style = cellStyle, Content = head, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ToolTip = task is null ? "Se comparan las mismas versiones de cada tarea." : TaskHint(task),
            };
            AutomationProperties.SetName(rowButton, $"Representar {title}");
            rowButton.Click += (_, _) => choose(task, selectedKey, false);
            Place(rowButton, rowIndex, 0);
            var lookup = results.ToDictionary(e => e.Key);
            var canPrepare = task is not null && matrix.Scope.Origin == BenchmarkRun.Suite &&
                BenchmarkCatalog.Tasks.Any(t => t.Id == task.Name && t.CanRunIsolated && !t.IsCustom);
            for (var i = 0; i < columns.Length; i++)
            {
                var column = columns[i];
                var button = new Button { Style = cellStyle };
                var config = $"{title} · {column.Model} · {column.Effort} · {column.SkillsLabel}";
                if (!lookup.TryGetValue(column.Key, out var entry))
                {
                    var enabled = canPrepare && (!column.HasSkills || !string.IsNullOrWhiteSpace(column.Runs[0].Attempt.SkillsHash));
                    button.Content = Text(enabled ? "+ Preparar" : "—", enabled ? "AccentPrimary" : "TextMuted");
                    button.IsEnabled = enabled;
                    button.ToolTip = enabled ? $"Configurar sin ejecutar · {config}" : "Sin corrida evaluada para esta configuración";
                    ToolTipService.SetShowOnDisabled(button, true);
                    if (enabled) button.Click += (_, _) => prepare(task!, column);
                }
                else
                {
                    var chosen = active && entry.Key == selectedKey;
                    var metric = Metric(entry, mode);
                    var result = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
                    var count = Text(Score(entry), chosen ? "OnAccent" : "TextPrimary", 13, true);
                    count.Margin = new Thickness(0, 0, 6, 0);
                    result.Children.Add(count);
                    var ink = BenchmarkMatrix.Metric(entry, mode).HasValue ? "TextMuted" : "AccentAmber";
                    result.Children.Add(Text(metric, chosen ? "OnAccent" : ink, 11.5));
                    button.Content = result;
                    button.ToolTip = $"{config}\n{entry.ScoreHint}\n{Units(mode)} · {metric}";
                    if (chosen)
                    {
                        selected = button;
                        button.Background = Ui.Theme("AccentPrimary");
                    }
                    if (active)
                    {
                        button.Tag = entry.Key;
                        button.MouseEnter += (_, _) => ChartRenderer.HighlightBenchmarkPoint(ui.BenchmarkScatterChart, entry.Key);
                        button.MouseLeave += (_, _) => ChartRenderer.HighlightBenchmarkPoint(ui.BenchmarkScatterChart, null);
                    }
                    button.Click += (_, _) => choose(task, entry.Key, false);
                }
                AutomationProperties.SetName(button, button.ToolTip.ToString());
                Place(button, rowIndex, i + 1);
            }
            rowIndex++;
        }

        if (common) AddRow(null, matrix.CommonEntries);
        foreach (var row in rows) AddRow(row.Task, row.Entries);
        return selected;
    }

    internal static void Hover(BenchmarkResultsTabView view, string? key)
    {
        foreach (var cell in view.MatrixGrid.Children.OfType<Button>().Where(b => b.Tag is string))
        {
            if ((string)cell.Tag == key) cell.SetResourceReference(Control.BorderBrushProperty, "AccentPrimary");
            else cell.ClearValue(Control.BorderBrushProperty);
        }
    }

    internal static void Detail(BenchmarkResultsTabView ui, LeaderboardEntry entry, LeaderboardEntry[] entries,
        QuotaAvailability windows, string axis, bool includeApi, bool comparable, Action<LeaderboardEntry> open)
    {
        var panel = ui.MatrixDetail;
        panel.Children.Clear();
        var title = new ModelMetadata { Model = entry.Model, Effort = entry.Effort, IsEmphasized = true };
        System.Windows.Documents.TextElement.SetFontSize(title, 15);
        var variant = BenchmarkMatrix.Variant(entry);
        if (variant.Length > 0 && variant != entry.Model) title.ToolTip = variant;
        panel.Children.Add(title);
        var skills = Text(entry.SkillsLabel, "TextMuted");
        skills.ToolTip = entry.SkillsHint;
        panel.Children.Add(skills);
        var headline = new WrapPanel { Margin = new Thickness(0, 9, 0, 10) };
        headline.Children.Add(Text(Percent(entry.ScorePct), size: 27, strong: true));
        var caption = Text(entry.SingleTaskTestTotal > 0 ? $"{Score(entry)} pruebas" :
            entry.TotalRuns == 1 ? "1 corrida" : $"{entry.TotalRuns} corridas", "TextMuted");
        caption.Margin = new Thickness(6, 0, 0, 4);
        caption.VerticalAlignment = VerticalAlignment.Bottom;
        headline.Children.Add(caption);
        panel.Children.Add(headline);
        void MetricRow(string label, string key)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var value = Text(Metric(entry, key), axis == key ? "AccentPrimary" : "TextPrimary", 12, true);
            DockPanel.SetDock(value, Dock.Right);
            if (key == "api") value.ToolTip = entry.MedianApiCost?.FormatTooltip();
            row.Children.Add(value);
            row.Children.Add(Text(label, axis == key ? "AccentPrimary" : "TextMuted"));
            panel.Children.Add(row);
        }
        if (windows.HasFiveHours) MetricRow("Cuota de 5 h", "5h");
        if (windows.HasWeekly) MetricRow("Cuota semanal", "week");
        MetricRow("Tiempo", "time");
        if (includeApi) MetricRow("Equivalente API", "api");

        var alternative = comparable ? entries.Where(e => e.Key != entry.Key && e.Model == entry.Model &&
                e.Effort == entry.Effort && BenchmarkMatrix.Variant(e) == BenchmarkMatrix.Variant(entry)
                && e.HasSkills != entry.HasSkills).ToArray() : [];
        string? summary = null;
        if (!BenchmarkMatrix.Metric(entry, axis).HasValue)
            summary = "Sin un valor comparable para este eje. La corrida se conserva en la matriz.";
        else if (alternative.Length == 1 && BenchmarkMatrix.Metric(alternative[0], axis).HasValue)
        {
            var other = alternative[0];
            summary = $"{(other.HasSkills ? "Con" : "Sin")} skills, {Score(other)} de puntaje y {Metric(other, axis)}";
            if (other.SingleTaskTestTotal > 0)
                summary = $"{(other.HasSkills ? "Con" : "Sin")} skills, {Score(other)} pruebas y {Metric(other, axis)}";
        }
        if (summary is not null)
        {
            var text = Text(summary, "TextMuted");
            text.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(new Border { BorderBrush = Ui.Theme("BorderSubtle"), BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 9, 0, 0), Margin = new Thickness(0, 7, 0, 0), Child = text });
        }
        var details = new Button
        {
            Content = "Ver corridas del modelo", HorizontalAlignment = HorizontalAlignment.Left, Style = (Style)ui.FindResource("SubtleAccentButton"),
            FontSize = 12, Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(9, 5, 9, 5),
            ToolTip = "Abrir en la clasificación todas las corridas filtradas de esta configuración",
        };
        details.Click += (_, _) => open(entry);
        panel.Children.Add(details);
    }
}

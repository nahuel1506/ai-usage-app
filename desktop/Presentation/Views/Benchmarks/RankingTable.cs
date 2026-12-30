using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class RankingTable(bool compact, bool singleTask, bool quality, bool fiveHours)
{
    internal const double CompactWidth = 735;

    internal static TextBlock Text(string value, double size = 13, string color = "TextPrimary", bool strong = false)
    {
        var text = new TextBlock
        {
            Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = strong || size >= 15 ? FontWeights.SemiBold : FontWeights.Normal
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, color);
        return text;
    }

    internal static Button Link(object content, Action action, string style = "ReadingLink")
    {
        var button = new Button { Content = content, Style = Ui.FindStyle(style), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) => action();
        return button;
    }

    internal static string ModelName(BenchmarkCandidate a) => string.IsNullOrWhiteSpace(a.Model) ? "Sin modelo" : a.Model;

    internal static ModelMetadata Model(BenchmarkCandidate a) => new()
    {
        Model = ModelName(a), Effort = a.Effort, IsEmphasized = true
    };

    internal static string Name(Row row)
    {
        var a = row.Runs[0].Attempt;
        return ModelLabel(ModelName(a), a.Effort) + (a.HasSkills ? $" · {SkillSummary(row.Runs[0])}" : "");
    }

    internal static string SkillSummary(BenchmarkRun run)
    {
        if (run.Trial?.SkillNames is { Length: > 1 } names)
            return CountLabel(names.Length, "skill");
        var label = run.Attempt.NormalizedSkills;
        // Older journals have just the presentation label, either a small explicit list or a named pack.
        int end = label.IndexOf(" skills (", StringComparison.Ordinal);
        if (end > 0 && int.TryParse(label.AsSpan(0, end), out int count)) return CountLabel(count, "skill");
        return label.Contains(" + ", StringComparison.Ordinal) ? CountLabel(label.Split(" + ").Length, "skill") : label;
    }

    internal static string ScopeName(Row row)
    {
        var a = row.Runs[0].Attempt;
        return string.Join(" · ", new[] { a.Provider, a.ComparisonPlan, a.Pool }
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    // Keep ordinary names short. Add context only when two selectable rows would read identically.
    internal static Dictionary<string, string> Descriptions(IEnumerable<Row> rows)
    {
        var descriptions = new Dictionary<string, string>();
        foreach (var sameName in rows.GroupBy(Name))
        {
            var siblings = sameName.ToArray();
            var accounts = siblings.DistinctBy(o => o.QuotaScope).OrderBy(o => o.QuotaScope, StringComparer.Ordinal).ToArray();
            foreach (var row in siblings)
            {
                var run = row.Runs[0];
                var parts = new List<string>();
                var exact = siblings.Where(x => x.Runs[0].Attempt.NormalizedSkills == run.Attempt.NormalizedSkills).ToArray();
                if (run.Attempt.HasSkills)
                    parts.Add(exact.Length != siblings.Length ? run.Attempt.NormalizedSkills : SkillSummary(run));
                if (accounts.Length > 1)
                {
                    var caption = ScopeName(row);
                    if (accounts.Count(x => ScopeName(x) == caption) > 1)
                        caption = $"Cuenta {Array.FindIndex(accounts, x => x.QuotaScope == row.QuotaScope) + 1} · {caption}";
                    parts.Add(caption);
                }
                if (exact.Count(x => x.QuotaScope == row.QuotaScope) > 1)
                {
                    if (run.Protocol?.Variant is { Length: > 0 } variant) parts.Add(variant);
                    var digest = run.Protocol?.SkillsDigest ?? run.Attempt.SkillsHash;
                    if (!string.IsNullOrEmpty(digest)) parts.Add("#" + digest[..Math.Min(8, digest.Length)]);
                }
                descriptions[row.Id] = string.Join(" · ", parts);
            }
        }
        return descriptions;
    }

    internal static string Duration(double? ms) => ms switch
    {
        null => "—",
        < 1000 => Fixed(ms.Value, "0.#") + " ms",
        _ => PromptDuration((long)Math.Round(ms.Value))
    };

    internal static string Api(double? low, double? high) =>
        low == null || high == null ? "—" : "US" + MoneyRange(low, high);

    internal static string Score(BenchmarkRun run)
    {
        if (!BenchmarkLeaderboardEngine.RunScorePct(run).HasValue) return "—";
        if (run.IsOptimization) return Ui.QualityScore(run);
        return run.Evaluation is { Completed: { } completed, Total: > 0 } evaluation
            ? $"{completed} / {evaluation.Total}" : Percent(BenchmarkLeaderboardEngine.RunScorePct(run));
    }

    internal static T[] Page<T>(Panel bar, PaginatorState pages, T[] all, string name, Action render)
    {
        bar.Children.Clear();
        var (visible, count) = pages.Slice(all);
        if (count == 1) return visible;
        var range = Text($"{pages.FirstItemIndex + 1}–{pages.FirstItemIndex + visible.Length} de {Number(all.Length)}", 12, "TextMuted");
        range.Margin = new Thickness(8, 0, 5, 0);
        bar.Children.Add(range);
        foreach (int step in new[] { -1, 1 })
        {
            var target = pages.Page + step;
            var icon = Ui.Icon("IconChevronRightGeo", "AccentPrimary", 13, default, 1.8);
            if (step < 0) icon.LayoutTransform = new RotateTransform(180);
            var button = Link(icon, () => { pages.Page = target; render(); });
            button.Padding = new Thickness(7, 7, 7, 7);
            button.IsEnabled = target >= 0 && target < count;
            AutomationProperties.SetName(button, $"{(step < 0 ? "Anterior" : "Siguiente")} página de {name}");
            bar.Children.Add(button);
        }
        return visible;
    }

    private readonly string[] titles = fiveHours ? ["5 h", "Semanal", "Equiv. API", "Tiempo"]
        : ["Semanal", "Equiv. API", "Tiempo"];
    private string ScoreHeading => quality ? "Calidad" : "Aciertos";

    internal static Button CompareAction(Row row, Action<Button, Row> open)
    {
        var caption = new StackPanel { Orientation = Orientation.Horizontal };
        caption.Children.Add(Text("Comparar", 12.5, "AccentPrimary"));
        caption.Children.Add(Ui.Icon("IconChevronRightGeo", "TextMuted", 13, new Thickness(5, 0, 0, 0)));
        var button = new Button
        {
            Content = caption, Style = Ui.FindStyle("ReadingLink"), CommandParameter = row.Id,
            Padding = new Thickness(12, 5, 4, 5), BorderThickness = new Thickness(0, 0, 0, 1),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        button.SetResourceReference(Control.BorderBrushProperty, "BorderSubtle");
        AutomationProperties.SetName(button, "Comparar " + Name(row));
        button.Click += (_, _) => open(button, row);
        return button;
    }

    internal Border Header()
    {
        var header = Cells(Text("Modelo y esfuerzo", 12, "TextMuted"), Text(ScoreHeading, 12, "TextMuted"), null);
        var border = new Border { Child = header, Padding = new Thickness(5, 10, 6, 9), BorderThickness = new Thickness(0, 0, 0, 1) };
        border.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        return border;
    }

    internal Button Entry(Row row, string description, bool selected, Action click)
    {
        var name = new DockPanel();
        var position = Text(row.Rank.ToString(Locale), 13, selected ? "AccentPrimary" : "TextMuted");
        position.Width = 23;
        name.Children.Add(position);
        var arrow = Ui.Icon("IconChevronRightGeo", "TextMuted", 13, new Thickness(7, 0, 0, 0));
        if (selected) arrow.LayoutTransform = new RotateTransform(90);
        DockPanel.SetDock(arrow, Dock.Right);
        name.Children.Add(arrow);
        var title = new StackPanel { Children = { Model(row.Runs[0].Attempt) }, VerticalAlignment = VerticalAlignment.Center };
        if (description.Length > 0) title.Children.Add(Text(description, 12, "TextMuted"));
        name.Children.Add(title);

        var result = singleTask ? Score(row.Runs[0]) : Fixed(row.ScorePct, "0.#") + " %";
        var score = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var value = Text(result, 13.5, strong: true);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        score.Children.Add(value);
        var bar = new ProgressBar { Value = row.ScorePct, Maximum = 100, Height = 4, Width = 67,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 5, 0, 0) };
        bar.SetResourceReference(Control.ForegroundProperty, "AccentSecondary");
        bar.SetResourceReference(Control.BackgroundProperty, "TrackBg");
        score.Children.Add(bar);

        var amounts = row.Amounts;
        var values = new[] { Percent(amounts.FiveHours), Percent(amounts.Weekly),
            Api(amounts.ApiLow, amounts.ApiHigh), Duration(amounts.DurationMs) };
        if (!fiveHours) values = values[1..];
        var button = RowButton(Cells(name, score, values), row.Id, click, selected);
        AutomationProperties.SetName(button, $"Puesto {row.Rank} · {Name(row)} · {ScoreHeading} {result} · "
            + string.Join(" · ", titles.Zip(values, (key, amount) => $"{key} {amount}")));
        return button;
    }

    internal static Button RowButton(FrameworkElement content, object tag, Action click, bool selected = false)
    {
        var button = Link(content, click);
        button.Tag = tag;
        button.Padding = new Thickness(5, 8, 6, 8);
        button.MinHeight = 47;
        button.BorderThickness = new Thickness(0, 0, 0, 1);
        button.SetResourceReference(Control.BorderBrushProperty, "BorderSubtle");
        if (selected) button.SetResourceReference(Control.BackgroundProperty, "BgSelected");
        Selector.SetIsSelected(button, selected);
        return button;
    }

    private Grid Cells(FrameworkElement identity, FrameworkElement score, string[]? values)
    {
        var grid = new Grid();
        void Add(FrameworkElement item, double width)
        {
            Grid.SetColumn(item, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            grid.Children.Add(item);
        }
        identity.Margin = new Thickness(0, 0, 9, 0);
        Add(identity, 3.65);
        score.HorizontalAlignment = HorizontalAlignment.Right;
        Add(score, compact ? 1.4 : 1.55);
        if (compact && values == null) return grid;
        var strip = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        for (var i = 0; i < titles.Length; i++)
        {
            var cell = Text(values?[i] ?? titles[i], values == null || compact ? 12 : 13,
                values == null ? "TextMuted" : "TextPrimary");
            if (compact)
            {
                var pair = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 14, 0) };
                pair.Children.Add(Text(titles[i] + "  ", 12, "TextMuted"));
                pair.Children.Add(cell);
                strip.Children.Add(pair);
            }
            else
            {
                cell.TextAlignment = TextAlignment.Right;
                cell.Margin = new Thickness(7, 0, 0, 0);
                Add(cell, titles[i] switch { "Equiv. API" => 1.5, "Tiempo" => 1.35, _ => 1 });
            }
        }
        if (compact)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumnSpan(strip, grid.ColumnDefinitions.Count);
            Grid.SetRow(strip, 1);
            grid.Children.Add(strip);
        }
        return grid;
    }
}

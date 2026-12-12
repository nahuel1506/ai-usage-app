using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal static class TaskResults
{
    private sealed record Configuration(string Key, BenchmarkRun[] History, BenchmarkRun? Evaluated)
    {
        internal BenchmarkRun Display => Evaluated ?? History[0];
        internal double? Score => Evaluated is null ? null : BenchmarkLeaderboardEngine.RunScorePct(Evaluated);
    }

    internal static FrameworkElement Build(LibraryTask task, IEnumerable<BenchmarkRun> runs,
        string? expandedKey, Action newRun, Action<BenchmarkRun> openRun, Action<string?> onExpanded,
        Func<BenchmarkRun, bool>? isCurrent = null) =>
        Build(task.Name, runs, expandedKey, newRun, openRun, onExpanded, isCurrent, task.Group, task.Hint);

    internal static FrameworkElement Build(string title, IEnumerable<BenchmarkRun> runs,
        string? expandedKey, Action? newRun, Action<BenchmarkRun> openRun, Action<string?> onExpanded,
        Func<BenchmarkRun, bool>? isCurrent = null, string? category = null, string? hint = null)
    {
        var attempts = runs.ToArray();
        var scoped = isCurrent is null ? attempts : attempts.Where(isCurrent);
        var comparable = GeneralRanking.ComparableRuns(scoped).ToHashSet<BenchmarkRun>(ReferenceEqualityComparer.Instance);
        var groups = attempts.GroupBy(GeneralRanking.ConfigurationId).Select(group =>
        {
            var ordered = group.OrderByDescending(run => run.Attempt.Sent)
                .ThenBy(run => run.RunId, StringComparer.Ordinal).ToArray();
            return new Configuration(group.Key, ordered, ordered.FirstOrDefault(comparable.Contains));
        }).OrderByDescending(group => group.Score)
          .ThenByDescending(group => group.Display.Attempt.Sent).ToArray();

        var panel = new StackPanel();
        panel.Children.Add(Header(title, category, hint, attempts.Length, newRun));
        if (groups.Length == 0)
        {
            panel.Children.Add(Text("Todavía no hay resultados para esta prueba.", muted: true));
            return panel;
        }

        var pager = new BenchmarkDetailPager();
        var history = new StackPanel { Margin = new Thickness(8, 8, 8, 8) };
        var host = new Border { Child = history };
        host.SetResourceReference(Border.BackgroundProperty, "BgCanvas");
        Action? close = null;
        foreach (var section in groups.GroupBy(group => group.Evaluated is not null))
        {
            var label = Text(section.Key ? "Última corrida evaluada por configuración" : "Otras corridas",
                size: 15, strong: true);
            label.Margin = new Thickness(0, section.Key ? 0 : 12, 0, 8);
            panel.Children.Add(label);
            var headings = Columns(Text("Modelo y esfuerzo", muted: true), Text("Resultado", muted: true),
                NumberCell("Uso 5 h", true), NumberCell("Uso semanal", true), NumberCell("Duración", true), null);
            headings.Margin = new Thickness(7, 4, 7, 5);
            panel.Children.Add(headings);
            foreach (var group in section)
            {
                var arrow = Chevron();
                var row = ConfigurationRow(group, arrow);
                panel.Children.Add(row);
                if (group.History.Length == 1)
                {
                    row.Click += (_, _) => openRun(group.Display);
                    if (expandedKey == group.Key)
                    {
                        row.Loaded += (_, _) => row.BringIntoView();
                        Ui.SetButtonSelection(row, true);
                    }
                    continue;
                }
                void RenderHistory() => ShowHistory(history, group, pager, comparable, openRun, RenderHistory);
                void Toggle()
                {
                    bool wasOpen = Selector.GetIsSelected(row);
                    close?.Invoke();
                    close = null;
                    if (wasOpen) return;
                    Selector.SetIsSelected(row, true);
                    arrow.LayoutTransform = new RotateTransform(90);
                    RenderHistory();
                    panel.Children.Insert(panel.Children.IndexOf(row) + 1, host);
                    close = () =>
                    {
                        Selector.SetIsSelected(row, false);
                        arrow.LayoutTransform = Transform.Identity;
                        panel.Children.Remove(host);
                    };
                }
                row.Click += (_, _) =>
                {
                    Toggle();
                    onExpanded(Selector.GetIsSelected(row) ? group.Key : null);
                };
                if (expandedKey == group.Key)
                {
                    Toggle();
                    row.Loaded += (_, _) => row.BringIntoView();
                }
            }
        }
        return panel;
    }

    private static DockPanel Header(string title, string? category, string? hint, int count, Action? newRun)
    {
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 20) };
        if (newRun is not null)
        {
            var launch = new Button
            {
                Content = "Nueva corrida", Style = Ui.FindStyle("PrimaryButton"),
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 0, 0, 0)
            };
            launch.SetResourceReference(ContentControl.ContentTemplateProperty, "ActionCaption");
            launch.SetResourceReference(Ui.HeaderIconProperty, "IconPlayGeo");
            launch.Click += (_, _) => newRun();
            DockPanel.SetDock(launch, Dock.Right);
            header.Children.Add(launch);
        }
        var heading = new StackPanel();
        var name = Text(title, size: 21, strong: true);
        name.TextWrapping = TextWrapping.Wrap;
        name.ToolTip = hint;
        heading.Children.Add(name);
        var summary = count == 1 ? "1 corrida" : $"{count} corridas";
        heading.Children.Add(Text(category is null ? summary : $"{category} · {summary}", muted: true));
        header.Children.Add(heading);
        return header;
    }

    private static Viewbox Chevron() =>
        Ui.Icon("IconChevronRightGeo", Ui.Theme("TextMuted"), 12, new Thickness(0));

    private static Button ConfigurationRow(Configuration group, Viewbox arrow)
    {
        var run = group.Display;
        var attempt = run.Attempt;
        var identity = new DockPanel();
        var providerName = attempt.Provider;
        if (ProviderKindExtensions.TryParseName(attempt.Provider, out var provider))
        {
            providerName = provider.DisplayName();
            var mark = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 9, 0) };
            Ui.SetBrandMarkKey(mark, Ui.ModelMarkKey(attempt.Model, provider));
            identity.Children.Add(mark);
        }
        var model = new StackPanel();
        var effort = string.IsNullOrWhiteSpace(attempt.Effort) ? "Por defecto" : EffortLabel(attempt.Effort);
        var modelName = string.IsNullOrWhiteSpace(attempt.Model) ? "Sin modelo" : attempt.Model;
        model.Children.Add(Text(modelName, strong: true));
        var context = $"{providerName} · {effort} · {attempt.NormalizedSkills}";
        var date = attempt.Sent.ToLocalTime().ToString("dd/MM HH:mm", Locale);
        var historyLabel = group.History.Length > 1 ? $"{group.History.Length} corridas" : date;
        model.Children.Add(Text($"{historyLabel} · {context}", muted: true));
        identity.Children.Add(model);
        identity.ToolTip = $"{modelName} · {context}\n{attempt.ComparisonPlan} · {date}";
        var count = group.History.Length == 1 ? "1 corrida" : $"{group.History.Length} corridas";
        return Row(run, identity, arrow, $"{modelName} · {context} · {count}");
    }

    private static void ShowHistory(StackPanel history, Configuration group, BenchmarkDetailPager pager,
        HashSet<BenchmarkRun> comparable, Action<BenchmarkRun> openRun, Action refresh)
    {
        history.Children.Clear();
        foreach (var item in pager.Show(history, group.Key, group.History, refresh))
        {
            var date = item.Attempt.Sent.ToLocalTime().ToString("dd/MM/yyyy · HH:mm", Locale);
            var stamp = new StackPanel();
            stamp.Children.Add(Text(date));
            if (!comparable.Contains(item)) stamp.Children.Add(Text(Reason(item), muted: true));
            var entry = Row(item, stamp, Chevron(), date);
            entry.Click += (_, _) => openRun(item);
            history.Children.Add(entry);
        }
    }

    private static string Reason(BenchmarkRun run) => run switch
    {
        { Origin: BenchmarkRun.Capture } => "Captura",
        { Origin: BenchmarkRun.Imported } => "Importada",
        { Protocol.AuditClean: false } => "Verificación de integridad fallida",
        _ when !BenchmarkLeaderboardEngine.RunScorePct(run).HasValue => run.RunStatus ?? "Sin evaluar",
        { TaskVersion: null } => "Versión sin identificar",
        _ => "Otra cuenta, plan o versión"
    };

    private static Button Row(BenchmarkRun run, FrameworkElement name, Viewbox arrow, string description)
    {
        var attempt = run.Attempt;
        var score = BenchmarkLeaderboardEngine.RunScorePct(run);
        var result = score is null ? Ui.FormatVerdict(run).Text
            : run.IsOptimization ? Ui.QualityScore(run)
            : run.Evaluation is { Completed: { } passed, Total: > 0 } evaluation
                ? $"{passed} / {evaluation.Total}" : Percent(score);
        var value = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        value.Children.Add(Text(result, strong: true));
        if (score.HasValue && run.IsOptimization && run.Evaluation is { Completed: int valid, Total: > 0 } quality)
            value.Children.Add(Text($"{valid}/{quality.Total} válidos", muted: true));
        if (score.HasValue)
        {
            var bar = new ProgressBar { Height = 4, BorderThickness = new Thickness(0), Value = score.Value,
                Margin = new Thickness(0, 4, 0, 0), ToolTip = Percent(score) };
            bar.SetResourceReference(Control.ForegroundProperty, "AccentPrimary");
            bar.SetResourceReference(Control.BackgroundProperty, "TrackBg");
            value.Children.Add(bar);
        }
        var duration = run.RunStatus == BenchmarkRun.Running ? "En curso" : FormatDuration(attempt.DurationMs);
        var shortUse = NumberCell(Ui.FormatReading(attempt.Measurement(false)));
        var weekUse = NumberCell(Ui.FormatReading(attempt.Measurement(true)));
        var time = NumberCell(duration, true);
        time.ToolTip = attempt.TokensTotal.HasValue ? $"{duration} · {Number(attempt.TokensTotal)} tokens" : duration;
        var button = new Button
        {
            Content = Columns(name, value, shortUse, weekUse, time, arrow),
            Style = Ui.FindStyle("SegmentButton"), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(7, 9, 7, 9), BorderThickness = new Thickness(0, 0, 0, 1),
            FontWeight = FontWeights.Normal
        };
        button.SetResourceReference(Control.BorderBrushProperty, "BorderSubtle");
        AutomationProperties.SetName(button, $"{description} · {result} · Uso 5 h {shortUse.Text} · Uso semanal {weekUse.Text} · {duration}");
        return button;
    }

    private static Grid Columns(FrameworkElement name, FrameworkElement score, TextBlock shortUse, TextBlock weekUse, TextBlock duration, Viewbox? arrow)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.6, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 70 });
        foreach (var quota in new[] { shortUse, weekUse })
        {
            quota.TextWrapping = TextWrapping.Wrap;
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 90 });
        }
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 107 });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        foreach (var item in new FrameworkElement?[] { name, score, shortUse, weekUse, duration, arrow })
        {
            if (item is null) continue;
            Grid.SetColumn(item, row.Children.Count);
            row.Children.Add(item);
        }
        return row;
    }

    private static TextBlock NumberCell(string label, bool muted = false)
    {
        var text = Text(label, muted);
        text.TextAlignment = TextAlignment.Right;
        return text;
    }

    private static TextBlock Text(string label, bool muted = false, double size = 13, bool strong = false)
    {
        var text = new TextBlock
        {
            Text = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            FontSize = muted ? 12 : size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, 0, 6, 0)
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextMuted" : "TextPrimary");
        return text;
    }
}

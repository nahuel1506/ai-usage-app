using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;
using SkillCase = QuotaLab.Modules.Benchmarks.Domain.BenchmarkComparisons.SkillCase;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class SkillComparisonView : StackPanel
{
    private readonly ComboBox reference = Picker("Comparar la skill con");
    private readonly ComparisonMetrics metrics = new();
    private SkillCase current = null!;
    private readonly StackPanel body = new();
    private readonly TextBlock activation = Text("", 12, "TextMuted");
    private IReadOnlyDictionary<string, BenchmarkApiCost>? prices;
    internal event Action<BenchmarkRun?>? TrialRequested;

    internal SkillComparisonView(SkillCase[] cases, Func<string, string> taskName, string? reportSkill = null)
    {
        var panel = new StackPanel();
        var section = new Border { Child = panel, Margin = new(0, 6, 0, 7), Padding = new(0, 8, 0, 7),
            BorderThickness = new(0, 1, 0, 1) };
        section.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        Children.Add(section);
        var arrow = Ui.Icon("IconChevronRightGeo", "TextMuted", 13, new Thickness(7, 0, 0, 0));
        var caption = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            Ui.Icon("IconLabGeo", "AccentPrimary", 15, new Thickness(0, 0, 7, 0)),
            Text(reportSkill ?? "En Benchmarks", 13.5, strong: true)
        }};
        var header = new DockPanel { LastChildFill = false };
        panel.Children.Add(header);
        if (reportSkill == null)
        {
            var start = Link("Probar esta skill", () => TrialRequested?.Invoke(current?.Latest.Runs[0]),
                cases.Length == 0 ? "PrimaryButton" : "ReadingLink");
            Ui.SetHeaderIcon(start, (Geometry)Application.Current.FindResource("IconLabGeo"));
            start.ContentTemplate = (DataTemplate)Application.Current.FindResource("ActionCaption");
            AutomationProperties.SetName(start, "Probar esta skill");
            start.Margin = new Thickness(14, 0, 0, 0);
            DockPanel.SetDock(start, Dock.Right);
            header.Children.Add(start);
        }
        if (cases.Length == 0)
        {
            var empty = new StackPanel { Children =
                { caption, Text("Todavía no hay pruebas comparables para esta skill.", 12, "TextMuted") } };
            header.Children.Add(empty);
            return;
        }

        caption.Children.Add(arrow);
        var toggle = new Button { Content = caption, Style = Ui.FindStyle("ReadingLink") };
        toggle.Click += (_, _) => Expand(body.Visibility != Visibility.Visible);
        toggle.Padding = new Thickness(0, 6, 0, 6);
        AutomationProperties.SetName(toggle, reportSkill ?? "En Benchmarks");
        DockPanel.SetDock(reference, Dock.Right);
        header.Children.Add(toggle);
        header.Children.Add(reference);
        toggle.Margin = new Thickness(0, 0, 14, 0);
        panel.Children.Add(body);
        var context = new WrapPanel { Margin = new(0, 8, 0, 6) };
        if (cases.Length > 1)
        {
            var tasks = Picker("Prueba y modelo de la skill");
            tasks.ItemsSource = cases.Select(c => taskName(c.Latest.Runs[0].Task) + " · " + NameFor(c.Latest)).ToArray();
            tasks.SelectedIndex = 0;
            tasks.SelectionChanged += (_, _) =>
            {
                if (tasks.SelectedIndex >= 0) Select(cases[tasks.SelectedIndex]);
            };
            tasks.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(tasks);
        }
        body.Children.Add(context);
        body.Children.Add(metrics);
        activation.Margin = new(0, 6, 0, 4);
        body.Children.Add(activation);
        reference.SelectionChanged += (_, _) => { if (reference.SelectedIndex >= 0) Render(); };
        Select(cases[0]);
        Expand(true);

        void Select(SkillCase item)
        {
            current = item;
            var run = current.Latest.Runs[0];
            context.Children.Clear();
            context.Children.Add(Model(run.Attempt));
            var label = cases.Length == 1 ? taskName(run.Task) : ScopeName(current.Latest);
            var scope = Text(label, 12, "TextMuted");
            scope.Margin = new Thickness(10, 0, 0, 0);
            context.Children.Add(scope);
            reference.ItemsSource = current.Without != null && current.Previous != null
                ? new[] { "Con y sin la skill", "Versión anterior y última" } : null;
            if (reference.Items.Count > 0) reference.SelectedIndex = 0;
            else Render();
            reference.Visibility = reference.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Expand(bool show)
        {
            body.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            reference.Visibility = show && reference.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            arrow.LayoutTransform = new RotateTransform(show ? -90 : 90);
            AutomationProperties.SetItemStatus(toggle, show ? "Expandido" : "Contraído");
        }
    }

    private static string NameFor(Row row)
    {
        var a = row.Runs[0].Attempt;
        return ModelLabel(a.Model, a.Effort) + " · " + ScopeName(row);
    }

    private static ComboBox Picker(string label)
    {
        var picker = new ComboBox { MinHeight = 32, FontSize = 12.5 };
        picker.SetResourceReference(Control.BorderBrushProperty, "BorderSubtle");
        AutomationProperties.SetName(picker, label);
        return picker;
    }

    internal void UpdatePrices(IReadOnlyDictionary<string, BenchmarkApiCost> costs)
    {
        prices = costs;
        if (current != null) Render();
    }

    private void Render()
    {
        var previous = current.Without == null || reference.SelectedIndex == 1;
        var left = previous ? current.Previous! : current.Without!;
        var latest = current.Latest;
        var skill = latest.Runs[0].Trial?.SkillNames?.SingleOrDefault() ?? latest.Runs[0].Attempt.NormalizedSkills;
        int used = latest.Runs.Count(r => r.Attempt.SkillsActivated?.Contains(skill, StringComparer.OrdinalIgnoreCase) == true);
        activation.Text = used > 0 ? $"Activación registrada en {used} de {BenchmarkGuideSummary.RunsLabel(latest.Runs.Length)} con {skill}."
            : $"Se habilitó {skill}. Sin registro de activación.";
        var dateFormat = previous && left.Runs[0].Attempt.Sent.LocalDateTime.Date == latest.Runs[0].Attempt.Sent.LocalDateTime.Date
            ? "d MMM · HH:mm" : "d MMM";
        string Date(Row row) => row.Runs[0].Attempt.Sent.ToLocalTime().ToString(dateFormat, Locale);
        Row Priced(Row row) => prices == null ? row : row with { Amounts = RankingAmounts.Median(row.Runs, prices) };
        metrics.Show(Priced(left), Priced(latest), previous ? "Anterior · " + Date(left) : "Sin skill",
            (previous ? "Última · " : "Con skill · ") + Date(latest));
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class BenchmarkResultsController
{
    private FrameworkElement? dialog;
    private ActivityDialogLayer? dialogLayer;
    private Action? refreshDialogPrices;

    private void ShowDialog(FrameworkElement anchor, string title, string subtitle, Func<bool, FrameworkElement> build,
        double width)
    {
        dialogLayer = ActivityDialogLayer.For(anchor);
        TrackDialog(RankingDialog.Show(anchor, title, subtitle, build, width));
    }

    private void TrackDialog(FrameworkElement content, Action? refreshPrices = null)
    {
        dialog = content;
        refreshDialogPrices = refreshPrices;
        content.Unloaded += (_, _) =>
        {
            if (dialog == content && dialogLayer?.CurrentContent != content) CloseDialog();
        };
    }

    private void ShowComparison(Button anchor, Row row) => ShowComparison(anchor, row, null);

    private void ShowComparison(Button anchor, Row row, Row? alternative)
    {
        dialogLayer = ActivityDialogLayer.For(anchor);
        var general = General ? board : History.Rank("");
        var comparison = new ModelComparisonView(TaskName, CloseDialog);
        comparison.Controller.Open(general, History.ComparisonRows(), scope, row.Id, alternative?.Id);
        dialogLayer.Open(anchor, "Comparar modelos y esfuerzos", 920, comparison);
        TrackDialog(comparison, () => comparison.Controller.Refresh(General ? board : History.Rank(""), History.ComparisonRows()));
    }

    private void ShowEvolution(object sender, RoutedEventArgs e)
    {
        var anchor = (Button)sender;
        dialogLayer = ActivityDialogLayer.For(anchor);
        var evolution = new ModelEvolutionView(scope, TaskName);
        void Refresh() => evolution.Controller.Show(ModelPerformance.ByGeneration(History.ComparisonRows(), scope));
        Refresh();
        var detail = new ActivityDetail();
        detail.Add(evolution);
        detail.ShowModal(anchor, "Evolución de modelos", 810);
        TrackDialog(dialogLayer.CurrentContent!, Refresh);
    }

    private void CloseDialog()
    {
        if (dialog != null && dialogLayer?.CurrentContent == dialog) dialogLayer.Close();
        dialog = null;
        dialogLayer = null;
        refreshDialogPrices = null;
    }

    private DockPanel PendingEntry(Row row, bool narrow, bool dialog)
    {
        var entry = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        if (!dialog && board.Pending.Length > 1)
        {
            var show = new Button { Content = $"Ver {board.Pending.Length} pendientes", Style = Ui.FindStyle("TextAction") };
            show.Click += (_, _) => ShowPending(show);
            actions.Children.Add(show);
        }
        var missing = CountLabel(row.MissingTasks.Length, "prueba");
        var complete = Link($"Completar {missing}", () =>
        {
            CloseDialog();
            ConfigurationRequested?.Invoke(row.Runs[0], [.. row.MissingTasks]);
        }, "TextAction");
        AutomationProperties.SetName(complete, $"Completar {missing} para {RankingTable.Name(row)}");
        AutomationProperties.SetHelpText(complete, string.Join(", ", row.MissingTasks.Select(TaskName)));
        actions.Children.Add(complete);
        DockPanel.SetDock(actions, narrow ? Dock.Bottom : Dock.Right);
        entry.Children.Add(actions);
        var title = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Ui.Icon("IconTimerGeo", "TextMuted", 15, new Thickness(0, 0, 9, 0)));
        title.Children.Add(Model(row.Runs[0].Attempt));
        var summary = Text($"{Description(row)} · {row.Runs.Length} de {board.Tasks.Length} pruebas", 12, "TextMuted");
        summary.Margin = new Thickness(9, 0, 0, 0);
        title.Children.Add(summary);
        var button = Link(title, () => Filter(!dialog && selected == row ? null : row));
        button.Tag = row.Id;
        button.Padding = new Thickness(3, 9, 6, 9);
        if (selected == row) button.SetResourceReference(Control.BackgroundProperty, "BgSelected");
        AutomationProperties.SetName(button, $"Historial de {RankingTable.Name(row)} · {summary.Text}");
        entry.Children.Add(button);
        return entry;
    }

    private void ShowPending(FrameworkElement anchor)
    {
        var pages = new PaginatorState(8);
        ShowDialog(anchor, "Pruebas pendientes",
            "Cada configuración necesita las mismas tres pruebas para obtener un puesto.", narrow =>
        {
            var rows = new StackPanel();
            var pager = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal };
            void Display()
            {
                rows.Children.Clear();
                foreach (var row in Page(pager, pages, board.Pending, "pendientes", Display))
                    rows.Children.Add(PendingEntry(row, narrow, true));
                rows.Children.Add(pager);
            }
            Display();
            return rows;
        }, 830);
    }

    private void Explain(object sender, RoutedEventArgs e) =>
        ShowDialog((FrameworkElement)sender, "Cómo se calcula el ranking",
            "Usamos la última corrida válida de cada configuración por prueba.", _ =>
        {
            var panel = new StackPanel();
            void Add(string title, string description)
            {
                var heading = Text(title, 14, strong: true);
                heading.Margin = new Thickness(0, 8, 0, 4);
                panel.Children.Add(heading);
                panel.Children.Add(Text(description, 13, "TextMuted"));
            }
            if (General)
            {
                Add("Tres pruebas, el mismo peso", "El puesto depende del promedio de los tres porcentajes de aciertos. Si falta alguna prueba, la configuración queda pendiente.");
                foreach (var task in board.Tasks)
                {
                    var content = new DockPanel();
                    content.Children.Add(Ui.Icon(TaskIcon(task), "TextMuted", 15, new Thickness(0, 0, 8, 0)));
                    var arrow = Ui.Icon("IconChevronRightGeo", "TextMuted", 13, new Thickness(8, 0, 0, 0));
                    DockPanel.SetDock(arrow, Dock.Right);
                    content.Children.Add(arrow);
                    var cases = board.Ranked.FirstOrDefault()?.Runs.First(r => r.Task.Equals(task, StringComparison.OrdinalIgnoreCase)).Evaluation?.Total;
                    var caption = cases is > 0 ? CountLabel(cases.Value, "caso")
                        : catalog.TryGetValue(task, out var template) ? GuideTask.Describe(template).Verification.Replace("pruebas", "casos") : "";
                    var count = Text(caption, 12, "TextMuted");
                    DockPanel.SetDock(count, Dock.Right);
                    content.Children.Add(count);
                    content.Children.Add(Text(TaskName(task), 13, "AccentPrimary"));
                    var button = Link(content, () => Open(task));
                    button.Tag = task;
                    button.Padding = new Thickness(0, 7, 0, 7);
                    AutomationProperties.SetName(button, $"Ver ranking de {TaskName(task)}");
                    panel.Children.Add(button);
                }
            }
            else if (Quality)
                Add("Calidad", "Se usa la calidad que informa el evaluador sobre 100. Los casos inválidos aportan cero.");
            else
                Add("Aciertos", "Se muestra cuántos casos se aprobaron en la última corrida válida de esta prueba.");
            Add("Configuración y puesto", "Se separan modelo, esfuerzo, skills, proveedor, cuenta, plan y grupo de cuota. Solo se comparan versiones equivalentes. Si hay empate, comparten puesto.");
            Add("Consumo", (General ? "Cuotas, equivalente API y tiempo son promedios de las mismas tres corridas. " : "")
                + "Una raya indica que falta una medición. La cuota se compara dentro de la misma cuenta, plan y grupo. El equivalente API estima el precio de los tokens en dólares.");
            Add("Historial", "Seleccioná un modelo para ver qué corridas justifican su puesto. Las anteriores, las importadas, las tandas sin terminar y tus proyectos se conservan sin sumar puntos.");
            return panel;
        }, 650);

    internal void ShowCompleted(BenchmarkRun[] runs)
    {
        if (runs.Length == 0) { ClearCompletion(); return; }
        completed = runs;
        var prior = History.Rank(scope, excluding: runs).Ranked.ToDictionary(r => r.Id, r => r.Rank);
        var updates = board.Ranked.Where(r => r.Runs.Any(w => runs.Any(c => c.SameEntry(w))))
            .Select(r => (Row: r, Old: prior.GetValueOrDefault(r.Id))).ToArray();
        var movement = updates.Where(x => x.Old != x.Row.Rank)
            .OrderBy(x => x.Old > x.Row.Rank ? 0 : x.Old == 0 ? 1 : 2).FirstOrDefault();
        view.CompletionText.Text = movement.Row is not { } row
            ? updates.Length == 0 ? "Resultados guardados en el historial" : "Ranking actualizado · Mismos puestos"
            : RankingTable.Name(row) + (movement.Old > 0
                ? $" pasó del puesto {movement.Old} al {row.Rank}" : $" entró al puesto {row.Rank}");
        view.ViewBatchButton.Content = runs.Length == 1 ? "Ver la corrida" : $"Ver las {runs.Length} corridas";
        view.Completion.Visibility = Visibility.Visible;
        view.ContentScroll.ScrollToTop();
    }

    internal void ClearCompletion()
    {
        completed = [];
        view.Completion.Visibility = Visibility.Collapsed;
    }

    private void Dismiss(object sender, RoutedEventArgs e) => ClearCompletion();
    private void ViewBatch(object sender, RoutedEventArgs e) => BatchRequested?.Invoke(completed);
}

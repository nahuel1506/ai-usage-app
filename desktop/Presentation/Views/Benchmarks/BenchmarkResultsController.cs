using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.RankingTable;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class BenchmarkResultsController
{
    private sealed record Choice(string Id, string Name);
    private readonly PaginatorState rankPages = new(5), historyPages = new(4);
    private Dictionary<string, TaskTemplate> catalog = new(StringComparer.OrdinalIgnoreCase);
    private GeneralRanking board = new([], [], []);
    private Dictionary<string, string> descriptions = [];
    private HashSet<BenchmarkRun> ranked = [], pending = [];
    private BenchmarkRun[] completed = [];
    private LibraryHistory.Item[] entries = [];
    private Row? selected;
    private string scope = "";
    private bool compact, updatingPicker;
    private bool General => scope.Length == 0;
    private bool Projects => scope == LibraryHistory.Projects;
    internal string? SelectedTask => General || Projects ? null : scope;
    private bool Quality => BenchmarkRun.IsOptimizationTask(scope);
    private bool FiveHours => board.Ranked.Any(r => r.Runs.Any(run => run.Attempt.Short.Status != "unavailable"));

    internal LibraryHistory History { get; } = new();
    internal event Action<string>? TaskRequested;
    internal event Action? CoreRequested;
    internal event Action<string>? EntrySelected;
    internal event Action<BenchmarkRun, string[]>? ConfigurationRequested;
    internal event Action<BenchmarkRun[]>? BatchRequested;

    private readonly BenchmarkLibraryView view;

    internal BenchmarkResultsController(BenchmarkLibraryView view)
    {
        this.view = view;
        view.DismissButton.Click += Dismiss;
        view.ViewBatchButton.Click += ViewBatch;
        view.Comparison.PointSelected += row => Filter(row);
        view.Comparison.ScopeChanged += () =>
        {
            rankPages.Reset();
            if (selected is { Rank: > 0 } && !view.Comparison.Rows.Contains(selected)) Filter(null);
            else RenderRanking();
        };
        view.Comparison.HistoryRequested += row => Filter(row, scrollToHistory: true);
        view.Comparison.CompareRequested += ShowComparison;
        view.EvolutionButton.Click += ShowEvolution;
        view.MethodButton.Click += Explain;
        view.ScopePicker.SelectionChanged += ChangeScope;
        view.TaskButton.Click += ChooseTask;
        view.ReuseButton.Click += Reuse;
        view.ClearFilterButton.Click += ClearFilter;
        History.Changed += UpdateHistory;
        Open();
    }

    private static Visibility Visible(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    internal void SetTasks(TaskTemplate[] tasks)
    {
        catalog = tasks.Where(t => !t.IsCustom).DistinctBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        UpdateHistory(true, false);
    }

    private void UpdateHistory(bool entriesChanged, bool rankingChanged, bool pricesChanged = false)
    {
        if (!entriesChanged && !rankingChanged && !pricesChanged) return;
        if (entriesChanged) RefreshChoices();
        if (rankingChanged || pricesChanged)
        {
            if (completed.Any(r => !History.Eligible(History.Resolve(r)))) ClearCompletion();
            if (rankingChanged) CloseDialog();
            board = History.Rank(scope);
            if (pricesChanged && dialog != null && dialogLayer?.CurrentContent == dialog)
                refreshDialogPrices?.Invoke();
            var all = board.Ranked.Concat(board.Pending).ToArray();
            descriptions = Descriptions(all);
            ranked = new(board.Ranked.SelectMany(r => r.Runs), ReferenceEqualityComparer.Instance);
            pending = new(board.Pending.SelectMany(r => r.Runs), ReferenceEqualityComparer.Instance);
            if (selected != null)
            {
                selected = all.FirstOrDefault(r => r.Id == selected.Id);
                if (selected == null) historyPages.Reset();
            }
            if (!Projects)
            {
                view.Comparison.Show(board.Ranked, descriptions, selected, Quality, FiveHours);
                if (selected is { Rank: > 0 } && !view.Comparison.Rows.Contains(selected))
                {
                    selected = null;
                    historyPages.Reset();
                }
            }
        }
        entries = History.For(scope, selected);
        Render();
    }

    private string TaskName(string id) => catalog.TryGetValue(id, out var task)
        ? task.QueueLabel ?? task.Label : VersusEngine.ShortTaskName(id);
    private string TaskIcon(string id) => GuideTask.Icon(catalog.GetValueOrDefault(id)?.Category);

    private void RefreshChoices()
    {
        var options = new List<Choice> { new("", "General · 3 pruebas"), new(LibraryHistory.Projects, "Mis proyectos") };
        var ids = GeneralRanking.CoreTasks.Concat(catalog.Keys).Concat(History.Tasks).Append(scope)
            .Where(id => !string.IsNullOrEmpty(id) && id != LibraryHistory.Projects)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        options.AddRange(ids.Select(id => new Choice(id, TaskName(id))));
        updatingPicker = true;
        view.ScopePicker.ItemsSource = options;
        view.ScopePicker.SelectedItem = options.First(x => x.Id.Equals(scope, StringComparison.OrdinalIgnoreCase));
        view.ScopePicker.Width = General || Projects ? 184 : 254;
        updatingPicker = false;
    }

    internal void Open(string? taskId = null)
    {
        CloseDialog();
        view.ReturnToCatalog();
        ClearCompletion();
        scope = taskId ?? "";
        selected = null;
        rankPages.Reset();
        historyPages.Reset();
        view.Notice.Visibility = Visibility.Collapsed;
        view.ContentScroll.ScrollToTop();
        UpdateHistory(true, true);
    }

    internal void OpenProjects() => Open(LibraryHistory.Projects);

    private void ChangeScope(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingPicker && view.ScopePicker.SelectedItem is Choice item && item.Id != scope) Open(item.Id);
    }

    private void Render()
    {
        view.Title.Text = Projects ? "Resultados" : "Ranking";
        view.MethodButton.Visibility = view.Summary.Visibility = Visible(!Projects);
        view.ProjectButton.Visibility = Visible(Projects);
        view.EvolutionButton.Visibility = view.EffortsButton.Visibility = view.SkillTrialButton.Visibility = Visible(!Projects);
        view.Comparison.Visibility = Visible(!Projects);
        var count = board.Ranked.FirstOrDefault()?.Runs[0].Evaluation?.Total;
        view.Summary.Text = General ? "SQL, B+Tree y Reservas · Promedios por prueba"
            : "Última corrida válida por configuración" + (count is > 0 ? $" · {CountLabel(count.Value, "caso")}" : "");
        view.Empty.Visibility = Visible(!Projects && board.Ranked.Length == 0 && board.Pending.Length == 0);
        view.TaskButton.Visibility = Visible(General || catalog.ContainsKey(scope));
        view.EmptyMessage.Text = General ? "Completá las tres pruebas con la misma configuración para entrar al ranking."
            : catalog.ContainsKey(scope) ? "Todavía no hay resultados comparables para esta prueba."
            : "Esta prueba ya no está disponible. Sus corridas se conservan en el historial.";
        RenderRanking();
        RenderHistory();
    }

    private void RenderRanking()
    {
        view.RankingRows.Children.Clear();
        view.RankingRows.RowDefinitions.Clear();
        view.PendingRows.Children.Clear();
        var rankedRows = Projects ? board.Ranked : view.Comparison.Rows;
        var rows = Page(view.RankingPages, rankPages, rankedRows, "resultados", RenderRanking);
        if (rows.Length > 0)
        {
            bool compare = board.Ranked.Length > 1;
            var table = new RankingTable(compact, !General, Quality, FiveHours);
            view.RankingRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            view.RankingRows.Children.Add(table.Header());
            foreach (var row in rows)
            {
                var index = view.RankingRows.RowDefinitions.Count;
                view.RankingRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var entry = table.Entry(row, descriptions[row.Id], selected == row, () => Filter(selected == row ? null : row));
                if (view.Comparison.FocusedRow == row)
                {
                    entry.SetResourceReference(Control.BackgroundProperty, "BgSelected");
                    entry.SetResourceReference(Control.BorderBrushProperty, "AccentPrimary");
                    entry.BorderThickness = new Thickness(2, 0, 0, 0);
                }
                Grid.SetRow(entry, index);
                view.RankingRows.Children.Add(entry);
                if (!compare) continue;
                var action = RankingTable.CompareAction(row, ShowComparison);
                Grid.SetRow(action, index);
                Grid.SetColumn(action, 1);
                view.RankingRows.Children.Add(action);
            }
        }
        if (board.Pending.Length > 0)
        {
            var current = selected is { Rank: 0 } ? selected : board.Pending[0];
            view.PendingRows.Children.Add(PendingEntry(current, compact, false));
        }
    }

    private void Filter(Row? row, bool scrollToHistory = false)
    {
        CloseDialog();
        selected = row;
        if (row is { Rank: > 0 })
        {
            view.Comparison.Select(row);
            rankPages.Page = Array.IndexOf(view.Comparison.Rows, row) / rankPages.PageSize;
        }
        historyPages.Reset();
        entries = History.For(scope, selected);
        RenderRanking();
        RenderHistory();
        if (scrollToHistory && view.ContentScroll.ScrollableHeight > 0 && view.HistoryList.Children.Count > 0)
            ((FrameworkElement)view.HistoryList.Children[0]).BringIntoView();
    }

    private void RenderHistory()
    {
        view.HistoryList.Children.Clear();
        view.HistoryTitle.Text = Projects ? "Historial de proyectos" : "Historial";
        view.HistoryModel.Model = selected?.Runs[0].Attempt.Model;
        view.HistoryModel.Effort = selected?.Runs[0].Attempt.Effort;
        view.HistorySkills.Text = selected == null ? "" : Description(selected);
        view.HistorySkills.Visibility = view.HistoryModel.Visibility = view.ClearFilterButton.Visibility = Visible(selected != null);
        view.ReuseButton.Visibility = Visible(selected != null && (General || catalog.ContainsKey(scope)));
        var items = Page(view.HistoryPages, historyPages, entries, "historial", RenderHistory);
        view.HistoryNote.Text = items.Length == 0 ? "Todavía no hay corridas en esta vista."
            : Projects ? "Las pruebas con tus propios archivos se evalúan por separado."
            : selected is not { Rank: > 0 } ? ""
            : historyPages.Page > 0 ? "Corridas anteriores y otras pruebas"
            : General ? "Las 3 corridas que definen el puesto aparecen primero." : "La corrida que define el puesto aparece primero.";
        view.HistoryNote.Visibility = Visible(view.HistoryNote.Text.Length > 0);
        foreach (var item in items)
        {
            if (item.Project is { } project)
                view.HistoryList.Children.Add(TaskResults.Project(project, Projects, compact, () => EntrySelected?.Invoke(project.Id)));
            else if (item.Run is { } run)
            {
                view.HistoryList.Children.Add(TaskResults.Attempt(run, TaskName(run.Task), TaskIcon(run.Task), StatusFor(run),
                    General, selected != null, compact, () => History.OpenRun(run)));
            }
        }
    }

    internal string StatusFor(BenchmarkRun entry)
    {
        var run = History.Resolve(entry);
        if (ranked.Contains(run)) return "En el ranking";
        if (pending.Contains(run)) return "Faltan pruebas";
        return History.UnfinishedReason(run) ?? TaskResults.Reason(run, History.Eligible(run),
            board.Tasks.Contains(run.Task, StringComparer.OrdinalIgnoreCase));
    }

    private string Description(Row row) => descriptions[row.Id] is { Length: > 0 } details ? details : "Sin skills";

    private void ClearFilter(object sender, RoutedEventArgs e) => Filter(null);
    private void Reuse(object sender, RoutedEventArgs e)
    {
        if (selected != null) ConfigurationRequested?.Invoke(selected.Runs[0], [.. board.Tasks]);
    }

    private void ChooseTask(object sender, RoutedEventArgs e)
    {
        if (General) CoreRequested?.Invoke();
        else TaskRequested?.Invoke(scope);
    }

    internal void Fit(bool narrow)
    {
        if (narrow == compact) return;
        compact = narrow;
        RenderRanking();
        RenderHistory();
    }
}

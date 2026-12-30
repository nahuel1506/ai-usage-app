using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using static QuotaLab.Core.Formatting.Formatters;
using Row = QuotaLab.Modules.Benchmarks.Domain.GeneralRanking.Row;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class ModelComparisonController
{
    private sealed record Scope(string Id, string Name, Row[] Rows);
    private sealed record Option(Row Row, string Detail)
    {
        public string Id => Row.Id;
        public string Model => RankingTable.ModelName(Row.Runs[0].Attempt);
        public string Effort => Row.Runs[0].Attempt.Effort;
        public string Name => ModelLabel(Model, Effort) + " " + Detail;
        public Visibility DetailVisibility => Detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private readonly ModelComparisonView view;
    private readonly Func<string, string> taskName;
    private bool updating;
    private Option[] options = [];

    internal ModelComparisonController(ModelComparisonView view, Func<string, string> taskName)
    {
        this.view = view;
        this.taskName = taskName;
        view.TaskPicker.SelectionChanged += (_, _) =>
        {
            if (!updating) SetModels(view.Reference.SelectedValue as string, view.Alternative.SelectedValue as string);
        };
        view.Reference.SelectionChanged += ChangeModel;
        view.Alternative.SelectionChanged += ChangeModel;
        view.Swap.Click += (_, _) => Select((Option)view.Alternative.SelectedItem, (Option)view.Reference.SelectedItem);
    }

    internal void Refresh(GeneralRanking general, Row[] samples) =>
        Open(general, samples, (string)view.TaskPicker.SelectedValue, (string)view.Reference.SelectedValue,
            (string)view.Alternative.SelectedValue);

    internal void Open(GeneralRanking general, Row[] samples, string scope, string reference, string? alternative = null)
    {
        var tasks = samples.GroupBy(row => row.Runs[0].Task, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => new Scope(g.Key, taskName(g.Key), g.OrderByDescending(r => r.ScorePct).ToArray()))
            .OrderBy(t => t.Name).ToList();
        if (general.Ranked.Length > 1) tasks.Insert(0, new("", "General · 3 pruebas", general.Ranked));
        updating = true;
        view.TaskPicker.ItemsSource = tasks;
        view.TaskPicker.SelectedItem = tasks.First(t => scope.Equals(t.Id, StringComparison.OrdinalIgnoreCase));
        view.TaskPicker.Visibility = tasks.Count == 1 ? Visibility.Collapsed : Visibility.Visible;
        view.SingleTask.Text = tasks.Count == 1 ? tasks[0].Name : "";
        view.SingleTask.Visibility = tasks.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        updating = false;
        SetModels(reference, alternative);
    }

    private void SetModels(string? reference, string? alternative)
    {
        var scope = (Scope)view.TaskPicker.SelectedItem;
        var descriptions = RankingTable.Descriptions(scope.Rows);
        options = scope.Rows.Select(row => new Option(row, descriptions[row.Id])).ToArray();
        var a = options.FirstOrDefault(o => o.Id == reference) ?? options[0];
        var b = options.Where(o => o != a).OrderByDescending(o => o.Id == alternative)
            .ThenByDescending(o => o.Row.QuotaScope == a.Row.QuotaScope)
            .ThenByDescending(o => o.Model == a.Model)
            .ThenByDescending(o => o.Row.Runs[0].Attempt.SkillsHash == a.Row.Runs[0].Attempt.SkillsHash).First();
        Select(a, b);
    }

    private void ChangeModel(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && view.Reference.SelectedItem is Option a && view.Alternative.SelectedItem is Option b)
            Select(a, b);
    }

    private void Select(Option a, Option b)
    {
        updating = true;
        view.Reference.ItemsSource = options.Where(o => o.Id != b.Id).ToArray();
        view.Alternative.ItemsSource = options.Where(o => o.Id != a.Id).ToArray();
        view.Reference.SelectedItem = a;
        view.Alternative.SelectedItem = b;
        updating = false;

        var scope = (Scope)view.TaskPicker.SelectedItem;
        string Label(Option item) => a.Model != b.Model ? ModelLabel(item.Model)
            : EffortLabel(a.Effort) != EffortLabel(b.Effort) ? EffortLabel(item.Effort)
            : a.Row.Runs[0].Attempt.HasSkills != b.Row.Runs[0].Attempt.HasSkills
                ? item.Row.Runs[0].Attempt.HasSkills ? "Con skills" : "Sin skills"
            : item == a ? "Referencia" : "Alternativa";
        view.Metrics.Show(a.Row, b.Row, Label(a), Label(b), scope.Id == "" ? taskName : null);
    }
}

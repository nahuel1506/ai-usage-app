using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class BenchmarkDecisionsController
{
    internal sealed record Result(string Model, string Skills, int Count, string Score,
        string Short, string Week, string Efficiency, string Budget, string Note, string BudgetNote);
    private sealed record Change(string Name, string Outcome);
    private sealed record Context(DecisionScope Scope, string Mode, string Cli);

    private DecisionSection[] sections = [];
    private DecisionSection? section;
    private DecisionComparison comparison = new([], [], []);
    private Func<DecisionScope, QuotaSample?> sampleFor = _ => null;
    private Func<DecisionScope, QuotaAvailability> limitsFor = _ => default;
    private Func<DateTimeOffset> clock = () => DateTimeOffset.UtcNow;
    private readonly DispatcherTimer expiry = new();
    private bool binding;
    private bool preferWeek;
    private bool weekly;
    private QuotaAvailability limits;

    private readonly BenchmarkDecisionsView view;

    internal BenchmarkDecisionsController(BenchmarkDecisionsView controls)
    {
        view = controls;
        view.ContextPicker.SelectionChanged += PickContext;
        view.CategoryPicker.SelectionChanged += PickCategory;
        view.TaskPicker.SelectionChanged += PickTask;
        expiry.Tick += (_, _) => RefreshBalance();
        view.IsVisibleChanged += (_, _) => { if (view.IsVisible) RefreshBalance(); else expiry.Stop(); };
    }

    private static Context EnvironmentOf(DecisionSection s) => new(s.Scope, s.Mode, s.Cli);

    private static string ContextLabel(Context context)
    {
        var provider = context.Scope.Provider == ProviderKind.Antigravity
            ? $"Antigravity · {Ui.PoolLabel(context.Scope.Pool)}" : context.Scope.Provider.DisplayName();
        return string.Join(" · ", new[] { provider, context.Scope.Plan, context.Mode, context.Cli }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    internal void SetResults(DecisionSection[] results, bool preferWeekly,
        Func<DecisionScope, QuotaAvailability> availability, Func<DecisionScope, QuotaSample?> latest,
        Func<DateTimeOffset>? now = null)
    {
        sections = results;
        preferWeek = preferWeekly;
        limitsFor = availability;
        sampleFor = latest;
        clock = now ?? (() => DateTimeOffset.UtcNow);
        Choose(view.ContextPicker, sections.Select(EnvironmentOf).Distinct(), ContextLabel);
        BindCategories();
    }

    private static T? Selected<T>(ListBox picker) where T : class =>
        (picker.SelectedItem as ListBoxItem)?.Tag as T;

    private void Choose<T>(ListBox picker, IEnumerable<T> choices, Func<T, string> label) where T : class
    {
        binding = true;
        try
        {
            var previous = Selected<T>(picker);
            picker.Items.Clear();
            foreach (var choice in choices)
            {
                var item = new ListBoxItem { Content = label(choice), Tag = choice };
                picker.Items.Add(item);
                if (Equals(previous, choice)) picker.SelectedItem = item;
            }
            if (picker.SelectedIndex < 0 && picker.Items.Count > 0) picker.SelectedIndex = 0;
            picker.Visibility = picker.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { binding = false; }
    }

    private void PickContext(object sender, SelectionChangedEventArgs args) { if (!binding) BindCategories(); }
    private void PickCategory(object sender, SelectionChangedEventArgs args) { if (!binding) BindTasks(); }
    private void PickTask(object sender, SelectionChangedEventArgs args) { if (!binding) Compare(); }

    private void BindCategories()
    {
        var context = Selected<Context>(view.ContextPicker);
        Choose(view.CategoryPicker, sections.Where(s => EnvironmentOf(s) == context).Select(s => s.Category), c => c);
        BindTasks();
    }

    private void BindTasks()
    {
        var context = Selected<Context>(view.ContextPicker);
        var category = Selected<string>(view.CategoryPicker);
        section = sections.FirstOrDefault(s => EnvironmentOf(s) == context && s.Category == category);
        var tasks = section?.Tasks.Keys.ToList() ?? [];
        if (tasks.Count > 1) tasks.Insert(0, "");
        Choose(view.TaskPicker, tasks, id => id.Length == 0 ? "En común" : TaskName(id));
        Compare();
    }

    private static string TaskName(string task) => BenchmarkCatalog.Tasks.FirstOrDefault(t => t.Id == task)?.QueueLabel
        ?? VersusEngine.ShortTaskName(task);

    private void Compare()
    {
        var task = Selected<string>(view.TaskPicker);
        comparison = section?.Compare(string.IsNullOrEmpty(task) ? null : task) ?? new([], [], []);
        var populated = comparison.Rows.Length > 0;
        view.Table.Visibility = view.BalanceNote.Visibility = populated ? Visibility.Visible : Visibility.Collapsed;
        view.ChangeTitle.Visibility = comparison.Changes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        view.Summary.ToolTip = populated ? string.Join("\n", comparison.TaskIds.Select(TaskName)) : null;
        if (section is null)
        {
            view.Summary.Text = "Todavía no hay corridas comparables";
            view.Explanation.Text = "Ejecutá una tarea evaluada con tu cuenta y plan actuales. Se incluyen pruebas nativas y de Terminal-Bench con versión y entorno identificados.";
        }
        else
        {
            limits = limitsFor(section.Scope);
            weekly = limits.WeeklyOnly || preferWeek && limits.HasWeekly;
            view.ShortColumn.Visibility = limits.HasFiveHours ? Visibility.Visible : Visibility.Collapsed;
            view.WeekColumn.Visibility = limits.HasWeekly ? Visibility.Visible : Visibility.Collapsed;
            view.EfficiencyColumn.Header = weekly ? "Puntaje / 1 % semanal" : "Puntaje / 1 % de 5 h";
            var title = comparison.Tasks == 1 ? TaskName(comparison.TaskIds[0])
                : $"{comparison.Tasks} tareas en común";
            view.Summary.Text = string.Join(" · ", new[] {
                view.ContextPicker.Items.Count == 1 ? ContextLabel(EnvironmentOf(section)) : null,
                view.CategoryPicker.Items.Count == 1 ? section.Category : null, title
            }.Where(t => t != null));
            view.Explanation.Text = !populated
                ? "Ninguna tarea coincide en todas las configuraciones. Elegí una tarea o acotá los modelos."
                : "El puntaje indica qué porcentaje de pruebas pasó. Cada tarea pesa lo mismo. " +
                    (comparison.Rows.Length == 1 ? "Falta otra configuración para comparar."
                    : comparison.Rows.Any(r => (weekly ? r.Week : r.Short).LeastPerTask < 3)
                        ? "Muestra inicial. Hay configuraciones con menos de tres mediciones por tarea." : "");
        }
        view.Differences.ItemsSource = comparison.Changes.Select(Describe).ToArray();
        RefreshBalance();
    }

    private static string Effort(DecisionRow row) =>
        row.Config.Effort == "unspecified" ? "Por defecto" : EffortLabel(row.Config.Effort);

    private string Skills(DecisionRow row)
    {
        if (row.Config.Bundle is null) return "Sin skills";
        var matching = comparison.Rows.Where(r => r.Config.Bundle != null && r.Skills == row.Skills)
            .Select(r => r.Config.Bundle).Distinct().Order(StringComparer.Ordinal).ToArray();
        return matching.Length < 2 ? row.Skills
            : $"Grupo {Array.IndexOf(matching, row.Config.Bundle) + 1} · {row.Skills}";
    }

    private Change Describe(DecisionChange change)
    {
        var a = change.From;
        var b = change.To;
        var name = change.Skills
            ? $"{a.Config.Model} · {Effort(a)} · Sin skills → {Skills(b)}"
            : $"{a.Config.Model} · {Skills(a)} · {Effort(a)} → {Effort(b)}";
        var outcome = new List<string> { $"Puntaje {Percent(a.Score)} → {Percent(b.Score)}" };
        void Add(string label, DecisionMeter from, DecisionMeter to) =>
            outcome.Add(from.Typical.HasValue && to.Typical.HasValue
                ? $"{label} {Percent(from.Typical)} → {Percent(to.Typical)}" : $"{label} sin par medido");
        if (limits.HasFiveHours) Add("5 h", a.Short, b.Short);
        if (limits.HasWeekly) Add("Semanal", a.Week, b.Week);
        return new(name, string.Join("     ·     ", outcome));
    }

    internal void RefreshBalance()
    {
        expiry.Stop();
        if (section == null || comparison.Rows.Length == 0)
        {
            view.DecisionGrid.ItemsSource = null;
            view.BalanceNote.Text = "";
            return;
        }
        var scope = section.Scope;
        var sample = sampleFor(scope);
        var now = clock();
        var results = comparison.Rows.OrderByDescending(r => (weekly ? r.Week : r.Short).PerPercent)
            .ThenByDescending(r => r.Score).Select(r => MakeResult(r, scope, sample, now)).ToArray();
        view.DecisionGrid.ItemsSource = results;
        var timing = sample == null || (now - sample.At).Duration() > TimeSpan.FromMinutes(1)
            ? "Consultá el uso para actualizar el saldo." : $"Saldo a las {ClockTime(sample.At)}.";
        view.BalanceNote.Text = $"{timing} Se estiman intentos con al menos tres lecturas completas por tarea. " +
            (limits.Both ? "Se toma el límite que se agota primero. " : "") + "Sin datos suficientes se muestra un guion.";
        if (sample is null || !view.IsVisible) return;
        // One invalidation for the earliest reset or reading expiry. Never polls the provider.
        var until = sample.At.AddMinutes(1);
        foreach (var m in new[] { 300, 10080 })
            if (sample.Window(m, scope.Pool).Date("resetsAt") is { } reset && reset > now && reset < until) until = reset;
        if (until <= now) return;
        expiry.Interval = until - now + TimeSpan.FromMilliseconds(50);
        expiry.Start();
    }

    private Result MakeResult(DecisionRow row, DecisionScope scope, QuotaSample? sample, DateTimeOffset now)
    {
        var capacity = BenchmarkDecisions.Capacity(row, scope, sample, now);
        var primary = weekly ? row.Week : row.Short;
        var readings = new List<string>();
        var budget = new List<string>();
        void Add(string label, DecisionMeter meter, long? count)
        {
            readings.Add($"{label} · {meter.Readings} de {row.Count} corridas con lectura completa");
            budget.Add($"{label} · {count?.ToString("N0", Locale) ?? "sin estimación"}");
        }
        if (limits.HasFiveHours) Add("5 h", row.Short, capacity.FiveHours);
        if (limits.HasWeekly) Add("Semanal", row.Week, capacity.Week);
        readings.Add("Baja típica por tarea (mediana). El rendimiento usa el puntaje y la cuota de las mismas corridas medidas.");
        budget.Add("Tareas similares que entrarían antes del próximo reinicio, si el consumo típico se mantiene.");
        return new($"{row.Config.Model} · {Effort(row)}", Skills(row), row.Count, Percent(row.Score),
            Percent(row.Short.Typical), Percent(row.Week.Typical), Percent(primary.PerPercent),
            capacity.Remaining is { } n ? $"≈ {n.ToString("N0", Locale)}" : "—",
            string.Join("\n", readings), string.Join("\n", budget));
    }
}

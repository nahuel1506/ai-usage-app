using System.IO;
using System.Windows;
using Microsoft.Win32;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using static QuotaLab.Core.Formatting.Formatters;
using static QuotaLab.Presentation.Views.Benchmarks.CommunityReport;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class CommunityController
{
    private const string LocalNotice = "Los aportes se intercambian por archivo y quedan en este equipo. Su origen no está verificado.";
    private const string Filter = "Aporte de QuotaLab (*.json)|*.json";
    private readonly CommunityView view;
    private readonly CommunityStore store;
    private readonly Func<IReadOnlyDictionary<ProviderKind, string?>> accounts;
    private CommunityReport? report;
    internal CommunityReview Review { get; }
    private bool busy, reload, binding;

    internal CommunityController(CommunityView view, CommunityStore store,
        Func<IReadOnlyDictionary<ProviderKind, string?>> accounts, Action openTests)
    {
        this.view = view;
        this.store = store;
        this.accounts = accounts;
        Review = new(view);
        view.Notice.Text = LocalNotice;
        view.GoToTests.Click += (_, _) => openTests();
        view.IsVisibleChanged += (_, _) => { if (view.IsVisible) Refresh(); else Review.Close(); };
        view.Tasks.SelectionChanged += (_, _) => { if (!binding) PickTask(null); };
        view.Conditions.SelectionChanged += (_, _) => { if (!binding) ShowScores(); };
        view.IncludeMine.Click += (_, _) => Refresh();
        view.Refresh.Click += (_, _) => Refresh();
        view.LoadFile.Click += (_, _) => OpenFile();
        view.Share.Click += (_, _) => { if (report is not null) Review.Export(report); };
        view.Manage.Click += (_, _) => { if (report is not null) Review.Manage(report.Received); };
        view.Apply.Click += (_, _) => Confirm();
        view.Dismiss.Click += (_, _) => Review.Close();
    }

    internal void Refresh()
    {
        if (!view.IsVisible) return;
        if (busy) { reload = true; return; }
        _ = Run(async () => await Load());
    }

    private async Task Load(string? message = null)
    {
        Review.Close();
        var scope = accounts();
        var include = view.IncludeMine.IsChecked == true;
        var snapshot = await Task.Run(() =>
        {
            var (source, received) = store.Snapshot();
            var mine = CommunityProjection.Prepare(BenchmarkStore.ReadResultScopes().Local, source, scope);
            return CommunityReport.Create(source, mine, received, include);
        });
        if (!reload) Show(snapshot, message);
    }

    internal void Show(CommunityReport data, string? message = null)
    {
        report = data;
        view.Notice.Text = message ?? LocalNotice;
        view.Share.IsEnabled = data.Mine.Entries.Length > 0;
        view.Share.ToolTip = view.Share.IsEnabled ? "Revisá las corridas locales antes de guardar el archivo."
            : "Primero completá una prueba compatible en este equipo.";
        view.Manage.Visibility = When(data.Received.Length > 0);
        view.Totals.Text = $"{People(data.Sources)} · {Runs(data.Count)} · {CountLabel(data.Tasks.Length, "tarea", "tareas")}";
        view.Overview.Visibility = When(data.Mine.Entries.Length > 0 || data.Received.Length > 0);
        view.IncludeMine.Visibility = When(data.Mine.Entries.Length > 0);
        view.Omissions.Text = data.Mine.Excluded.Count == 0 ? "" :
            "Fuera del aporte local · " + string.Join("   ·   ", data.Mine.Excluded.Select(p => $"{p.Value} — {p.Key}"));
        view.Empty.Visibility = When(data.Count == 0);
        view.Ranking.Visibility = When(data.Count > 0);
        var hidden = data.Mine.Entries.Length > 0 && view.IncludeMine.IsChecked != true;
        view.EmptyTitle.Text = hidden ? "Todavía no recibiste aportes" : "Todavía no hay pruebas comparables";
        view.EmptyHint.Text = hidden ? "Importá un aporte o marcá «Incluir mis pruebas» para ver tus resultados." :
            "Ejecutá una tarea del catálogo con evaluación automática o importá un aporte de otra instalación. Las pruebas anteriores sin protocolo siguen en Resultados.";
        view.GoToTests.Visibility = When(!hidden);
        var previous = (view.Conditions.SelectedItem as Conditions)?.Context;
        binding = true;
        view.Tasks.Visibility = When(data.Tasks.Length > 1);
        view.OnlyTask.Visibility = When(data.Tasks.Length == 1);
        view.OnlyTask.Text = data.Tasks.FirstOrDefault()?.Label ?? "";
        view.Tasks.ItemsSource = data.Tasks;
        view.Tasks.SelectedItem = data.Tasks.FirstOrDefault(t => t.Id == previous?.Task) ?? data.Tasks.FirstOrDefault();
        binding = false;
        PickTask(previous);
    }

    private void PickTask(CommunityContext? previous)
    {
        var groups = (view.Tasks.SelectedItem as TaskChoice)?.Groups ?? [];
        binding = true;
        view.Conditions.Style = (Style)view.FindResource(groups.Length <= 4 ? "InlineFilters" : "Picker");
        view.Conditions.ItemsSource = groups;
        view.Conditions.SelectedItem = groups.FirstOrDefault(g => g.Context == previous) ?? groups.FirstOrDefault();
        view.Conditions.Visibility = view.ConditionsLabel.Visibility = When(groups.Length > 1);
        view.ConditionsLabel.Text = $"{groups.Length} grupos con condiciones distintas. Elegí uno para comparar.";
        view.ContextLine.Visibility = When(groups.Length > 0);
        binding = false;
        ShowScores();
    }

    private void ShowScores()
    {
        if (view.Conditions.SelectedItem is not Conditions group) { view.Scores.ItemsSource = null; return; }
        var c = group.Context;
        view.ContextLine.Text = group.Label;
        view.ContextLine.ToolTip = view.Conditions.ToolTip = $"Tarea {c.Task}\nVersión {c.Version}\nEvaluación {c.Protocol}\nSkills {c.Skills ?? "—"}";
        var sources = group.Entries.Select(e => e.Source).Distinct().Count();
        view.Evidence.Text = $"{People(sources)} · {Runs(group.Entries.Length)} · {CountLabel(c.Total, "criterio", "criterios")} por prueba"
            + (sources == 1 ? " · Resultado preliminar" : "");
        view.ShortQuota.Visibility = When(group.ShowShort);
        view.WeekQuota.Visibility = When(group.ShowWeek);
        view.Scores.ItemsSource = group.Lines;
        view.ReadingNote.Text = group.Readings;
        view.Method.Text = "El puntaje promedia el porcentaje de criterios cumplidos. Cada instalación pesa lo mismo. "
            + (group.ShowShort || group.ShowWeek
                ? "Tiempo y cuota usan la mediana de cada instalación. Solo se cuentan bajas aisladas. Un guion indica que falta una lectura válida."
                : "El tiempo usa la mediana de cada instalación.");
    }

    private void OpenFile()
    {
        var dialog = new OpenFileDialog { Filter = Filter, Title = "Importar aporte de QuotaLab" };
        if (dialog.ShowDialog(Window.GetWindow(view)) != true) return;
        var path = dialog.FileName;
        _ = Run(async () => Review.Import(await Task.Run(() => store.Preview(path))), preserve: true);
    }

    private void Confirm()
    {
        if (busy) return;
        if (Review.Pending is { } incoming)
        {
            _ = Run(async () =>
            {
                var result = await Task.Run(() => store.Import(incoming));
                await Load($"Se incorporaron {Runs(result.Entries.Length)}. Se omitieron {result.Duplicates} repetidas.");
            });
        }
        else if (Review.Removing is { } source)
        {
            if (!Review.ConfirmRemoval()) return;
            _ = Run(async () =>
            {
                var removed = await Task.Run(() => store.Remove(source));
                await Load($"Se quitaron {Runs(removed)} de la comparación. Tu historial personal sigue intacto.");
            });
        }
        else if (Review.Outgoing is { Length: > 0 } outgoing)
        {
            var dialog = new SaveFileDialog { Filter = Filter, Title = "Guardar mi aporte",
                FileName = $"quotalab-aporte-{outgoing[0].Source[..8]}.json", DefaultExt = ".json" };
            if (dialog.ShowDialog(Window.GetWindow(view)) != true) return;
            var path = dialog.FileName;
            _ = Run(async () =>
            {
                await Task.Run(() => store.Export(path, outgoing));
                Review.Close();
                view.Notice.Text = $"Guardaste {Runs(outgoing.Length)} en un archivo local. Podés enviarlo a quien elijas.";
            });
        }
    }

    private async Task Run(Func<Task> operation, bool preserve = false)
    {
        if (busy) return;
        busy = true;
        view.Page.IsEnabled = false;
        view.Notice.Text = "Leyendo resultados…";
        try { await operation(); }
        catch (Exception error)
        {
            view.Notice.Text = error is InvalidDataException ? error.Message :
                "No se pudo completar la operación. Revisá el archivo y el acceso a la carpeta.";
            if (!preserve && view.Review.Visibility != Visibility.Visible)
            {
                report = null;
                view.Share.IsEnabled = false;
                view.Ranking.Visibility = view.Overview.Visibility = view.Empty.Visibility = view.Manage.Visibility = Visibility.Collapsed;
                view.Omissions.Text = "";
            }
        }
        finally
        {
            busy = false;
            view.Page.IsEnabled = true;
            if (view.Notice.Text == "Leyendo resultados…") view.Notice.Text = LocalNotice;
            if (reload) { reload = false; Refresh(); }
        }
    }

    private static Visibility When(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
}

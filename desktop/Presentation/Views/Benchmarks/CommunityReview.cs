using System.Windows;
using System.Windows.Automation;
using static QuotaLab.Core.Formatting.Formatters;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using static QuotaLab.Presentation.Views.Benchmarks.CommunityReport;

namespace QuotaLab.Presentation.Views.Benchmarks;

// Every confirmation uses the entries shown here, never a second read of an exchange file.
internal sealed class CommunityReview
{
    private sealed record FilePart(string? Task, string Label, CommunityEntry[] Rows);
    private sealed record Origin(string Id, string Label, CommunityEntry[] Rows);
    private readonly CommunityView view;
    private bool confirming;
    internal CommunityImport? Pending { get; private set; }
    internal CommunityEntry[]? Outgoing { get; private set; }
    internal string? Removing => (view.Sources.SelectedItem as Origin)?.Id;

    internal CommunityReview(CommunityView view)
    {
        this.view = view;
        view.Sources.SelectionChanged += (_, _) =>
        {
            if (view.Sources.SelectedItem is FilePart part)
            {
                Outgoing = part.Rows;
                view.ReviewNote.Text = $"{Runs(part.Rows.Length)} de tus perfiles activos · Instalación {Outgoing[0].Source[..8]}. "
                    + "Este identificador permite vincular tus aportes. Se incluyen tarea, versiones, plan, modelo, esfuerzo, huella de skills, tiempos, puntaje y cuota. "
                    + "Se omiten cuentas, mensajes, rutas, registros y nombres de skills. El archivo queda en tu equipo.";
                Details(Outgoing);
                return;
            }
            if (view.Sources.SelectedItem is not Origin item) return;
            confirming = false;
            view.Apply.Content = "Quitar este aporte…";
            view.ReviewNote.Text = "Elegí la instalación que querés revisar. Podés quitar sus corridas de este equipo.";
            Details(item.Rows);
        };
    }

    internal void Export(CommunityReport report)
    {
        Open("Revisá tu aporte", "Guardar archivo…");
        var task = (view.Tasks.SelectedItem as TaskChoice)?.Id;
        var rows = report.Mine.Entries;
        var parts = new List<FilePart>();
        foreach (var group in rows.GroupBy(r => r.Context.Task))
        {
            var chunks = group.Chunk(CommunityStore.RowLimit).ToArray();
            for (var index = 0; index < chunks.Length; index++)
            {
                var part = chunks.Length == 1 ? "" : $" · Parte {index + 1} de {chunks.Length}";
                parts.Add(new(group.Key, $"{Title(group.Key)}{part} · {Runs(chunks[index].Length)}", chunks[index]));
            }
        }
        var selected = parts.FirstOrDefault(p => p.Task == task) ?? parts.FirstOrDefault();
        if (parts.Count > 1 && rows.Length <= CommunityStore.RowLimit)
            parts.Insert(0, new(null, $"Todas mis tareas · {Runs(rows.Length)}", rows));
        AutomationProperties.SetName(view.Sources, "Tareas que vas a compartir");
        view.Sources.Visibility = parts.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        view.Sources.ItemsSource = parts;
        view.Sources.SelectedItem = selected;
        view.Apply.IsEnabled = selected is not null;
        if (selected is not null) view.Sources.ScrollIntoView(selected);
    }

    internal void Import(CommunityImport preview)
    {
        Open($"Aporte de la instalación {preview.Source[..8]}", "Confirmar importación");
        Pending = preview;
        view.ReviewNote.Text = $"{Runs(preview.Entries.Length)} para agregar · {preview.Duplicates} repetidas. "
            + "Los datos del archivo no están firmados. Se usan únicamente en Comunidad.";
        view.Apply.IsEnabled = preview.Entries.Length > 0;
        if (!view.Apply.IsEnabled) view.Dismiss.Content = "Cerrar";
        Details(preview.Entries);
    }

    internal void Manage(CommunityEntry[] entries)
    {
        Open("Aportes recibidos", "Quitar este aporte…");
        view.Apply.Style = (Style)view.FindResource("DangerButton");
        AutomationProperties.SetName(view.Sources, "Instalación que envió el aporte");
        view.Sources.Visibility = Visibility.Visible;
        view.Sources.ItemsSource = entries.GroupBy(e => e.Source).OrderBy(g => g.Key)
            .Select(g => new Origin(g.Key, $"{g.Key}   ·   {Runs(g.Count())}", g.ToArray())).ToArray();
        view.Sources.SelectedIndex = 0;
    }

    internal bool ConfirmRemoval()
    {
        if (confirming) return true;
        if (view.Sources.SelectedItem is not Origin item) return false;
        confirming = true;
        view.ReviewNote.Text = $"Se quitarán {Runs(item.Rows.Length)} de la instalación {item.Id[..8]}. Podés volver a importar el archivo.";
        view.Apply.Content = "Confirmar eliminación";
        return false;
    }

    private void Open(string title, string action)
    {
        Close();
        view.Page.ScrollToTop();
        view.Review.Visibility = Visibility.Visible;
        view.ReviewTitle.Text = title;
        view.Actions.IsEnabled = false;
        view.ContentArea.Visibility = Visibility.Collapsed;
        view.Apply.Style = (Style)view.FindResource("PrimaryButton");
        view.Apply.IsEnabled = true;
        view.Apply.Content = action;
        view.Dismiss.Content = "Cancelar";
    }

    private void Details(CommunityEntry[] entries)
    {
        view.Details.Visibility = entries.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        view.Details.ItemsSource = entries.GroupBy(e => (e.Context, e.Model, e.Effort, e.Variant))
            .Select(g => $"{Title(g.Key.Context.Task)} · {g.Key.Model} · {EffortLabel(g.Key.Effort)} · {Runs(g.Count())} · "
                + $"{g.Count(e => e.Short.Drop.HasValue)} con cuota de 5 h · {g.Count(e => e.Week.Drop.HasValue)} con cuota semanal\n"
                + Description(g.Key.Context)).ToArray();
    }

    internal void Close()
    {
        view.Review.Visibility = view.Sources.Visibility = Visibility.Collapsed;
        view.Actions.IsEnabled = true;
        view.ContentArea.Visibility = Visibility.Visible;
        view.Details.ItemsSource = view.Sources.ItemsSource = null;
        Pending = null;
        Outgoing = null;
        confirming = false;
    }
}

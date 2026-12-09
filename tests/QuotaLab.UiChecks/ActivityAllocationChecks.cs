using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivityAllocationChecks
{
    internal static void Run()
    {
        var window = JsonSerializer.SerializeToElement(new
        {
            usedPct = 31, unassignedPp = 7, active = true,
            projects = new object[]
            {
                new { projectReference = "a", project = "Página", drop5h = 12, prompts = 3,
                    weekDrops = new[] { new { resetsAt = "2026-12-07T12:00Z", deltaPp = 1.5 },
                        new { resetsAt = "2026-12-14T12:00Z", deltaPp = 0.25 } },
                    chats = new object[] {
                        new { session = "s", drop5h = 12, partial5hPp = 2 },
                        new { session = "zero", drop5h = 0 },
                        new { session = "shared", items = new[] { new { status5h = "shared" } } }
                    } },
                new { projectReference = "b", project = "Página", drop5h = 6,
                    weekDrops = new[] { new { resetsAt = "2026-12-07T12:00Z", deltaPp = 0.5 } } },
                new { projectReference = "c", project = "C", drop5h = 4 },
                new { projectReference = "d", project = "D", drop5h = 2 },
                new { projectReference = "e", project = "E", drop5h = 0 },
                new { projectReference = "f", project = "Sin lectura", prompts = 1 }
            }
        });
        var all = ActivityAllocationData.From(window, false, null, null, benchmarkPp: 1.5);
        if (all.Usage != 31 || all.Balance != 69 || all.Projects.Length != 6 ||
            !all.Projects.Where(p => p.Usage.HasValue).Select(p => p.Reference).ToHashSet().SetEquals(["a", "b", "c", "d", "e"]) ||
            all.Unassigned != 5.5 || all.Benchmarks != 1.5 || !all.Reconciles)
            throw new Exception("El reparto perdió el saldo, confundió proyectos homónimos o atribuyó una lectura ausente.");
        if (!all.WeeklyParts.Select(p => p.Usage).SequenceEqual([2.0, 0.25]))
            throw new Exception("Se mezclaron tramos con reinicios semanales distintos.");
        var pinned = ActivityAllocationData.From(window, false, "d", null);
        if (!pinned.Projects.SequenceEqual(all.Projects) || pinned.Usage != 2 ||
            pinned.Account != 31 || pinned.Unassigned != 7 || pinned.Balance != 69)
            throw new Exception("El proyecto seleccionado debe conservar el reparto de toda la cuenta.");
        var chat = ActivityAllocationData.From(window, false, "a", "s");
        if (chat.Usage != 12 || chat.State != ActivityReading.Partial || chat.Balance != 69 ||
            ActivityAllocationData.From(window, false, "a", "zero").Usage != 0 ||
            ActivityAllocationData.From(window, false, "a", "shared").State != ActivityReading.Shared ||
            ActivityAllocationData.From(window, false, "b", "s").State != ActivityReading.Inactive ||
            ActivityAllocationData.From(window, false, "f", null).State != ActivityReading.Missing)
            throw new Exception("Se perdió el alcance o la fiabilidad de la medición del chat.");

        var history = JsonSerializer.SerializeToElement(new
        {
            @short = new { questions = new { activities = 2, measured = 1, deltaPp = 7 }, automatic = new { activities = 2, measured = 1, deltaPp = 0 } },
            weekly = new[] { new { resetsAt = "2026-12-07T12:00Z", questions = new { activities = 1, deltaPp = 0.7 } },
                             new { resetsAt = "2026-12-14T12:00Z", questions = new { activities = 1, deltaPp = 0.1 } } }
        });
        var isolated = ActivityAllocationData.From(default, false, "a", "s", history);
        if (isolated.Usage != 7 || isolated.Account != null || isolated.Balance != null ||
            isolated.State != ActivityReading.Partial || !isolated.WeeklyParts.Select(p => p.Usage).SequenceEqual([0.7, 0.1]) ||
            ActivityAllocationData.From(window, false, "a", "s", history).Usage != 7)
            throw new Exception("El chat tomó la cuota de otras actividades o inventó datos de la cuenta.");
        var clipped = JsonSerializer.SerializeToElement(new
        {
            usedPct = 5, exactPp = 5, partialPp = 0, unassignedPp = 0,
            projects = new[] { new { project = "A", drop5h = 4 }, new { project = "B", drop5h = 3 } }
        });
        var conflict = ActivityAllocationData.From(clipped, false, null, null, benchmarkPp: 2);
        if (conflict.Reconciles || conflict.Balance != 95 || conflict.Benchmarks != 0 ||
            ActivityAllocationData.From(window, false, null, null, benchmarkPp: 12).Benchmarks != 7)
            throw new Exception("El reparto cambió el total observado o cobró dos veces una prueba.");
        var sharedHistory = JsonSerializer.SerializeToElement(new { @short = new { questions = new { activities = 1, measured = 0 } } });
        if (ActivityAllocationData.From(window, false, "a", "shared", sharedHistory).State != ActivityReading.Shared ||
            ActivityAllocationData.From(default, false, "a", "s").State != ActivityReading.Missing)
            throw new Exception("Se confundieron actividades compartidas con la falta de historial.");
        var week = JsonSerializer.SerializeToElement(new { hasOfficialWeek = true, usedPct = 20,
            weeklyProjects = new[] { new { project = "Semanal", dropWeek = 14, drop5h = 8 } } });
        var weekly = ActivityAllocationData.From(week, true, "Semanal", null);
        if (weekly.Usage != 14 || weekly.WeeklyParts.Length != 0 || weekly.Balance != 80 ||
            ActivityAllocationData.From(JsonSerializer.SerializeToElement(new { hasOfficialWeek = false }), true, null, null).Usage != null)
            throw new Exception("El modo semanal mezcló lecturas cortas o inventó una semana oficial.");

        CheckControls(history, weekly, all);
    }

    private static void CheckControls(JsonElement history, ActivityAllocationData weekly, ActivityAllocationData data)
    {
        var host = new StackPanel();
        string? selected = null;
        void Layout(double width)
        {
            host.Measure(new Size(width, double.PositiveInfinity));
            host.Arrange(new Rect(0, 0, width, host.DesiredSize.Height));
            host.UpdateLayout();
        }
        host.Children.Add(ActivityAllocation.Figures(ActivityAllocationData.From(default, false, "a", "s", history), false, true));
        Layout(480);
        if (Descendants<Button>(host).Any() || !Descendants<TextBlock>(host).Any(t => t.Text == "Medición parcial"))
            throw new Exception("El chat sin jerarquía debería mostrar solo sus métricas y su cobertura.");
        host.Children.Clear();
        host.Children.Add(ActivityAllocation.Figures(weekly, true, true));
        Layout(500);
        var texts = Descendants<TextBlock>(host).Select(t => t.Text).ToArray();
        if (!texts.Contains("Uso semanal") || texts.Contains("Semanal del tramo"))
            throw new Exception("La semana mostró indicadores de una ventana de 5 h.");

        host.Children.Clear();
        host.Children.Add(ActivityAllocation.ProjectList(data.Projects, false, id => selected = id));
        Layout(440);
        Button Named(string name) => Descendants<Button>(host).Single(b => AutomationProperties.GetName(b) == name);
        Named("Página siguiente").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(440);
        Named("Sin lectura · Sin medición").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (selected != "f") throw new Exception("El reparto omitió un proyecto sin medición de la segunda página.");
        Descendants<TextBox>(host).Single().Text = "pagina";
        Layout(440);
        if (Descendants<TextBlock>(host).Count(t => t.Text == "Página") != 2 || Named("Página siguiente").IsEnabled)
            throw new Exception("La búsqueda del reparto no reinició la página o perdió coincidencias sin tildes.");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}

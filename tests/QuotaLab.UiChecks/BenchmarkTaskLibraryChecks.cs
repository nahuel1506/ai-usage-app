using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class BenchmarkTaskLibraryChecks
{
    internal static void Run()
    {
        var library = new BenchmarkTaskLibrary();
        var tasks = BenchmarkCatalog.Tasks.Where(t => t.CanRunIsolated).ToArray();
        var extra = tasks.Single(t => t.NativeTask == "raft-consensus-sim");
        var core = GeneralRanking.CoreTasks;
        library.SetCatalog(tasks, [extra.Id, core[0]], null);
        var changes = 0;
        library.Changed += () => changes++;
        library.Search.Text = "raft";
        library.CoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (changes != 1 || library.Search.Text.Length != 0 ||
            !library.SelectedTasks().Select(t => t.Id).ToHashSet().SetEquals(core.Append(extra.Id)))
            throw new InvalidOperationException("Marcar el ranking debe completar las tres pruebas y conservar las demás.");
        library.CoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (changes != 2 || !library.SelectedTasks().SequenceEqual([extra]))
            throw new InvalidOperationException("Desmarcar el ranking debe quitar solo esas tres pruebas.");

        foreach (var (width, columns) in new[] { (1160, 3), (760, 2), (490, 1) })
        {
            Program.Layout(library, width, 540);
            var rows = Program.Descendants<CheckBox>(library.Groups).ToArray();
            var lefts = rows.Select(row => Math.Round(row.TranslatePoint(new(), library.Groups).X));
            if (lefts.Distinct().Count() != columns || rows.Length != tasks.Count(t => !t.IsCustom)
                || changes != 2 || !library.SelectedTasks().SequenceEqual([extra]))
                throw new InvalidOperationException($"La biblioteca a {width} px debe conservar todas las pruebas en {columns} columnas.");
        }

        var counted = extra with { Checks = "7 tests ocultos" };
        var unknown = tasks.First(t => t.IsHard51);
        library.SetCatalog([counted, unknown], null, null);
        if (!library.Evaluation.Text.Contains("7 casos por variante") || library.CoreButton.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Un catálogo parcial debe mostrar el recuento disponible y ocultar el atajo del ranking.");
        library.SelectTasks([counted.Id, unknown.Id]);
        if (library.Evaluation.Text.Contains("casos"))
            throw new InvalidOperationException("Cuando falta un recuento no debe mostrarse un total parcial.");
    }
}

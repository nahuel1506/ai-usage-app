using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Views.Benchmarks;
using QuotaLab.Presentation.Shared;

internal static class CommunityUiChecks
{
    internal static void Run(string dataDir)
    {
        var root = Directory.CreateDirectory(Path.Combine(dataDir, "community-ui")).FullName;
        var store = new CommunityStore(root);
        ThemeManager.Apply(false);
        var view = new CommunityView();
        var go = false;
        var controller = new CommunityController(view, store, () => CommunityRankingChecks.Accounts, () => go = true);
        var local = CommunityProjection.Prepare([CommunityRankingChecks.RunAt(1), CommunityRankingChecks.RunAt(2, 1, 6)],
            store.Source, CommunityRankingChecks.Accounts);
        var row = local.Entries.First();
        var external = row with { Id = new string('4', 64), Source = new string('5', 32), Passed = false,
            Completed = 2, Week = new("reset", null) };
        var weekly = external with { Id = new string('6', 64), Context = external.Context with { Plan = "pro" },
            Short = new("unavailable", null), Week = new("observed", 0) };
        var unknown = external with { Id = new string('7', 64), Context = external.Context with { Plan = "weekly", PlanKind = "unknown" },
            Short = new("unavailable", null), Week = new("unverified", null) };
        var review = controller.Review;
        var incoming = new CommunityImport(external.Source, [external, weekly, unknown], 0);
        review.Import(incoming);
        Require(review.Pending == incoming && !view.Actions.IsEnabled && store.Read().Length == 0, "Se importó sin confirmar.");
        review.Close();
        Require(view.Actions.IsEnabled && review.Pending is null && store.Read().Length == 0, "Cancelar dejó un aporte pendiente.");
        store.Import(incoming);
        var data = CommunityReport.Create(store.Source, local, store.Read(), true);
        controller.Show(data);
        Require(view.Conditions.Items.Count == 3 && view.Scores.Items.Count == 1
            && view.Scores.Items[0] is CommunityReport.Line { Score: "50 %", Mine: "Yo · 80 %", Week: "0 %", WeekCount: "2 lecturas", Sample: "2 instalaciones · 3 corridas" },
            "No coincide la comparación comunitaria con la personal o se perdió el cero observado.");
        foreach (var dark in new[] { false, true })
        {
            ThemeManager.Apply(dark);
            // Construct under each theme. Detached WPF trees do not receive resource changes from a Window.
            view = new CommunityView();
            controller = new CommunityController(view, store, () => CommunityRankingChecks.Accounts, () => go = true);
            review = controller.Review;
            controller.Show(data);
            foreach (var width in new[] { 620, 1260 })
            {
                view.Measure(new Size(width, 680));
                view.Arrange(new Rect(0, 0, width, 680));
                view.UpdateLayout();
                Require(view.Scores.ActualHeight > 30 && view.Scores.ActualWidth <= width && view.Share.ActualWidth > 0
                    && view.Scores.Columns.Sum(c => c.ActualWidth) <= view.Scores.ActualWidth + 1,
                    "Tabla o controles de Comunidad fuera del área visible.");
            }
        }
        ThemeManager.Apply(false);
        view.Conditions.SelectedItem = data.Tasks.Single().Groups.Single(g => g.Context.Plan == "pro");
        Require(view.ShortQuota.Visibility == Visibility.Collapsed && view.WeekQuota.Visibility == Visibility.Visible
            && view.Scores.Items[0] is CommunityReport.Line { Mine: "" }, "Se mostró un límite o un puntaje propio inexistente.");
        view.Conditions.SelectedItem = data.Tasks.Single().Groups.Single(g => g.Context.Plan == "weekly");
        Require(view.ShortQuota.Visibility == Visibility.Collapsed && view.WeekQuota.Visibility == Visibility.Collapsed
            && view.ReadingNote.Text.Contains("orientativo"), "Se publicó cuota sin plan.");
        review.Export(data);
        Require(review.Outgoing?.Length == 2 && review.Outgoing.All(e => e.Source == store.Source),
            "Se reexportaron aportes externos.");
        review.Close();
        var second = row with { Id = new string('8', 64), Context = row.Context with { Task = "native/fulfillment-replay-v1" } };
        var many = CommunityReport.Create(store.Source, local with { Entries = [..local.Entries, second] }, [], true);
        controller.Show(many);
        view.Tasks.SelectedItem = many.Tasks.Single(t => t.Id == second.Context.Task);
        review.Export(many);
        Require(review.Outgoing is [var chosen] && chosen.Id == second.Id && view.Sources.Items.Count == 3,
            "La vista previa agregó otras tareas sin pedirlo.");
        view.Sources.SelectedIndex = 0;
        Require(review.Outgoing?.Length == 3, "No se pudo preparar el aporte completo.");
        review.Close();
        review.Manage(data.Received);
        Require(review.Removing == external.Source && !review.ConfirmRemoval() && review.ConfirmRemoval(),
            "La eliminación no pide confirmación.");
        review.Close();
        controller.Show(CommunityReport.Create(store.Source, local, [], false));
        Require(view.Empty.Visibility == Visibility.Visible && view.Scores.ItemsSource is null, "Quedaron datos de otro grupo.");
        controller.Show(CommunityReport.Create(store.Source, new([], new Dictionary<string, int>()), [], true));
        view.GoToTests.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(go && !view.Share.IsEnabled, "Falta un camino para generar la primera prueba.");
        var backup = Path.Combine(dataDir, "community-backup.zip");
        DataStorageService.ExportBackupZip(root, backup);
        using var archive = ZipFile.OpenRead(backup);
        Require(archive.GetEntry("community.json") is not null, "El respaldo perdió los aportes o la identidad.");
        Console.WriteLine("OK · Comunidad, comparación, confirmación, temas y respaldo");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}

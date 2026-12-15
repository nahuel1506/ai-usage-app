using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Pricing;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;
using QuotaLab.Presentation.Views.Shell;

// Exercise the real WPF templates without starting the app, collectors or agents.
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var data = Directory.CreateTempSubdirectory("quotalab-ui-");
        var prior = Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("QUOTALAB_DATA_DIR", data.FullName);
            if (args is ["--profile"])
                PerformanceChecks.Run();
            else
                Run(data.FullName);
        }
        finally
        {
            Environment.SetEnvironmentVariable("QUOTALAB_DATA_DIR", prior);
            if (data.Exists && Path.GetFullPath(data.FullName).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                && data.Name.StartsWith("quotalab-ui-", StringComparison.Ordinal))
                data.Delete(recursive: true);
        }
    }

    internal static void LoadThemes()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var name in new[] { "Light", "Icons", "Styles" })
            app.Resources.MergedDictionaries.Add(Theme(name));
    }

    private static void Run(string dataDir)
    {
        LoadThemes();
        CheckPromptQuota();
        CheckExistingRows();
        ExperimentChecks.Run();
        BenchmarkGuideChecks.Run();
        LabGuideChecks.Run();
        LabEvidenceChecks.Run();
        MatrixChecks.Run();
        GeneralRankingChecks.Run();
        CheckTabs();
        BenchControlsChecks.Run();
        ChatOptionsChecks.Run();
        MeasurementsChecks.Run();
        BenchmarkChecksTests.Run(dataDir);
        CheckPricingCache();
        LegacyScopeChecks.Run();
        CommunityRankingChecks.Run();
        CommunityStoreChecks.Run(dataDir);
        CommunityUiChecks.Run(dataDir);
        ProtocolChecks.Run();
        DecisionChecks.Run();
        CapturedQuotaChecks.Run();
        LabChecks.Run();
        InteractionChecks.Run();
        ActivityAccountChecks.Run();
        ActivityProjectChecks.Run();
        ActivityPeriodRibbonChecks.Run();
        ActivityAllocationChecks.Run();
        ActivityDirectoryChecks.Run();
        ActivityNavigationChecks.Run();
        WindowHistoryChecks.Run();
        OverviewChecks.Run();
        ShellChecks.Run();
        CollectorRefreshChecks.Run();
        Console.WriteLine("OK · Cuotas, cambio de tema y navegación de benchmarks");
    }

    private static void CheckPricingCache()
    {
        BenchmarkApiCostCache.WriteBatch("old", [("test", "input", new(0.24, 0.24))]);
        if (BenchmarkApiCostCache.ReadBatch("old", [("test", "input")]).Results[0]?.Low != 0.24 ||
            BenchmarkApiCostCache.ReadBatch("updated", [("test", "input")]).MissingIndices is not [0])
            throw new Exception("Una actualización de precios debe invalidar el equivalente API de los benchmarks.");
    }

    private static ResourceDictionary Theme(string name) => new()
    {
        Source = new Uri($"pack://application:,,,/QuotaLab;component/Presentation/Themes/{name}.xaml"),
    };

    internal static void Layout(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void CheckPromptQuota()
    {
        var view = new ActivitySingleChatView();
        var grid = view.InteractionsGrid;
        var partial = new PromptQuotaCell(1.49, "1,49 %", "Parcial", "");
        var shared = new PromptQuotaCell(null, "Compartida", "Compartida", "", IsShared: true);
        var zero = new PromptQuotaCell(0, "0 %", "Medida", "");
        var row = new InteractionRow("t", null, "12:05", "Se abre el detalle del prompt directamente, sin mover las filas ni recortar las cuotas.", "", "Modelo", "Medio", 2, "1 k", 1000,
            null, partial, shared, false, 225000, default);
        foreach (var (ms, label) in new (long?, string)[] { (null, "—"), (0, "0 s"), (3_600_000, "1 h"), (90_060_000, "25 h 1 min") })
            if ((row with { DurationMs = ms }).Duration != label)
                throw new InvalidOperationException($"Duración de prompt incorrecta para {ms} ms.");
        view.SetQuotaVisibility(true);
        grid.ItemsSource = new[] { row, row with { Key = "t2", ShortQuota = zero, WeeklyQuota = zero }, row with { Key = "t3", Weekly = true, DurationMs = 10_088_000 } };
        grid.SelectedIndex = 0;
        foreach (var width in new[] { 560, 424, 780, 1520 })
        {
            Layout(view, width, 520);
            view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Layout(view, width, 520);
            if (grid.Columns.Where(c => c.Visibility == Visibility.Visible).Sum(c => c.MinWidth) > width ||
                Descendants<ScrollViewer>(grid).First().ScrollableWidth > 1)
                throw new InvalidOperationException($"La tabla de prompts requiere desplazar las cuotas a {width}px.");
            if (grid.RowDetailsTemplate is not null || Descendants<Button>(grid).Any(b => b.Content as string == "Detalle completo"))
                throw new InvalidOperationException("La tabla todavía intercala una vista previa antes del detalle.");
            var cells = Descendants<DataGridCell>(grid).ToArray();
            DataGridCell Cell(DataGridColumn column, string key) => cells.Single(c =>
                c.Column == column && c.DataContext is InteractionRow current && current.Key == key);
            string Amount(DataGridColumn column, string key) =>
                Descendants<TextBlock>(Cell(column, key)).Single(t => t.Name == "Amount").Text;
            if (Amount(view.PromptQuotaColumn, "t") != "1,49 %" ||
                !Descendants<TextBlock>(Cell(view.PromptQuotaColumn, "t")).Any(t => t.Visibility == Visibility.Visible && t.Text == "Parcial") ||
                Amount(view.PromptQuotaColumn, "t3") != "Compartida" || Amount(view.PromptQuotaColumn, "t2") != "0 %")
                throw new InvalidOperationException($"La tabla mezcló estados, ceros o porcentajes ({width}px).");
            var labels = Descendants<TextBlock>(grid).Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text).ToHashSet();
            if (!labels.Contains("3 min 45 s") || !labels.Contains("2 h 48 min 8 s"))
                throw new InvalidOperationException($"La tabla de prompts perdió las unidades de duración ({width}px).");
        }
    }

    private static void CheckExistingRows()
    {
        var view = new BenchmarkResultsTabView();
        var row = new { ShortText = "2,1 %", WeekText = "0,5 %", ShortColorKey = "TextPrimary",
            WeekColorKey = "TextPrimary", ShortWeight = FontWeights.Normal, WeekWeight = FontWeights.Normal };
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        var agents = new AgentNavigationView();
        strip.Children.Add(agents);
        foreach (var name in new[] { "LeaderboardShortCol", "LeaderboardWeekCol" })
        {
            var column = (DataGridTemplateColumn)view.FindName(name);
            strip.Children.Add(new ContentPresenter { Content = row, ContentTemplate = column.CellTemplate });
        }

        foreach (var theme in new[] { "Light", "Dark", "Light" })
        {
            strip.Resources.MergedDictionaries.Clear();
            strip.Resources.MergedDictionaries.Add(Theme(theme));
            Layout(strip, 460, 165);
            var primary = strip.FindResource("TextPrimary").ToString();
            var values = Descendants<TextBlock>(strip).Where(t => t.Text.EndsWith('%')).ToArray();
            if (values.Length != 2 || values.Any(t => t.Foreground.ToString() != primary))
                throw new InvalidOperationException($"Las cuotas no se adaptaron a {theme}");
            foreach (var (provider, geometry, fill) in new[] {
                (agents.Codex, "OpenAiBrandGeo", "TextPrimary"), (agents.Antigravity, "AntigravityBrandGeo", "AntigravityBrandBrush"),
                (agents.Claude, "ClaudeBrandGeo", "ClaudeBrandBrush") })
            {
                var mark = ((StackPanel)provider.Content).Children.OfType<System.Windows.Shapes.Path>().Single();
                if (mark.Data != strip.FindResource(geometry) || mark.Fill.ToString() != strip.FindResource(fill).ToString())
                    throw new InvalidOperationException($"El icono de {provider.Name} no se adaptó a {theme}");
            }
        }
    }

    private static void CheckTabs()
    {
        var view = new BenchmarksView();
        var tabs = view.BenchmarksTabControl;
        if (tabs.Items.OfType<TabItem>().Any(t => t.Name is "BmCommunityTab" or "BmValueTab" or "BmJournalTab"))
            throw new InvalidOperationException("Se volvieron a crear destinos redundantes.");
        foreach (var dark in new[] { false, true })
        {
            ThemeManager.Apply(dark);
            foreach (var width in new[] { 620, 1260 })
            foreach (TabItem tab in tabs.Items)
            {
                tabs.SelectedItem = tab;
                Layout(view, width, 620);
                if (!tab.IsSelected || tabs.SelectedContent is not FrameworkElement { ActualHeight: > 0, ActualWidth: > 0 })
                    throw new InvalidOperationException($"Pestaña sin contenido a {width}px");
                var bounds = new List<Rect>();
                var headers = new List<Button>();
                if (view.Navigation.Visibility == Visibility.Visible && view.LibraryButton.Visibility == Visibility.Visible)
                    headers.Add(view.LibraryButton);
                if (tab == view.BmLibraryTab)
                    headers.AddRange([view.Library.ProjectButton, view.Library.RankingButton, view.Library.FilesButton]);
                foreach (var header in headers)
                {
                    if (!Descendants<System.Windows.Shapes.Path>(header).Any(p => p.Data is not null))
                        throw new InvalidOperationException($"Falta el icono de {header.Name}");
                    var rect = new Rect(header.TranslatePoint(default, view), header.RenderSize);
                    if (rect.Width == 0 || rect.Height == 0 || rect.Left < -1 || rect.Right > width + 1 ||
                        bounds.Any(other => Rect.Intersect(other, rect) is { Width: > 1, Height: > 1 }))
                        throw new InvalidOperationException($"Encabezado {header.Name} cortado o superpuesto a {width}px, oscuro={dark}, destino {tab.Name}, límites {rect}.");
                    bounds.Add(rect);
                }
            }
        }
        ThemeManager.Apply(false);
    }
}

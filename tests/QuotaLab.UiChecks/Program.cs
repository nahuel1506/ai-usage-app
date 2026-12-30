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
        InstalledSkillChecks.Run(dataDir);
        SkillCardChecks.Run(dataDir);
        ActivityBucketsChecks.Run();
        ModelMetadataChecks.Run();
        ActivityRecentChecks.Run();
        ActivityMeasurementChecks.Run();
        ActivityChartsChecks.Run();
        PromptChromeChecks.Run();
        UnusualPromptChecks.Run();
        ActivitySummaryChecks.Run();
        ShellChecks.Run();
        AgentSourceChecks.Run();
        QuotaDiagnosticChecks.Run();
        ClaudeReadingChecks.Run(dataDir);
        ModelCatalogChecks.Run();
        CheckPromptQuota();
        CheckExistingRows();
        ExperimentChecks.Run();
        BenchmarkGuideChecks.Run();
        MatrixPickerChecks.Run();
        ProjectPreparationChecks.Run();
        ProjectWorkflowChecks.Run(dataDir);
        ModelPreparationChecks.Run();
        LabGuideChecks.Run();
        LabModelCardChecks.Run();
        LabRulesChecks.Run();
        LabRulesEditorChecks.Run(dataDir);
        LabEvidenceChecks.Run();
        LabConversationChecks.Run();
        MatrixChecks.Run();
        GeneralRankingChecks.Run();
        ComparisonChecks.Run();
        SkillTrialChecks.Run();
        ModelPerformanceChecks.Run();
        CheckTabs();
        BenchControlsChecks.Run();
        BenchmarkTaskLibraryChecks.Run();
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
        ParallelBenchmarkChecks.Run();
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
        PlanChecks.Run();
        RecentChatChecks.Run();
        MiniViewChecks.Run();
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

    internal static void ClickAndLayout(FrameworkElement root, Button action)
    {
        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(root, root.ActualWidth, root.ActualHeight);
    }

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

    internal static string[] ReadDialog(Button trigger)
    {
        FrameworkElement owner = trigger;
        while (VisualTreeHelper.GetParent(owner) is FrameworkElement parent) owner = parent;
        var layer = new ActivityDialogLayer { Children = { owner } };
        using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("QuotaLab · desglose")
        {
            Width = 880, Height = 620, WindowStyle = unchecked((int)0x80000000)
        });
        try
        {
            source.RootVisual = layer;
            Layout(layer, 880, 620);
            var sources = PresentationSource.CurrentSources.Cast<PresentationSource>().ToHashSet();
            ClickAndLayout(layer, trigger);
            var card = Descendants<Border>(layer).Single(b => b.Name == "ActivityDialogCard");
            if (PresentationSource.CurrentSources.Cast<PresentationSource>().Any(s => !sources.Contains(s)))
                throw new Exception("El desglose debe vivir dentro de la misma ventana de la aplicación.");
            var labels = Descendants<TextBlock>(card).Select(t => t.Text).ToArray();
            var escape = new System.Windows.Input.KeyEventArgs(TestKeyboard.Plain, source, 0, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            card.RaiseEvent(escape);
            if (!escape.Handled || layer.IsOpen) throw new Exception("Escape debe cerrar el desglose.");
            return labels;
        }
        finally
        {
            source.RootVisual = null;
            layer.Children.Clear();
        }
    }

    internal static string[] ReadDetail(Button trigger)
    {
        using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("QuotaLab · prueba")
        {
            Width = 880, Height = 620, WindowStyle = unchecked((int)0x80000000),
        });
        DependencyObject owner = trigger;
        while (VisualTreeHelper.GetParent(owner) is { } parent) owner = parent;
        source.RootVisual = (Visual)owner;
        trigger.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var before = PresentationSource.CurrentSources.Cast<PresentationSource>().ToHashSet();
        trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        trigger.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var root = PresentationSource.CurrentSources.Cast<PresentationSource>()
            .FirstOrDefault(source => !before.Contains(source))?.RootVisual as FrameworkElement
            ?? throw new Exception("El botón no abrió el detalle del período.");
        root.UpdateLayout();
        var close = Descendants<Button>(root).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Cerrar");
        try { return Descendants<TextBlock>(root).Select(t => t.Text).ToArray(); }
        finally
        {
            var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(root), 0, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            close.RaiseEvent(escape);
            if (!escape.Handled) throw new Exception("Escape debe cerrar el detalle.");
            source.RootVisual = null;
        }
    }

    private static void CheckPromptQuota()
    {
        var view = new ActivitySingleChatView();
        var grid = view.InteractionsGrid;
        var partial = new PromptQuotaCell(1.49, ActivityReading.Partial, "");
        var shared = new PromptQuotaCell(null, ActivityReading.Shared, "");
        var zero = new PromptQuotaCell(0, ActivityReading.Complete, "");
        var row = new InteractionRow("t", null, "12:05", "Se abre el detalle del prompt directamente, sin mover las filas ni recortar las cuotas.", "", "Modelo", "Medio", 2, 1000,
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
        var action = new Button { Content = "Usar mi proyecto", ContentTemplate = (DataTemplate)view.FindResource("ActionCaption") };
        var folder = (Geometry)view.FindResource("IconFolderGeo");
        Ui.SetHeaderIcon(action, folder);
        strip.Children.Add(action);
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
            strip.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var glyph = Descendants<System.Windows.Shapes.Path>(action).Single();
            if (glyph.Data != folder || glyph.Stroke is null || glyph.Stroke.ToString() != action.Foreground.ToString())
                throw new InvalidOperationException($"El icono de la acción no tomó la geometría o el color en {theme}.");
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
                if (view.Navigation.Visibility == Visibility.Visible)
                    headers.AddRange(new[] { view.PrepareButton, view.ResultsButton, view.TrackingButton }
                        .Where(button => button.Visibility == Visibility.Visible));
                if (tab == view.BmLibraryTab && view.Library.FilesButton.Visibility == Visibility.Visible)
                    headers.Add(view.Library.FilesButton);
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

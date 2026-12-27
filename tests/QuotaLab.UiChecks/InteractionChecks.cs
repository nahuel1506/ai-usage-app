using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Text.Json;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;

internal static class InteractionChecks
{
    internal static void Run()
    {
        var evidence = JsonSerializer.SerializeToElement(new {
            unassignedReasons = new { sharedPp = 20, initialPp = 0, unknownPp = 8, sharedTurns = 2, missingReadings = 1, crossedResets = 1 }
        });
        var reason = QuotaEvidence.Describe(evidence, 28, 0);
        var net = QuotaEvidence.Describe(evidence, 4, 24);
        if (reason is null || !reason.Contains("20 %") || !reason.Contains("8 %") || !reason.Contains("reinicio")
            || !reason.Contains("sin lecturas") || net is null || net.Contains('%') || !net.Contains("2 turnos")
            || QuotaEvidence.Describe(evidence, 0, 28) != null || QuotaEvidence.Describe(default, 5, 0) != null)
            throw new Exception("La explicación no concilia con el saldo después de atribuir los benchmarks.");

        var choices = new ListBox { ItemsSource = new[] { "Uno", "Dos" }, SelectedIndex = 1 };
        choices.SelectionChanged += (_, e) => Ui.RestoreRequiredChoice(choices, e);
        choices.SelectedItem = null;
        if (choices.SelectedIndex != 1) throw new Exception("Se perdió la opción al desmarcarla.");
        choices.ItemsSource = Array.Empty<string>();
        if (choices.SelectedIndex != -1) throw new Exception("Se restauró una opción inexistente.");

        foreach (var preset in ThemeManager.Presets)
        {
            var light = ThemeManager.Accent(preset, false);
            var dark = ThemeManager.Accent(preset, true);
            if (light.Color == dark.Color)
                throw new Exception("Las muestras ignoran el modo de color.");
        }
        CheckWindowInspector();
        CheckDetailsAndModelViews();
        Console.WriteLine("OK · Filtros, selección, temas y escala temporal");
    }

    private static void CheckDetailsAndModelViews()
    {
        var astra = new ModelMetadata { Model = "gpt-6.3-astra", Effort = "persistent" };
        if (!AutomationProperties.GetName(astra).Contains("Persistente")
            || Formatters.NormalizeEffortKey("Persistente") != "persistent"
            || Formatters.EffortRank("persistent") >= Formatters.EffortRank("unspecified"))
            throw new Exception("El modo persistente de Astra debe identificarse en las vistas de actividad.");

        var modal = new PromptDetailModalView();
        if (!modal.DetailTabs.Items.Cast<TabItem>().SequenceEqual(
            [modal.ExecutionTimeline, modal.CallsTab, modal.ToolsTab, modal.SkillsTab, modal.AgentsTab, modal.TokenTab]))
            throw new Exception("Las pestañas del prompt deben estar al mismo nivel.");
        modal.CallsTab.Visibility = Visibility.Visible;
        modal.CallsTab.IsSelected = true;
        modal.UpdateExecutionViews();
        if (!modal.CallsTab.IsSelected) throw new Exception("Se perdió el detalle seleccionado.");
        modal.CallsTab.Visibility = Visibility.Collapsed;
        modal.UpdateExecutionViews();
        if (!modal.TokenTab.IsSelected) throw new Exception("Quedó una pestaña oculta activa.");
        modal.DetailTabs.ApplyTemplate();
        var strip = Program.Descendants<System.Windows.Controls.Primitives.TabPanel>(modal.DetailTabs).Single();
        if (strip.Visibility != Visibility.Collapsed)
            throw new Exception("La vista ampliada no necesita una pestaña cuando solo hay métricas.");
        modal.CallsTab.Visibility = Visibility.Visible;
        modal.UpdateExecutionViews();
        if (strip.Visibility != Visibility.Visible || !modal.CallsTab.IsSelected)
            throw new Exception("Al recuperar las llamadas se debe restaurar la navegación y la pestaña elegida.");
        var view = new ActivityView();
        if (view.FindName("AnalysisModeButton") is not null || view.FindName("ActivityModeButton") is not null ||
            view.AggregateView.FindName("InsightTabs") is not null)
            throw new Exception("Chats debe abrir la bitácora directamente, sin selector ni pestañas de Análisis.");
    }

    private static void CheckWindowInspector()
    {
        var weekly = JsonSerializer.Deserialize<JsonElement>("""
            {"startsAt":"2026-03-02T00:00:00Z","endsAt":"2026-03-09T00:00:00Z","hasOfficialWeek":true,
             "weeklyProjects":[{"project":"Ejemplo","chats":[
               {"session":"a","title":"Uno","items":[{"reference":"x","preview":"Primero","at":"2026-03-05T02:00:00Z"}]},
               {"session":"b","title":"Dos","items":[{"reference":"y","preview":"Segundo","at":"2026-03-05T01:00:00Z"}]}
             ]}]}
            """);
        var host = new StackPanel();
        var selection = new HierarchySelectionState();
        string? chat = null;
        void Draw() => HierarchyRenderer.Render(host, new(), [weekly], selection, ProviderKind.Codex, false, true,
            true, "Ejemplo", id => chat = id, new WindowBenchmarkLookup([], null), onOpenProject: _ => { });
        static IEnumerable<Button> Buttons(DependencyObject node)
        {
            if (node is Button button) yield return button;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                foreach (var child in Buttons(VisualTreeHelper.GetChild(node, i))) yield return child;
        }
        Button Find(string prefix)
        {
            host.Measure(new Size(980, 900));
            host.Arrange(new Rect(0, 0, 980, 900));
            return Buttons(host).Single(b => AutomationProperties.GetName(b).StartsWith(prefix, StringComparison.Ordinal));
        }
        void Click(string prefix) => Find(prefix).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Draw();
        Click("Abrir chat Uno");
        if (chat != "a")
            throw new Exception("Elegir una fila debe abrir el chat de la ventana en un paso.");
        Click("Abrir chat Dos");
        if (chat != "b") throw new Exception("La segunda fila abrió otro chat.");
        chat = null;
        weekly = JsonSerializer.Deserialize<JsonElement>("""
            {"hasOfficialWeek":true,"startsAt":"2026-03-09T00:00:00Z","endsAt":"2026-03-16T00:00:00Z",
             "weeklyProjects":[{"project":"Ejemplo","chats":[{"session":"a","title":"Uno",
                "items":[{"reference":"x","preview":"Primero","at":"2026-03-10T03:00:00Z"}]}]}]}
            """);
        Draw();
        Click("Abrir chat Uno");
        if (chat != "a") throw new Exception("La ventana de un solo chat forzó la vista de prompts.");
    }
}

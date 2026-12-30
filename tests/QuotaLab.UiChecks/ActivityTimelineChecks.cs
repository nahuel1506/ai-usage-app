using System.Text.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivityTimelineChecks
{
    internal static void Run()
    {
        CheckBoundsAndGaps();
        var theme = (ThemeManager.ActiveThemeId, ThemeManager.IsDark);
        var window = new MainWindow();
        try
        {
            Populate(window);
            var root = window.WindowChromeBorder;
            var area = window.ActivityPanel.AggregateView;
            var periods = area.AccountPeriods;
            void Layout(int width = 1300) => Program.Layout(root, width, 814);
            void Click(Button button) => Program.ClickAndLayout(root, button);
            Button ButtonNamed(string name) => Program.Descendants<Button>(area)
                .FirstOrDefault(b => b.Name == name) ?? throw new Exception($"Falta {name} en Chats.");
            Button? Prompt(string text) => Program.Descendants<Button>(area)
                .FirstOrDefault(b => AutomationProperties.GetName(b) == "Abrir prompt · " + text);
            bool Shows(string text) => Program.Descendants<TextBlock>(area).Any(t => t.Text == text);
            void ExpectPair()
            {
                if (periods.Title.Text != "Actividad por chat" || !Shows("≈ 8 %") || !Shows("≈ 4 %") ||
                    !Shows("Estimado") || Shows("12 %") || Prompt("Unificar cobros") == null ||
                    Prompt("Validar movimientos") == null || Prompt("Corregir búsqueda") != null)
                    throw new Exception("El tramo debe mostrar los dos prompts coincidentes con estimaciones individuales.");
            }

            ShellChecks.Navigate(window, "ActivityNav");
            Layout();
            if (periods.Title.Text != "Todos los proyectos" || area.UsageHierarchyPanel.Children.Count == 0)
                throw new Exception("La cronología no puede reemplazar la vista inicial de Chats.");
            CheckDirectoryPrompt(window);
            Click(Program.Descendants<Button>(area).Single(button =>
                AutomationProperties.GetName(button) == "Actividad por chat" && button.Visibility == Visibility.Visible));
            ExpectPair();
            var metadata = Program.Descendants<ModelMetadata>(Prompt("Validar movimientos")!).Single();
            if (metadata.Model != "Claude Sonnet" || metadata.Effort != "high" || metadata.Duration != "1 min")
                throw new Exception("La cronología debe reutilizar la línea de modelo, esfuerzo y duración del prompt.");
            var labels = Program.Descendants<TextBlock>(area).Select(t => t.Text).ToArray();
            if (!labels.Any(t => t.StartsWith("Reinicia ")) || !labels.Any(t => t.StartsWith("Última lectura · ")))
                throw new Exception("La cuenta debe identificar el reinicio y la lectura con fechas del período.");
            var incomplete = Program.Descendants<Button>(area).Single(b =>
                AutomationProperties.GetName(b).StartsWith("Abrir chat · Importar movimientos"));
            if (!Program.Descendants<TextBlock>(incomplete).Any(t => t.Text == "Parcial") ||
                Program.Descendants<TextBlock>(Prompt("Validar movimientos")!).Any(t => t.Text == "Parcial"))
                throw new Exception("El historial incompleto afecta al total del chat, no al dato del prompt individual.");
            Click(ButtonNamed("ZoomSpan"));
            if (ButtonNamed("ZoomSpan").Content is not "Ver período completo" || periods.SelectedPeriod?.Key != "5h")
                throw new Exception("Acercar al tramo debe conservar el período y permitir recuperar la escala original.");
            ExpectPair();
            Click(ButtonNamed("ZoomSpan"));
            foreach (var (width, dark) in new[] { (840, false), (1300, true), (1300, false) })
            {
                ThemeManager.Apply(dark);
                Layout(width);
                var plot = Program.Descendants<FrameworkElement>(area).Single(x => x.Name == "TimelinePlot");
                if (plot.ActualWidth < 160 || !plot.Focusable || !AutomationProperties.GetName(plot).Contains("80 %") ||
                    Prompt("Unificar cobros")!.ActualWidth > area.ActualWidth + 1 ||
                    window.ActivityPanel.ActivityScroll.ScrollableWidth > 0)
                    throw new Exception($"La cronología tiene que poder leerse con teclado a {width}px.");
            }
            Click(ButtonNamed("NextSpan"));
            if (!Shows("Medido") || Prompt("Corregir búsqueda") is null || Prompt("Unificar cobros") != null)
                throw new Exception("El siguiente tramo corresponde a un único prompt medido.");
            Click(Prompt("Corregir búsqueda")!);
            if (!window.Current.PromptDetailOpen || window.Current.SelectedChatFilter != "a" ||
                window.Current.SelectedChatBlock?.Key != "5h" || window.PromptDetailModal.Visibility != Visibility.Visible)
                throw new Exception("El prompt de la cronología debe abrir el inspector en el chat y período correctos.");
            Click(window.ActivityPanel.NavBack);
            if (window.Current.PromptDetailOpen || Prompt("Corregir búsqueda") is null || Prompt("Unificar cobros") != null)
                throw new Exception("Volver desde el chat debe recuperar el mismo tramo sin abrir el inspector.");
            using var input = new HwndSource(new("Tramos de actividad") { WindowStyle = 0 });
            void Press(Key key)
            {
                var plot = Program.Descendants<FrameworkElement>(area).Single(x => x.Name == "TimelinePlot");
                plot.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, input, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
                Layout();
            }
            Press(Key.End);
            if (ButtonNamed("NextSpan").IsEnabled || !Shows("Sin prompts registrados en este tramo.") ||
                Prompt("Corregir búsqueda") != null)
                throw new Exception("Una caída sin chats no debe adjudicarse al prompt más próximo.");
            Press(Key.Home);
            ExpectPair();
            Click(periods.Weeks);
            if (periods.SelectedPeriod?.Key != "week" || periods.Title.Text != "Actividad por chat" ||
                Prompt("Corregir búsqueda") is null || !Shows("2 %"))
                throw new Exception("La cronología semanal debe usar su propio saldo y sus propias mediciones.");
            Click(ButtonNamed("TimelineToggle"));
            if (periods.Title.Text != "Todos los proyectos" || area.UsageHierarchyPanel.Children.Count == 0 ||
                periods.SelectedPeriod?.Key != "week")
                throw new Exception("La vista rápida debe recuperar el directorio sin cambiar el período.");
            ShellChecks.Navigate(window, "OverviewNav");
            Layout();
            var history = window.OverviewPanel.ShortHistory;
            Click(history.Previous);
            Click(history.Previous);
            Click(history.HistoricalLink);
            if (Prompt("Corregir búsqueda") is null || Prompt("Unificar cobros") != null)
                throw new Exception("El detalle de una caída menor debe abrir ese tramo exacto en lugar de la mayor caída.");
            ShellChecks.Navigate(window, "OverviewNav");
            Layout();
            var direct = Program.Descendants<Button>(history).Single(b => b.Name == "OpenLargestDrop");
            if (direct.Visibility != Visibility.Visible || !direct.IsEnabled)
                throw new Exception("La mayor caída debe poder abrirse directamente desde el historial.");
            Click(direct);
            ExpectPair();
            CheckDelayedPrompt(window, cancel: true);
            Click(window.ActivityPanel.NavBack);
            CheckDelayedPrompt(window, cancel: false);
            CheckGroups(window);
            Console.WriteLine("OK · Cronología de chats, caídas, estimaciones y detalle de prompt");
        }
        finally
        {
            ThemeManager.Apply(theme.ActiveThemeId, theme.IsDark);
            window.Close();
        }
    }

    private static void CheckDirectoryPrompt(MainWindow window)
    {
        var area = window.ActivityPanel.AggregateView;
        var state = window.Current;
        var modal = window.PromptDetailModal;
        var previousChat = state.SelectedChatFilter;
        void Click(Button button) => Program.ClickAndLayout(window.WindowChromeBorder, button);
        Click(Program.Descendants<Button>(area).Single(button => AutomationProperties.GetName(button) == "Ver prompt destacado"));
        if (!state.PromptDetailOpen || modal.Summary.DataContext is not PromptInspection { Key: "a2", Five.Text: "3 %" } ||
            modal.PrevPromptBtn.IsEnabled || !modal.NextPromptBtn.IsEnabled)
            throw new Exception("La vista rápida debe abrir el último prompt del período sin salir del directorio.");
        Click(modal.NextPromptBtn);
        if (modal.Summary.DataContext is not PromptInspection { Key: "b1", Five.Text: "≈ 4 %" })
            throw new Exception("El inspector del directorio debe poder recorrer prompts de chats distintos.");
        state.TurnDetail = JsonSerializer.SerializeToElement(new
        {
            reference = "b1", session = "a", kind = "question", sentAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            endedAt = DateTimeOffset.UtcNow, requests = Array.Empty<object>(), promptFullText = "De otro chat"
        });
        state.TurnDetailRevision = state.ChatRevision;
        Click(modal.ToggleDetails);
        if (!modal.Expanded || modal.PromptFullTextBox.Text != "Validar movimientos" || modal.BenchmarkUsePrompt.Visibility == Visibility.Visible ||
            !modal.ModalChatEyebrow.Text.Contains("Importar movimientos") || !modal.TurnDetailStatus.Text.Contains("No se pudo"))
            throw new Exception("Una respuesta de otro chat no puede reemplazar el prompt ni provocar una nueva consulta.");
        state.TurnDetail = JsonSerializer.SerializeToElement(new
        {
            reference = "a2", session = "a", requests = Array.Empty<object>(), promptFullText = "Corregir búsqueda en toda la lista"
        });
        Click(modal.PrevPromptBtn);
        if (modal.PromptFullTextBox.Text != "Corregir búsqueda en toda la lista" || modal.ShortImpact.Text != "3 %")
            throw new Exception("Los datos técnicos tienen que conservar el período y la lectura de la vista rápida.");
        Click(modal.CloseDetailButton);
        state.TurnDetail = default;
        if (state.PromptDetailOpen || state.SelectedChatFilter != previousChat ||
            area.AccountPeriods.SelectedPeriod?.Key != "5h" || area.AccountPeriods.Title.Text != "Todos los proyectos")
            throw new Exception("Cerrar los datos técnicos tiene que volver al directorio original con su período.");
    }

    private static void CheckBoundsAndGaps()
    {
        var start = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(5);
        var turns = new object[] {
            new { reference = "over", at = start.AddMinutes(-1), durationMs = 120_000 },
            new { reference = "one", at = start.AddMinutes(2), durationMs = -1 },
            new { reference = "past", at = start.AddMinutes(-5), durationMs = 120_000 },
            new { reference = "future", at = end, durationMs = 120_000 },
            new { reference = "last", at = end.AddMinutes(-1), durationMs = 120_000 }
        };
        var projects = new[] { new { projectReference = "p", chats = new[] { new { session = "a", items = turns } } } };
        var block = JsonSerializer.SerializeToElement(new { startsAt = start, endsAt = end, resetsAt = end, projects });
        BalancePoint[] readings = [
            new(start, 90, end, false), new(start.AddMinutes(1), 87, end, true),
            new(start.AddMinutes(2), 85, end.AddHours(1), true), new(start.AddMinutes(3), 82, end, true),
            new(start.AddMinutes(15), 70, end, false), new(end, 25, end, true)
        ];
        var data = ChatTimeline.Create(block, false, "p", readings)!;
        var drop = data.Spans.Single(s => s.IsDrop);
        var events = data.Chats.Single().Turns;
        if (drop.Before != 90 || drop.After != 87 || data.Points.Length != 4 || events.Length != 3 ||
            events[0].Start != start || events[2].End != end || events[1].Start != events[1].End ||
            data.Spans.Length != 3 || ChatTimeline.Create(block, false, "other", readings)!.Chats.Length != 0)
            throw new Exception("Se mezclaron reinicios, proyectos o períodos, o se extendió la duración de un prompt.");
        var calendar = JsonSerializer.SerializeToElement(new { startsAt = start, endsAt = end, resetsAt = end,
            hasOfficialWeek = false, directProjects = projects });
        if (ChatTimeline.Create(calendar, true, null, readings) is not { Points.Length: 0, Spans.Length: 3 } ||
            ChatTimeline.Create(block, false, null, []) is not { Points.Length: 0, Spans.Length: 3 })
            throw new Exception("Sin saldo comparable deben quedar disponibles los tramos reales de los prompts.");
    }

    private static void CheckDelayedPrompt(MainWindow window, bool cancel)
    {
        var state = window.Current;
        var root = window.WindowChromeBorder;
        var prompt = Program.Descendants<Button>(window.ActivityPanel.AggregateView)
            .Single(b => AutomationProperties.GetName(b) == "Abrir prompt · Validar movimientos");
        // A session fetch is already in flight. Supply its real index format without a monitor.
        state.PendingSession = "b";
        state.SessionSelectionId = "pending";
        Program.ClickAndLayout(root, prompt);
        if (state.PromptDetailOpen) throw new Exception("Se abrió el prompt de otro chat antes de recibir la sesión.");
        if (cancel)
        {
            ShellChecks.Navigate(window, "OverviewNav");
            ShellChecks.Navigate(window, "ActivityNav");
        }
        var response = JsonSerializer.SerializeToElement(new {
            selectionId = "pending", selectedSession = "b",
            sessions = new[] { new { reference = "b", title = "Importar movimientos", projectReference = "sales" } },
            projects = new[] { new { reference = "sales", name = "Ventas" } },
            turns = new[] { new { reference = "b1", kind = "question", promptPreview = "Validar movimientos" } },
            sessionQuotaHistory = new { blocks = new[] { new { windowId = "5h", active = true,
                @short = new { turns = new[] { new { reference = "b1", status = "shared", estimate = new { pp = 4 } } },
                    questions = new { activities = 1, estimatedPp = 4 } } } } }
        });
        typeof(MainWindow).GetMethod("StoreInteractionIndex", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [state, response, 1L, null]);
        if (cancel)
        {
            if (state.PromptDetailOpen) throw new Exception("Una respuesta demorada volvió a abrir un detalle abandonado.");
            return;
        }
        if (!state.PromptDetailOpen || state.SelectedChatFilter != "b" || state.SelectedChatBlock?.Key != "5h")
            throw new Exception("Se perdió el acceso al prompt al esperar la carga de la sesión.");
    }

    private static void CheckGroups(MainWindow window)
    {
        var states = (Dictionary<ProviderKind, ProviderState>)typeof(MainWindow)
            .GetField("providers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var state = states[ProviderKind.Antigravity];
        state.Detected = state.LatestSucceeded = true;
        state.AccountScope = "second";
        var start = DateTimeOffset.UtcNow.AddHours(-2);
        var reset = start.AddHours(5);
        var pools = new[] { "gemini", "claude_gpt" };
        foreach (var offset in new[] { 0, 3 })
        {
            var windows = pools.Select((pool, index) => new { pool, minutes = 300,
                usedPercent = 20 + index * 40 + offset, resetsAt = reset });
            state.LatestSample = new(start.AddMinutes(offset), JsonSerializer.SerializeToElement(new {
                accountScope = state.AccountScope, quota = new { windows }
            }), false, state.Kind);
            state.Balances.Record(BalanceFrame.From(state.LatestSample));
        }
        var weeks = pools.Select(pool => new { pool, blocks5h = new[] { new { pool, windowId = pool, minutes = 300,
            active = true, startsAt = start, endsAt = reset, resetsAt = reset, projects = new[] { new { project = "Ventas",
                chats = new[] { new { session = pool, title = "Chat " + pool,
                    items = new[] { new { at = start.AddMinutes(1), preview = "Prompt " + pool } } } } } } } } });
        state.CurrentAnalytics = JsonSerializer.SerializeToElement(new {
            periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = weeks } }
        });
        var root = window.WindowChromeBorder;
        ShellChecks.Navigate(window, "OverviewNav");
        window.OverviewPanel.AccountRows.SelectedIndex = 2;
        Program.Layout(root, 840, 600);
        var direct = Program.Descendants<Button>(window.OverviewPanel.ShortHistory).Single(b => b.Name == "OpenLargestDrop");
        Program.ClickAndLayout(root, direct);
        bool Shows(string value) => Program.Descendants<TextBlock>(window.ActivityPanel.AggregateView).Any(t => t.Text == value);
        if (!Shows("37 %") || !Shows("Chat claude_gpt") || Shows("Chat gemini"))
            throw new Exception("La caída del grupo alternativo abrió la cronología de otro grupo.");
        window.ActivityPanel.PoolPicker.SelectedIndex = 0;
        Program.Layout(root, 840, 600);
        if (!Shows("77 %") || !Shows("Chat gemini") || Shows("Chat claude_gpt"))
            throw new Exception("La cronología mezcló los grupos al cambiar la selección de cuota.");
    }

    private static void Populate(MainWindow window)
    {
        var state = window.Current;
        state.Detected = state.LatestSucceeded = true;
        state.AccountScope = "demo";
        var now = DateTimeOffset.UtcNow.AddMinutes(-1);
        var reset = now.AddHours(1);
        var weekReset = now.AddDays(4);
        var periods = new[] { (-18, 20, 45), (-16, 32, 46), (-15, 32, 46),
            (-14, 35, 48), (-11, 35, 48), (-10, 36, 49) };
        foreach (var (offset, hours, week) in periods)
        {
            state.LatestSample = new(now.AddMinutes(offset), JsonSerializer.SerializeToElement(new
            {
                accountScope = "demo", quota = new { plan = "plus", windows = new[] {
                    new { pool = "codex", minutes = 300, usedPercent = hours, resetsAt = reset },
                    new { pool = "codex", minutes = 10080, usedPercent = week, resetsAt = weekReset }
                } }
            }), false, state.Kind);
            state.Balances.Record(BalanceFrame.From(state.LatestSample));
        }
        var end = now.AddSeconds(-890);
        var projects = new[] { new
        {
            project = "Ventas", projectReference = "sales", drop5h = 3, estimated5hPp = 12, dropWeek = 2,
            chats = new object[]
            {
                new { session = "a", title = "Panel de cobros", drop5h = 3, estimated5hPp = 8, dropWeek = 2,
                    items = new object[] {
                        new { reference = "a1", preview = "Unificar cobros", at = now.AddSeconds(-1070), model = "Uno",
                            durationMs = 90000, status5h = "shared", drop5h = 12, estimated5hPp = 8,
                            statusWeek = "shared", estimatedWeekPp = .7 },
                        new { reference = "a2", preview = "Corregir búsqueda", at = end, model = "Dos",
                            durationMs = 30000, status5h = "observed", drop5h = 3, statusWeek = "observed", dropWeek = 2 }
                    } },
                new { session = "b", title = "Importar movimientos", estimated5hPp = 4, items = new[] {
                    new { reference = "b1", preview = "Validar movimientos", at = now.AddSeconds(-1060), model = "Claude Sonnet", effort = "high",
                        durationMs = 60000, status5h = "shared", estimated5hPp = 4, statusWeek = "shared", estimatedWeekPp = .3 }
                } }
            }
        } };
        var block = new { pool = "codex", minutes = 300, windowId = "5h", startsAt = reset.AddHours(-5),
            endsAt = reset, resetsAt = reset, active = true, usedPct = 36, projects };
        var weekRow = new { pool = "codex", minutes = 10080, windowId = "week", startsAt = weekReset.AddDays(-7),
            endsAt = weekReset, resetsAt = weekReset, active = true, hasOfficialWeek = true, usedPct = 49,
            weeklyProjects = projects, blocks5h = new[] { block } };
        state.AvailableSessions = [new("a", "Panel de cobros", end, false, "sales", false),
            new("b", "Importar movimientos", end, true, "sales", false)];
        state.AvailableProjects = [new("*", "Todos"), new("sales", "Ventas", "Ventas")];
        state.CurrentAnalytics = JsonSerializer.SerializeToElement(new {
            periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = new[] { weekRow } } }
        });
        state.CurrentInteractions = JsonSerializer.SerializeToElement(new
        {
            selectedSession = "a", projects = new[] { new { reference = "sales", name = "Ventas" } },
            turns = new[] { new { reference = "a2", kind = "question", sentAt = end, promptPreview = "Corregir búsqueda" } },
            sessionQuotaHistory = new { blocks = new[] { new { block.windowId, block.startsAt, block.endsAt, active = true,
                @short = new { turns = new[] { new { reference = "a2", status = "observed", deltaPp = 3 } },
                    questions = new { activities = 1, measured = 1, deltaPp = 3 } } } } }
        });
    }
}

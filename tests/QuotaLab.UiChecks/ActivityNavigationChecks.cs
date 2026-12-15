using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Activity;

internal static class ActivityNavigationChecks
{
    internal static void Run()
    {
        // Use real routed events without showing the shell or starting a monitor.
        var window = new MainWindow();
        try
        {
            var state = window.Current;
            var view = window.ActivityPanel;
            var aggregate = view.AggregateView;
            var tree = window.ProjectExplorer;
            bool Active(string id) => tree.ExplorerTreePanel.Items.OfType<ExplorerRow>().SingleOrDefault(r => r.Active)?.Reference == id;
            Button TreeButton(string key, string name = "Open") => Buttons(tree.ExplorerTreePanel)
                .Single(b => b.Name == name && b.DataContext is ExplorerRow row && row.Reference == key);
            var chat = view.SingleChatView;
            var time = new DateTimeOffset(2026, 12, 7, 11, 0, 0, TimeSpan.Zero);
            var activity = new[]
            {
                ("a", "Optimizar búsquedas", "Compará los tiempos de respuesta", 8, 2),
                ("b", "Reintentos de pago", "Revisá el manejo de errores en los reintentos", 5, 1),
                ("c", "Exportar reportes", "Separá los resultados por fecha", 2, 0)
            };
            var skills = new[] { new { name = "pruebas-primero", at = time.AddMinutes(53), origin = "manual", evidence = "injected" } };
            var projects = new[] { new
            {
                project = "Demo", projectReference = "p", drop5h = 15, dropWeek = 3,
                chats = activity.Select(a => new
                {
                    session = a.Item1, title = a.Item2, drop5h = a.Item4, dropWeek = a.Item5,
                    items = new[] { new { reference = "t1", preview = a.Item3, at = time.AddMinutes(60 - a.Item4),
                        model = "Modelo de prueba", effort = "high", drop5h = a.Item4, dropWeek = a.Item5,
                        status5h = "observed", statusWeek = "observed", skills = a.Item1 == "a" ? skills : [] } }
                })
            }};
            var blocks = Enumerable.Range(0, 4).Select(i => new
            {
                windowId = $"w{i}", startsAt = time.AddHours(5 * i), endsAt = time.AddHours(5 * (i + 1)),
                active = i == 3, usedPct = 20 + i * 8, projects, exactPp = 15
            }).ToArray();
            var week = new
            {
                windowId = "wk", startsAt = time, endsAt = time.AddDays(7), hasOfficialWeek = true,
                usedPct = 38, active = true, weeklyProjects = projects, blocks5h = blocks
            };
            state.Detected = true;
            state.LatestSucceeded = true;
            state.LatestSample = new(DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(new
            {
                quota = new { windows = new[] { new { minutes = 300, usedPercent = 44 }, new { minutes = 10080, usedPercent = 38 } } }
            }), false, state.Kind);
            state.AvailableProjects = [new("*", "Todos"), new("p", "Demo", "Demo")];
            state.AvailableSessions = activity.Select(a => new SessionOption(a.Item1, a.Item2, time, false, "p", false)).ToArray();
            state.ExpandedProjects.Add("p");
            state.CurrentAnalytics = JsonSerializer.SerializeToElement(new
            {
                periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = new[] { week } } }
            });
            var slice = new { reference = "t1", status = "observed", deltaPp = 8 };
            state.CurrentInteractions = JsonSerializer.SerializeToElement(new
            {
                selectedSession = "a",
                projects = new[] { new { reference = "p", name = "Demo" } },
                turns = new object[] { new { reference = "t1", kind = "question", configuredModels = new[] { "Modelo de prueba" }, reasoningEfforts = new[] { "high" }, observedRequests = 8, durationMs = 225000, sentAt = time.AddMinutes(52), promptPreview = activity[0].Item3,
                    skills },
                                new { reference = "t2", kind = "question", configuredModels = new[] { "Modelo de prueba" }, reasoningEfforts = new[] { "low" }, observedRequests = 1, durationMs = 15000, sentAt = time.AddHours(16), promptPreview = "Otro turno" },
                                new { reference = "auto", kind = "automatic", configuredModels = new[] { "Modelo de prueba" }, reasoningEfforts = new[] { "high" }, observedRequests = 1, durationMs = 5000, sentAt = time.AddMinutes(51), promptPreview = "Fondo" } },
                sessionPeriods = new Dictionary<string, object> { ["30d"] = new { } },
                sessionQuotaHistory = new
                {
                    weeks = new[] { new { week.windowId, week.startsAt, week.endsAt, turns = new[] { slice }, questions = new { activities = 1, deltaPp = 2 } } },
                    blocks = new[] { new { blocks[0].windowId, blocks[0].startsAt, blocks[0].endsAt,
                        @short = new { turns = new[] { slice }, questions = new { activities = 1, measured = 1, deltaPp = 8, usedPct = 20 } },
                        weekly = new[] { new { turns = new[] { new { reference = "t1", status = "observed", deltaPp = 2 } } } } } }
                }
            });
            void Layout(double width = 1430, double height = 850)
            {
                var shell = window.WindowChromeBorder;
                shell.Measure(new Size(width, height));
                shell.Arrange(new Rect(0, 0, width, height));
                shell.UpdateLayout();
            }
            void Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
            }
            Button Find(string label) => Buttons(aggregate.UsageHierarchyPanel)
                .Single(b => AutomationProperties.GetName(b).StartsWith(label, StringComparison.Ordinal));
            bool ProjectPeriodSelected(string key) =>
                aggregate.AccountPeriods.Visibility == Visibility.Visible &&
                view.ScopeHeading.Visibility == Visibility.Collapsed && aggregate.AccountPeriods.Title.Text == "Demo" &&
                aggregate.AccountPeriods.VisiblePeriods.Single(p => p.Key == key).Value == 15 &&
                aggregate.AccountPeriods.PeriodButtons.Any(b => Equals(b.Tag, key) && AutomationProperties.GetName(b).Contains("Seleccionado"));
            if (tree.Visibility != Visibility.Collapsed || window.AgentNavigation.Visibility != Visibility.Collapsed)
                throw new Exception("Resumen muestra el directorio o los agentes de Chats.");
            ShellChecks.Navigate(window, "ActivityNav");
            Layout();
            if (window.WorkspaceSidebar.IsAncestorOf(tree) || tree.SearchField.Visibility != Visibility.Visible ||
                window.AgentNavigation.Visibility != Visibility.Visible || tree.FindName("CollapseProjects") != null)
                throw new Exception("Chats debe mostrar los agentes y su directorio con búsqueda, con un solo control para plegar la barra principal.");
            Layout(window.MinWidth, window.MinHeight);
            if (tree.ActualWidth < 175 || view.ReadingArea.ActualWidth < 400 || window.TitleBar.Location.ActualWidth < 80)
                throw new Exception("En la ventana mínima deben caber el directorio, la ubicación y el contenido de Chats.");
            Layout();
            if (tree.Visibility != Visibility.Visible || tree.HasQuery || !Active("*") ||
                tree.ExplorerTreePanel.ActualWidth < 160 || view.FindName("PathBar") != null ||
                view.ScopeHeading.Visibility != Visibility.Collapsed)
                throw new Exception("Al entrar a Chats, el directorio debe mostrar la raíz seleccionada.");
            if (aggregate.AccountPeriods.VisiblePeriods.First().Key != "w3" || view.NavBack.IsEnabled || view.NavUp.IsEnabled)
                throw new Exception("Actividad debe comenzar en la ventana más reciente.");
            var ribbon = aggregate.AccountPeriods;
            bool ShowsTotal(string total) => Program.Descendants<TextBlock>(ribbon.Budget).Any(t => t.Text == total);
            if (!ShowsTotal("44 %") || !Program.Descendants<TextBlock>(ribbon.Totals).Any(t => t.Text == "Tokens"))
                throw new Exception("Falta el consumo de la cuenta o el resumen de la ventana.");
            Click(aggregate.AccountPeriods.PeriodButtons.Single(b => Equals(b.Tag, "w0")));
            if (!ShowsTotal("20 %")) throw new Exception("El anillo no siguió la selección histórica.");
            Click(Find("Filtrar por pruebas-primero"));
            if (!ShowsTotal("20 %") || !Descendants<TextBlock>(Find("Abrir proyecto Demo")).Any(t => t.Text == "8 %"))
                throw new Exception("El filtro debe restringir la cuota de la fila sin cambiar el anillo de la cuenta.");
            Click(Find("Abrir proyecto Demo"));
            if (Find("Abrir chat ") != Find("Abrir chat Optimizar"))
                throw new Exception("La skill no llegó al proyecto.");
            Click(Find("Quitar filtro de skill"));
            if (!ShowsTotal("Del proyecto") || !ShowsTotal("15 %") || !ShowsTotal("5 %") ||
                !Program.Descendants<TextBlock>(ribbon.Totals).Any(t => t.Text == "3"))
                throw new Exception("El anillo debe separar los 15 puntos del proyecto de los otros 5 de la cuenta.");
            if (state.SelectedProject != "p" || !view.NavUp.IsEnabled || !view.NavBack.IsEnabled ||
                view.PathProject.Text != "Demo" || !Active("p") ||
                !ProjectPeriodSelected("w0"))
                throw new Exception("El directorio no conservó el período al entrar al proyecto.");
            Click(Find("Filtrar por pruebas-primero"));
            Click(aggregate.AccountPeriods.Weeks);
            if (!Descendants<TextBlock>(Find("Abrir chat ")).Any(t => t.Text == "2 %"))
                throw new Exception("El filtro del proyecto debe seguir la skill si también se usó en la semana.");
            Click(Find("Quitar filtro de skill"));
            if (aggregate.AccountPeriods.VisiblePeriods.Single().Value != 3 || !Active("p") ||
                !ShowsTotal("3 %") || !ShowsTotal("35 %") || !ShowsTotal("62 %"))
                throw new Exception("La semana del proyecto usó la cuota de la cuenta o perdió el proyecto.");
            Click(aggregate.AccountPeriods.Hours);
            Click(aggregate.AccountPeriods.PeriodButtons.Single(b => Equals(b.Tag, "w0")));
            Click(aggregate.AccountPeriods.ParentProject);
            Click(view.NavBack);
            if (state.SelectedProject != "p" || !view.NavForward.IsEnabled)
                throw new Exception("Atrás perdió el proyecto visitado.");
            Click(view.NavForward);
            if (state.SelectedProject != "*" || view.NavForward.IsEnabled)
                throw new Exception("Adelante no volvió a todos los proyectos.");
            if (!Active("*")) throw new Exception("Falta señalar la raíz actual.");
            Click(Find("Abrir proyecto Demo"));
            Click(Find("Filtrar por pruebas-primero"));
            Click(Find("Ordenar por mayor uso"));
            Click(Find("Abrir chat Optimizar"));
            if (chat.ClearSkill.Visibility != Visibility.Visible || chat.SkillFilterName.Text != "pruebas-primero")
                throw new Exception("La skill del proyecto no llegó al chat.");
            Click(chat.ClearSkill);
            Click(view.NavBack);
            if (Find("Abrir chat ") != Find("Abrir chat Optimizar"))
                throw new Exception("Atrás perdió el filtro propio del proyecto.");
            Click(view.NavForward);
            if (chat.ClearSkill.Visibility != Visibility.Collapsed)
                throw new Exception("Adelante restauró un filtro que ya se había quitado del chat.");
            void CheckChat()
            {
                if (state.SelectedChatBlock?.Key != "w0" || chat.InteractionsGrid.Items.Count != 1 ||
                    chat.InteractionsGrid.Items[0] is not InteractionRow { Key: "t1", ShortQuota.Value: 8, WeeklyQuota.Value: 2 } ||
                    chat.Visibility != Visibility.Visible || aggregate.Visibility != Visibility.Collapsed ||
                    tree.HasQuery || ChatPeriods().Title.Text != activity[0].Item2 || !Active("a"))
                    throw new Exception("Al entrar al chat se perdió la ventana, la fila, el origen o una de las dos cuotas.");
            }
            CheckChat();
            ActivityPeriodRibbon ChatPeriods() => Descendants<ActivityPeriodRibbon>(chat).Single();
            bool ChatText(string label) => Descendants<TextBlock>(chat).Any(t => t.Text == label);
            if (view.ScopeHeading.Visibility != Visibility.Collapsed ||
                ChatPeriods().Title.Text != activity[0].Item2 || !ChatText("Modelos y esfuerzo") ||
                !ChatText("3 min 45 s") || !ChatText("8 %") || !ChatText("1 prompt"))
                throw new Exception("El chat debe reunir sus períodos, prompts, duración y modelos en una misma vista.");
            Click(TreeButton("p", "Caret"));
            if (!Active("p") || state.SelectedChatFilter != "a" || tree.ExplorerTreePanel.Items.OfType<ExplorerRow>().Any(r => r.IsChat))
                throw new Exception("Al plegar el chat actual se perdió la ubicación o se abrió otro ámbito.");
            Click(TreeButton("p", "Caret"));
            CheckChat();
            Click(TreeButton("b", "Pin"));
            if (tree.ExplorerTreePanel.Items.OfType<ExplorerRow>().First(r => r.IsChat) is not { Reference: "b", Pinned: true })
                throw new Exception("Fijar un chat no lo llevó al comienzo de la carpeta.");
            Click(TreeButton("b", "Pin"));
            CheckChat();
            tree.ExplorerSearchBox.Text = "Optimizar";
            Click(Buttons(tree).Single(b => AutomationProperties.GetName(b) == "Limpiar búsqueda"));
            if (tree.HasQuery || !Active("a")) throw new Exception("Limpiar la búsqueda ocultó el chat activo.");
            if (ChatPeriods().PeriodButtons.Single(b => Equals(b.Tag, "w0")).ToolTip is not string hint ||
                !hint.Contains("Semanal · 2 %"))
                throw new Exception("El período perdió la baja semanal de los prompts de un chat con historial antiguo.");
            var chatPeriods = ChatPeriods().VisiblePeriods;
            if (chatPeriods.Count != 4 || !chatPeriods.First().Current || chatPeriods.First().ValueLabel != "Sin actividad")
                throw new Exception("Las ventanas sin actividad deben conservar su posición y distinguirse de un cero.");
            chat.InteractionsGrid.SelectedIndex = 0;
            Layout();
            if (state.PromptDetailOpen) throw new Exception("El refresco o la selección abrió el detalle.");
            ChatOptionsChecks.ClickRow(chat.InteractionsGrid, 0);
            Layout();
            if (state.PromptDetailOpen || chat.InspectedKey != "t1" || chat.Inspector.Visibility != Visibility.Visible)
                throw new Exception("Un clic debe abrir el inspector en la lista.");
            if (!Descendants<TextBlock>(chat.Inspector).Any(t => t.Text == "pruebas-primero") ||
                !Descendants<TextBlock>(chat.Inspector).Any(t => t.Text == "Por vos"))
                throw new Exception("El inspector debe mostrar la skill y el origen.");
            if (chat.Inspector.FiveAmount.Text != "8 %" || chat.Inspector.WeekAmount.Text != "2 %" ||
                chat.ApiTotal.Text != "—" || chat.Inspector.Cost.Text != "—")
                throw new Exception("El inspector mezcló ventanas o inventó un importe sin tarifa.");
            Click(chat.Inspector.FullDetail);
            Layout();
            if (!state.PromptDetailOpen || window.PromptDetailModal.Visibility != Visibility.Visible ||
                window.PromptDetailModal.FindName("OpenChatBtn") is not null)
                throw new Exception("El inspector perdió el acceso al detalle técnico.");
            var detail = window.PromptDetailModal;
            detail.TokenTab.IsSelected = true;
            Layout();
            if (!detail.TokenTab.IsSelected || detail.DurationValue.Text != "3 min 45 s" ||
                detail.CallsValue.Text != "8" ||
                detail.ContextValue.Text != "—" || detail.CacheReuseValue.Text != "—" ||
                detail.InteractionApiCost.Text != "Equivalente API · —")
                throw new Exception($"Datos técnicos perdió las mediciones del turno o mostró un cero sin respaldo. " +
                    $"Duración {detail.DurationValue.Text}, llamadas {detail.CallsValue.Text}, contexto {detail.ContextValue.Text}, " +
                    $"reutilización {detail.CacheReuseValue.Text}, {detail.InteractionApiCost.Text}.");
            Click(window.PromptDetailModal.CloseDetailButton);
            if (state.PromptDetailOpen) throw new Exception("El detalle quedó abierto después de cerrarlo.");
            Click(ChatPeriods().Weeks);
            if (state.SelectedChatBlock?.Key != "wk" || chat.InspectedKey != "t1")
                throw new Exception("No se conservó el período del prompt inspeccionado al pasar a semanal.");
            Click(chat.HistoryButton);
            if (state.SelectedChatBlock is not null || chat.InteractionsGrid.Items.Count != 2)
                throw new Exception("Todo el historial debe mostrar los turnos de todas las ventanas.");
            if (ChatPeriods().Rail.Visibility != Visibility.Collapsed || !ChatText("Modelo de prueba · Bajo") || !ChatText("Modelo de prueba · Alto"))
                throw new Exception("El historial del chat debe incluir los modelos de todos sus prompts.");
            Click(Buttons(chat).Single(b => AutomationProperties.GetName(b).StartsWith("Filtrar por pruebas-primero")));
            if (chat.InteractionsGrid.Items.Count != 1 || !ChatText("Modelo de prueba · Bajo") ||
                !ChatText("Modelo de prueba · Alto"))
                throw new Exception("Elegir una skill solo debe filtrar los prompts.");
            Click(Buttons(chat).Single(b => AutomationProperties.GetName(b) == "Quitar filtro de skill"));
            if (chat.InteractionsGrid.Items.Count != 2)
                throw new Exception("Quitar el filtro de skill no restauró el historial.");
            Click(Buttons(chat).Single(b => AutomationProperties.GetName(b).StartsWith("Filtrar por pruebas-primero")));
            Click(ChatPeriods().Hours);
            if (state.SelectedChatBlock is not null || chat.InteractionsGrid.Items.Count != 2 || chat.ClearSkill.Visibility != Visibility.Collapsed)
                throw new Exception("Cambiar de escala debe conservar el historial y quitar la selección de skill.");
            Click(chat.HistoryButton);
            CheckChat();
            chat.SearchBox.Text = "ningún resultado";
            Click(chat.HistoryButton);
            if (chat.InteractionsGrid.Items.Count != 0 || !ChatText("Modelo de prueba · Bajo") || !ChatText("Modelo de prueba · Alto") || !Descendants<TextBlock>(chat.ChatModels).Any(t => t.Text.StartsWith("Todo el historial")))
                throw new Exception("La búsqueda de prompts alteró la tabla de modelos del historial.");
            chat.CloseSearch();
            Click(ChatPeriods().Weeks);
            Click(chat.HistoryButton);
            if (state.SelectedChatBlock?.Key != "wk" || chat.InteractionsGrid.Items.Count != 1 || ChatText("Modelo de prueba · Bajo"))
                throw new Exception("Volver del historial no recuperó el período y sus modelos.");
            Click(chat.HistoryButton);
            Click(view.NavBack);
            if (state.SelectedChatFilter != "*" || state.SelectedProject != "p" ||
                !Descendants<TextBlock>(Find("Ordenar por mayor uso")).Any(t => t.Text == "Cuota 5 h ↓") ||
                !ProjectPeriodSelected("w0"))
                throw new Exception("Volver debe restaurar el ámbito, la unidad, el orden y la ventana.");
            Click(view.NavForward);
            if (state.SelectedChatFilter != "a" || state.SelectedChatBlock != null || chat.InteractionsGrid.Items.Count != 2)
                throw new Exception("Adelante perdió la consulta al historial del chat.");
            Click(view.NavBack);
            Click(view.NavUp);
            using var keySource = new System.Windows.Interop.HwndSource(new("Prueba de navegación") { WindowStyle = 0 });
            void SearchKey(Key key)
            {
                tree.ExplorerSearchBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Layout();
            }
            var initialWidth = view.ReadingArea.ActualWidth;
            Click(window.SidebarToggle);
            var glyph = Descendants<System.Windows.Shapes.Path>(window.ActivityNav).Single();
            if (window.WorkspaceSidebar.Visibility != Visibility.Visible || tree.Visibility != Visibility.Visible ||
                view.ReadingArea.ActualWidth <= initialWidth ||
                Descendants<TextBlock>(window.ActivityNav).Any(label => label.Visibility == Visibility.Visible) ||
                glyph.ActualWidth < 15 || !Equals(glyph.Stroke, window.FindResource("AccentPrimary")))
                throw new Exception("La barra plegada debe liberar espacio y conservar el icono de Chats seleccionado con el acento de la paleta.");
            var reopened = new MainWindow();
            try
            {
                if (reopened.ProjectExplorer.Visibility != Visibility.Collapsed || !reopened.IsSidebarCompact)
                    throw new Exception("Resumen debe respetar la preferencia de la barra principal y usar todo el espacio restante al iniciar.");
                ShellChecks.Navigate(reopened, "ActivityNav");
                if (reopened.ProjectExplorer.Visibility != Visibility.Visible || reopened.AgentNavigation.Visibility != Visibility.Collapsed)
                    throw new Exception("Chats debe abrir su directorio también con la barra compacta y sin agentes detectados.");
            }
            finally { reopened.Close(); }
            Click(window.SidebarToggle);
            Click(TreeButton("p", "Caret"));
            if (tree.ExplorerTreePanel.Items.OfType<ExplorerRow>().Any(r => r.IsChat))
                throw new Exception("Al plegar un proyecto quedaron chats sueltos.");
            if (tree.SearchField.Visibility != Visibility.Visible || Math.Abs(view.ReadingArea.ActualWidth - initialWidth) > 1)
                throw new Exception("Al abrir el directorio debe volver a quedar disponible el buscador.");
            tree.ExplorerSearchBox.Text = "inexistente";
            SearchKey(Key.Enter);
            if (!tree.HasQuery || tree.NoProjectMatches.Visibility != Visibility.Visible)
                throw new Exception("Una consulta sin coincidencias abrió otra ubicación.");
            tree.ExplorerSearchBox.Text = "Optimizar";
            SearchKey(Key.Down);
            if (tree.ExplorerTreePanel.SelectedItem is not ExplorerRow { Reference: "a" })
                throw new Exception("La flecha debe ubicar el resultado, aunque el proyecto tenga otro nombre.");
            SearchKey(Key.Enter);
            CheckChat();
            Click(view.NavBack);
            if (tree.HasQuery ||
                !tree.ExplorerTreePanel.Items.OfType<ExplorerRow>().Any(row => row.Reference == "b"))
                throw new Exception("Abrir un resultado dejó el árbol filtrado.");
            tree.ExplorerSearchBox.Text = "Exportar";
            SearchKey(Key.Down);
            SearchKey(Key.Escape);
            if (tree.HasQuery || tree.SearchField.Visibility != Visibility.Visible || !Active("*"))
                throw new Exception("Esc debe limpiar la búsqueda y recuperar el árbol.");
            Click(TreeButton("a"));
            CheckChat();
            Click(view.NavBack);
            Click(aggregate.AccountPeriods.PeriodButtons.Single(b => Equals(b.Tag, "w3")));
            Click(Find("Abrir proyecto Demo"));
            Click(Find("Abrir chat Optimizar"));
            if (state.SelectedChatBlock?.Key != "w3" || chat.InteractionsGrid.Items.Count != 0)
                throw new Exception("Una ventana sin coincidencia mostró turnos de otro período.");
            if (ChatText("Modelos y esfuerzo")) throw new Exception("Una ventana vacía heredó los modelos del chat anterior.");
            Click(ChatPeriods().PeriodButtons.Last());
            CheckChat();
            Click(chat.FindPrompt);
            chat.SearchBox.Text = "Compará";
            Click(ChatPeriods().ParentProject);
            if (state.SelectedProject != "p" || state.SelectedChatFilter != "*" ||
                !ProjectPeriodSelected("w0"))
                throw new Exception("Al subir al proyecto se perdió la ventana histórica elegida dentro del chat.");
            if (view.NavForward.IsEnabled) throw new Exception("Una ruta nueva debe descartar la rama de avance.");
            Click(view.NavBack);
            CheckChat();
            if (chat.SearchBox.Text != "Compará") throw new Exception("Atrás perdió la búsqueda del chat.");
            chat.SearchBox.Clear();
            state.PromptsPager.PageSize = 1;
            Click(chat.HistoryButton);
            if (chat.InteractionsGrid.Items.Count != 1 || !ChatText("Modelo de prueba · Bajo") || !ChatText("Modelo de prueba · Alto"))
                throw new Exception("La página de prompts limitó el desglose de modelos del historial.");
            ChatOptionsChecks.ClickRow(chat.InteractionsGrid, 0);
            Layout();
            Click(chat.Inspector.Next);
            Layout();
            if (chat.InspectedKey != "t1" || state.PromptsPager.Page != 1 || state.PromptDetailOpen)
                throw new Exception("El inspector no avanzó al otro prompt al cruzar una página.");
            Click(chat.Inspector.Previous);
            Layout();
            Click(chat.Inspector.FullDetail);
            Layout();
            Click(window.PromptDetailModal.NextPromptBtn);
            if (!state.PromptDetailOpen || state.PromptsPager.Page != 1 ||
                chat.InteractionsGrid.SelectedItem is not InteractionRow { Key: "t1" })
                throw new Exception("El detalle se desincronizó al avanzar a la página siguiente.");
            Click(window.PromptDetailModal.PrevPromptBtn);
            if (state.PromptsPager.Page != 0 || chat.InteractionsGrid.SelectedItem is not InteractionRow { Key: "t2" })
                throw new Exception("El detalle no recuperó la página anterior.");
            Click(window.PromptDetailModal.CloseDetailButton);
            Click(view.NavUp);
            if (state.SelectedProject != "p" || state.SelectedChatFilter != "*" || !view.NavUp.IsEnabled)
                throw new Exception("Subir debe navegar al proyecto incluso si el chat se abrió desde todos.");
            Click(TreeButton("*"));
            if (state.SelectedProject != "*" || view.NavUp.IsEnabled) throw new Exception("La raíz dejó el proyecto activo.");
            Click(TreeButton("a"));
            Click(window.ActivityNav);
            if (state.SelectedChatFilter != "a") throw new Exception("Volver a pulsar Chats hizo retroceder la navegación.");
            var chatWidth = window.WorkspaceHost.ActualWidth;
            var directoryWidth = tree.ActualWidth;
            foreach (var destination in new[] { window.OverviewNav, window.BenchmarksNav })
            {
                tree.ExplorerSearchBox.Text = "Demo";
                Click(destination);
                if (tree.Visibility != Visibility.Collapsed || window.AgentNavigation.Visibility != Visibility.Collapsed ||
                    tree.HasQuery || Math.Abs(window.WorkspaceHost.ActualWidth - chatWidth - directoryWidth) > 1)
                    throw new Exception($"{destination.Content} debe recuperar todo el ancho del directorio.");
                if (destination == window.BenchmarksNav)
                {
                    typeof(MainWindow).GetMethod("FindActivityProject", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                    Layout();
                }
                else Click(window.ActivityNav);
                if (view.Visibility != Visibility.Visible || tree.Visibility != Visibility.Visible || !Active("a") ||
                    window.AgentNavigation.Visibility != Visibility.Visible || state.SelectedChatFilter != "a" || state.SelectedProject != "p")
                    throw new Exception("Al volver a Chats por la barra o el buscador deben recuperarse los agentes, el proyecto y el chat.");
            }
            if (window.TitleBar.FindName("Location") is not TextBlock location ||
                !location.Text.Contains("Chats") || !location.Text.Contains("Demo") || !location.Text.Contains(activity[0].Item2))
                throw new Exception("La cabecera debe identificar la sección, el proyecto y el chat.");
            Click(TreeButton("p"));
            if (window.ActivityPanel.Visibility != Visibility.Visible || state.SelectedProject != "p" || !Active("p"))
                throw new Exception("Elegir un proyecto debe abrir su actividad y marcarlo en el directorio.");

            Click(TreeButton("a"));
            CheckAgentDirectory(window, Click);
        }
        finally { window.Close(); }
        Console.WriteLine("OK · Navegación por período, árbol de proyectos, historial y detalle del prompt");
    }

    private static IEnumerable<Button> Buttons(DependencyObject node) => Descendants<Button>(node);

    private static void CheckAgentDirectory(MainWindow window, Action<Button> click)
    {
        // Supply the result of discovery without starting local agents or reading their accounts.
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var states = (Dictionary<ProviderKind, ProviderState>)typeof(MainWindow).GetField("providers", fields)!.GetValue(window)!;
        var apply = typeof(MainWindow).GetMethod("ApplyProviderAvailability", fields)!;
        var nav = window.AgentNavigation;
        var tree = window.ProjectExplorer.ExplorerTreePanel;
        apply.Invoke(window, null);
        if (!window.WorkspaceSidebar.IsAncestorOf(nav) || nav.Codex.Visibility != Visibility.Visible ||
            nav.Antigravity.Visibility != Visibility.Collapsed || nav.Claude.Visibility != Visibility.Collapsed)
            throw new Exception("La navegación debe ofrecer solamente los agentes detectados, incluso si hay uno solo.");

        foreach (var kind in new[] { ProviderKind.Antigravity, ProviderKind.ClaudeCode })
        {
            var state = states[kind];
            state.Detected = true;
            state.AvailableProjects = [new("*", "Todos"), new("p", kind.DisplayName(), kind.DisplayName())];
            state.AvailableSessions = [new SessionOption("a", $"Chat de {kind.DisplayName()}", null, false, "p", false)];
            if (kind == ProviderKind.ClaudeCode)
            {
                var item = new { reference = "a1", skills = new[] { new { name = "revisar-codigo", origin = "agent", at = DateTimeOffset.UtcNow } } };
                var project = new { projectReference = "p", chats = new[] { new { session = "a", items = new[] { item } } } };
                var calendar = new { hasOfficialWeek = false, directProjects = new[] { project } };
                state.CurrentAnalytics = JsonSerializer.SerializeToElement(new {
                    periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = new[] { calendar } } }
                });
            }
        }
        apply.Invoke(window, null);
        foreach (var destination in new[] { window.OverviewNav, window.BenchmarksNav })
        {
            click(destination);
            apply.Invoke(window, null);
            if (nav.Visibility != Visibility.Collapsed || window.ProjectExplorer.Visibility != Visibility.Collapsed)
                throw new Exception($"Una detección de agentes en segundo plano volvió a mostrar el directorio o los agentes en {destination.Content}.");
        }
        click(window.ActivityNav);
        if (nav.Visibility != Visibility.Visible || window.ProjectExplorer.Visibility != Visibility.Visible)
            throw new Exception("Volver a Chats debe mostrar los agentes detectados y su directorio.");
        window.ProjectExplorer.ExplorerSearchBox.Text = "Optimizar";
        foreach (var kind in new[] { ProviderKind.Antigravity, ProviderKind.ClaudeCode })
        {
            var agent = nav.For(kind.Tag()).Button;
            click(agent);
            if (agent.Visibility != Visibility.Visible || window.Current.Kind != kind || window.ProjectExplorer.HasQuery ||
                !System.Windows.Controls.Primitives.Selector.GetIsSelected(agent) || window.Current.SelectedProject != "*" ||
                !tree.Items.OfType<ExplorerRow>().Any(r => r.Kind == "project" && r.Label == kind.DisplayName()) ||
                tree.Items.OfType<ExplorerRow>().Any(r => r.Label == "Demo"))
                throw new Exception($"Cambiar a {kind.DisplayName()} debe mostrar su propio directorio.");
            var body = window.ActivityPanel.AggregateView.UsageHierarchyPanel;
            if (kind == ProviderKind.ClaudeCode)
                click(Buttons(body).Single(b => AutomationProperties.GetName(b).StartsWith("Filtrar por revisar-codigo")));
            click(Buttons(tree).Single(b => b.Name == "Open" && b.DataContext is ExplorerRow { Kind: "project", Reference: "p" }));
            if (kind == ProviderKind.ClaudeCode)
                click(Buttons(body).Single(b => AutomationProperties.GetName(b) == "Quitar filtro de skill"));
        }
        click(nav.Antigravity);
        if (window.Current.SelectedProject != "p" || !window.TitleBar.LocationScope.Text.Contains("Antigravity"))
            throw new Exception("Volver a Antigravity perdió el proyecto seleccionado.");
        click(nav.Codex);
        if (window.Current.SelectedChatFilter != "a" || !window.TitleBar.LocationScope.Text.Contains("Optimizar búsquedas") ||
            !tree.Items.OfType<ExplorerRow>().Any(r => r.IsChat && r.Active && r.Reference == "a"))
            throw new Exception("Al volver a Codex deben coincidir el chat, la cabecera y la selección del árbol.");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject node) where T : DependencyObject
    {
        if (node is T child) yield return child;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var descendant in Descendants<T>(VisualTreeHelper.GetChild(node, i))) yield return descendant;
    }
}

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
using QuotaLab.Presentation.Shared;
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
                    endedAt = time.AddMinutes(52).AddSeconds(225), skills },
                                new { reference = "t2", kind = "question", configuredModels = new[] { "Modelo de prueba" }, reasoningEfforts = new[] { "low" }, observedRequests = 1, durationMs = 15000, sentAt = time.AddHours(16), promptPreview = "Otro turno" },
                                new { reference = "auto", kind = "automatic", configuredModels = new[] { "Modelo de prueba" }, reasoningEfforts = new[] { "high" }, observedRequests = 1, durationMs = 5000, sentAt = time.AddMinutes(51), promptPreview = "Fondo" } },
                sessionPeriods = new Dictionary<string, object> { ["30d"] = new { } },
                sessionQuotaHistory = new
                {
                    weeks = new[] { new { week.windowId, week.startsAt, week.endsAt, turns = new[] { slice with { deltaPp = 2 } }, questions = new { activities = 1, deltaPp = 2 } } },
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
                aggregate.AccountPeriods.PrepareHistory().Any(b => Equals(b.Tag, key) && AutomationProperties.GetName(b).Contains("Seleccionado"));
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
            if (ribbon.SelectedPeriod?.ValueLabel != "44 %" || ribbon.VisiblePeriods.Last().ValueLabel != "20 %")
                throw new Exception("El historial general de 5 h confundió los 15 puntos atribuidos con el uso de la cuenta.");
            Click(ribbon.Weeks);
            if (ribbon.SelectedPeriod?.ValueLabel != "38 %")
                throw new Exception("El historial semanal general usó lo atribuido en lugar de la lectura de la cuenta.");
            Click(ribbon.Hours);
            bool ShowsTotal(string total) => Program.Descendants<TextBlock>(Find("Ver mediciones")).Any(t => t.Text == total);
            bool Detail(string text) => AutomationProperties.GetHelpText(Find("Ver mediciones")).Contains(text);
            if (!ShowsTotal("44 %") || !Detail("15 %") || ribbon.PeriodStatus.Text != "En curso")
                throw new Exception("Falta el consumo de proyectos o la lectura de cuenta de la ventana en curso.");
            foreach (var name in new[] { "Modelos y esfuerzo", "Skills usadas", "Tokens y API" })
            {
                Click(Find(name));
                var shell = window.WindowChromeBorder;
                Border? Part(string id) => Descendants<Border>(shell).FirstOrDefault(b => b.Name == id);
                var card = Part("ActivityDialogCard");
                var backdrop = Part("ActivityDialogBackdrop");
                if (card is null || backdrop?.Background is not SolidColorBrush { Color.A: >= 96 and <= 165 } ||
                    !Descendants<TextBlock>(card).Any(t => t.Text == name))
                    throw new Exception($"Falta la ampliación de {name} en una ventana con fondo atenuado.");
                card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                if (Part("ActivityDialogCard") != card)
                    throw new Exception("Un clic dentro del desglose no debe cerrar la ventana.");
                foreach (var (width, height) in new[] { (1430, 850), (840, 520), (2180, 920) })
                {
                    Layout(width, height);
                    var center = card.TranslatePoint(new Point(card.ActualWidth / 2, card.ActualHeight / 2), shell);
                    if (Math.Abs(center.X - width / 2d) > 1 || Math.Abs(center.Y - height / 2d) > 1 ||
                        card.ActualWidth > width - 32 || card.ActualHeight > height - 32 ||
                        backdrop.ActualWidth < width - 3 || backdrop.ActualHeight < height - 3)
                        throw new Exception($"La ampliación de {name} debe quedar centrada y contenida a {width} × {height}.");
                }
                if (name == "Modelos y esfuerzo")
                {
                    Click(Buttons(card).First(b => AutomationProperties.GetName(b).StartsWith("Modelo de prueba")));
                    var model = Part("ActivityDialogCard")!;
                    if (model == card || Descendants<Border>(shell).Count(b => b.Name == "ActivityDialogBackdrop") != 1)
                        throw new Exception("El detalle de modelo debe ocupar la misma ventana de la lista.");
                    Click(Buttons(model).Single(b => AutomationProperties.GetName(b) == "Comparar esfuerzos en Benchmarks"));
                    var guide = Part("ActivityDialogCard")!;
                    if (guide == model || Descendants<Border>(shell).Count(b => b.Name == "ActivityDialogBackdrop") != 1)
                        throw new Exception("La comparación de esfuerzos debe ocupar el mismo diálogo.");
                    Click(Buttons(guide).Single(b => Equals(b.Content, "Volver al modelo")));
                    if (Part("ActivityDialogCard") != model) throw new Exception("Volver debe conservar el detalle del modelo.");
                    Click(Buttons(model).Single(b => AutomationProperties.GetName(b) == "Volver a modelos"));
                    if (Part("ActivityDialogCard") != card) throw new Exception("Volver debe conservar la tabla y la página de modelos.");
                }
                if (name == "Skills usadas") Click(Buttons(card).Single(b => AutomationProperties.GetName(b) == "Cerrar"));
                else backdrop.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                Layout();
                if (Part("ActivityDialogCard") != null || ribbon.PeriodStatus.Text != "En curso")
                    throw new Exception("Cerrar el desglose debe devolver la vista al mismo período.");
            }
            Click(aggregate.AccountPeriods.PrepareHistory().Single(b => Equals(b.Tag, "w0")));
            if (!Detail("20 %") || ribbon.PeriodStatus.Text != "Histórico") throw new Exception("El encabezado no siguió la selección histórica.");
            void FilterSkill()
            {
                const string label = "Ver ficha de pruebas-primero";
                Border Card() => Descendants<Border>(window.ActivityDialogs).Single(b => b.Name == "ActivityDialogCard");
                void Press(string prefix) => Click(Buttons(Card()).Single(b => AutomationProperties.GetName(b).StartsWith(prefix, StringComparison.Ordinal)));
                void Refresh()
                {
                    typeof(MainWindow).GetMethod("RenderActivityDirectory", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                    Layout();
                }
                Click(Find(label));
                Refresh();
                Press("Volver a Skills usadas");
                var list = Card();
                const string full = "Compará los tiempos de respuesta\nMantené el historial sin cambios…";
                state.TurnDetail = JsonSerializer.SerializeToElement(new { reference = "t1", session = "a", promptFullText = full,
                    messages = new[] { new { fullText = full } } });
                state.TurnDetailRevision = state.ChatRevision;
                Press(label);
                if (Card() == list || !Descendants<TextBox>(Card()).Any(t => t.Text.ReplaceLineEndings("\n") == full) ||
                    !Descendants<TextBlock>(Card()).Any(t => t.Text == "Optimizar búsquedas") ||
                    Descendants<TextBlock>(Card()).Any(t => t.Text.StartsWith("Vista previa")))
                    throw new Exception("El detalle debe mostrar el prompt completo del chat correspondiente.");
                Press("Ocultar prompt");
                if (Descendants<TextBox>(Card()).Any(t => t.IsVisible && t.Text.Contains("Mantené el historial")))
                    throw new Exception("El prompt debe poder plegarse.");
                Press("Leer prompt");
                Press("Volver a Skills usadas");
                if (Card() != list) throw new Exception("Volver a skills perdió la tabla original.");
                state.TurnDetail = JsonSerializer.SerializeToElement(new { reference = "t1", session = "b", promptFullText = "Otro chat" });
                Press(label);
                if (Descendants<TextBox>(Card()).Any(t => t.Text == "Otro chat"))
                    throw new Exception("Se mostró el mensaje de otra sesión en la ficha.");
                state.TurnDetail = default;
                Refresh();
                Press("Ver en Chats");
                if (window.ActivityDialogs.IsOpen) throw new Exception("El filtro de skill debe devolver al listado filtrado.");
            }
            FilterSkill();
            if (!ShowsTotal("8 %") || !Detail("20 %") || !Descendants<TextBlock>(Find("Abrir proyecto Demo")).Any(t => t.Text == "8 %"))
                throw new Exception("El filtro debe restringir la cuota de la fila sin perder el valor real de la cuenta.");
            Click(Find("Abrir proyecto Demo"));
            if (Find("Abrir chat ") != Find("Abrir chat Optimizar"))
                throw new Exception("La skill no llegó al proyecto.");
            Click(Find("Quitar filtro de skill"));
            if (!ShowsTotal("15 %") || !Detail("5 %") || !Detail("Total del proyecto") ||
                !Program.Descendants<TextBlock>(aggregate.UsageHierarchyPanel).Any(t => t.Text.StartsWith("3 prompts  ·  ")))
                throw new Exception("El total debe distinguir el proyecto de los otros 5 puntos de la cuenta.");
            if (state.SelectedProject != "p" || !view.NavUp.IsEnabled || !view.NavBack.IsEnabled ||
                view.PathProject.Text != "Demo" || !Active("p") ||
                !ProjectPeriodSelected("w0"))
                throw new Exception("El directorio no conservó el período al entrar al proyecto.");
            FilterSkill();
            Click(aggregate.AccountPeriods.Weeks);
            if (!Descendants<TextBlock>(Find("Abrir chat ")).Any(t => t.Text == "2 %"))
                throw new Exception("El filtro del proyecto debe seguir la skill si también se usó en la semana.");
            Click(Find("Quitar filtro de skill"));
            if (aggregate.AccountPeriods.VisiblePeriods.Single().Value != 3 || !Active("p") ||
                !ShowsTotal("3 %") || !Detail("35 %") || !Detail("62 %"))
                throw new Exception("La semana del proyecto usó la cuota de la cuenta o perdió el proyecto.");
            Click(aggregate.AccountPeriods.Hours);
            Click(aggregate.AccountPeriods.PrepareHistory().Single(b => Equals(b.Tag, "w0")));
            Click(aggregate.AccountPeriods.ParentProject);
            Click(view.NavBack);
            if (state.SelectedProject != "p" || !view.NavForward.IsEnabled)
                throw new Exception("Atrás perdió el proyecto visitado.");
            Click(view.NavForward);
            if (state.SelectedProject != "*" || view.NavForward.IsEnabled)
                throw new Exception("Adelante no volvió a todos los proyectos.");
            if (!Active("*")) throw new Exception("Falta señalar la raíz actual.");
            Click(Find("Abrir proyecto Demo"));
            FilterSkill();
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
            void CheckChat(bool filtered = false)
            {
                var row = filtered ? chat.InteractionsGrid.Items.OfType<InteractionRow>().SingleOrDefault() : chat.Latest?.Row;
                if (state.SelectedChatBlock?.Key != "w0" || chat.InteractionsGrid.Items.Count != (filtered ? 1 : 0) ||
                    (filtered ? chat.Latest?.Row is not null : chat.LastPromptAmount.Text != "8 %") ||
                    chat.ChatTotalAmount.Text != "8 %" || row is not InteractionRow { Key: "t1", ShortQuota.Value: 8, WeeklyQuota.Value: 2 } ||
                    chat.Visibility != Visibility.Visible || aggregate.Visibility != Visibility.Collapsed ||
                    tree.HasQuery || ChatPeriods().Title.Text != activity[0].Item2 || !Active("a"))
                    throw new Exception($"Al entrar al chat se perdió la ventana, la fila, el origen o una de las dos cuotas. Clave {state.SelectedChatBlock?.Key}, filas {chat.InteractionsGrid.Items.Count}, último {chat.Latest?.Row is InteractionRow}, filtro {chat.SkillFilterName.Text}, búsqueda {chat.SearchBox.Text}, total {chat.ChatTotalAmount.Text}.");
            }
            CheckChat();
            ActivityPeriodRibbon ChatPeriods() => Descendants<ActivityPeriodRibbon>(chat).Single();
            bool ChatText(string label) => Descendants<TextBlock>(chat).Any(t => t.Text == label);
            bool HasChatModel(string effort) => Buttons(chat.ChatDetails).Any(b =>
                AutomationProperties.GetName(b).StartsWith($"Modelo de prueba · {effort}", StringComparison.Ordinal));
            bool HasModules() => chat.ChatDetails.Visibility == Visibility.Visible &&
                new[] { "Modelos y esfuerzo", "Skills usadas", "Tokens y API" }.All(name =>
                    Buttons(chat.ChatDetails).Count(b => AutomationProperties.GetName(b) == name) == 1);
            if (view.ScopeHeading.Visibility != Visibility.Collapsed ||
                ChatPeriods().Title.Text != activity[0].Item2 || !HasModules() || !ChatText("Modelos y esfuerzo") ||
                !ChatText("3 min 45 s") || !ChatText("8 %") || !ChatText("1 prompt"))
                throw new Exception("El chat debe reunir sus períodos, prompts, duración y modelos en una misma vista.");
            if (state.PromptsPager.PageSize != 4)
                throw new Exception("La bitácora debe paginar de a cuatro sin incluir el último prompt.");
            foreach (var width in new[] { 1496, 982, 1496 })
            {
                Layout(width);
                var details = chat.ChatDetails.TranslatePoint(default, chat);
                var journal = chat.Journal.TranslatePoint(default, chat);
                if (chat.ChatDetails.ActualWidth <= 0 || details.X + chat.ChatDetails.ActualWidth > chat.ActualWidth + 1 ||
                    (width > 1200 ? details.X < journal.X + chat.Journal.ActualWidth - 1
                        : details.Y < journal.Y + chat.Journal.ActualHeight - 1))
                    throw new Exception($"Los resúmenes del chat se superponen o se recortan a {width}px.");
                CheckChat();
            }
            Layout();
            var chart = chat.ChatCurve;
            if (chart.Visibility != Visibility.Visible || Buttons(chart).Count() != 5 ||
                !Buttons(chat.ChatRing).Any(b => AutomationProperties.GetName(b).Contains("8 %")))
                throw new Exception("La ventana de cinco horas debe mostrar el anillo y todos sus tramos.");
            var totals = chat.ChatDetails.Content;
            Click(Buttons(chart).First());
            if (chat.ClearInterval.Visibility != Visibility.Visible || !ReferenceEquals(totals, chat.ChatDetails.Content))
                throw new Exception("Elegir una hora debe filtrar la lista sin recalcular los resúmenes.");
            CheckChat(filtered: true);
            Click(Buttons(chart).Last());
            if (chat.InteractionsGrid.Items.Count != 0 || chat.Latest is not null || chat.ChatTotalAmount.Text != "8 %" ||
                chat.PromptsPageHint.Visibility != Visibility.Visible || !HasModules() ||
                !Buttons(chat.ChatRing).Any(b => AutomationProperties.GetName(b).StartsWith("Último prompt")))
                throw new Exception("Un filtro horario sin resultados debe conservar la composición del período.");
            Click(chat.ClearInterval);
            if (chat.ClearInterval.Visibility != Visibility.Collapsed)
                throw new Exception("La hora elegida quedó activa después de quitar el filtro.");
            CheckChat();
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
            if (ChatPeriods().PrepareHistory().Single(b => Equals(b.Tag, "w0")).ToolTip is not string hint ||
                !hint.Contains("Semanal · 2 %"))
                throw new Exception("El período perdió la baja semanal de los prompts de un chat con historial antiguo.");
            var chatPeriods = ChatPeriods().VisiblePeriods;
            if (chatPeriods.Count != 4 || !chatPeriods.First().Current || chatPeriods.First().ValueLabel != "Sin actividad")
                throw new Exception("Las ventanas sin actividad deben conservar su posición y distinguirse de un cero.");
            var detail = window.PromptDetailModal;
            string? SummaryKey() => (detail.Summary.DataContext as PromptInspection)?.Key;
            if (state.PromptDetailOpen || detail.Visibility == Visibility.Visible)
                throw new Exception("El refresco abrió el detalle.");
            Click(Buttons(chat.ChatRing).Single());
            if (state.PromptDetailOpen || !Buttons(chat).Any(b => AutomationProperties.GetName(b) == "Ver total" &&
                    b.Visibility == Visibility.Visible))
                throw new Exception("El sector debe fijar el desglose del prompt sin abrir el inspector.");
            Click(Buttons(chat).Single(b => AutomationProperties.GetName(b) == "Ver total"));
            var listWidth = chat.Journal.ActualWidth;
            Click(chat.LastPromptButton);
            if (chat.IsAncestorOf(detail.Summary) || !window.WindowChromeBorder.IsAncestorOf(detail.Summary) ||
                Math.Abs(chat.Journal.ActualWidth - listWidth) > 1)
                throw new Exception("Abrir el prompt debe superponer el detalle sin achicar la lista.");
            if (!state.PromptDetailOpen || detail.Expanded || SummaryKey() != "t1" || detail.Visibility != Visibility.Visible)
                throw new Exception("Un clic debe abrir el detalle emergente.");
            if (!Descendants<TextBlock>(detail.Summary).Any(t => t.Text == "pruebas-primero") ||
                !Descendants<TextBlock>(detail.Summary).Any(t => t.Text == "Por vos"))
                throw new Exception("El inspector debe mostrar la skill y el origen.");
            if (detail.Summary.FiveAmount.Text != "8 %" || detail.Summary.WeekAmount.Text != "2 %" ||
                Descendants<TextBlock>(chat.ChatDetails).Single(t => t.Name == "ApiTotal").Text != "—" || detail.Summary.Cost.Text != "—")
                throw new Exception("El inspector mezcló ventanas o inventó un importe sin tarifa.");
            var compactWidth = detail.ModalCard.ActualWidth;
            Click(detail.ToggleDetails);
            if (!detail.Expanded || detail.ModalCard.ActualWidth <= compactWidth || detail.Summary.Visibility != Visibility.Collapsed)
                throw new Exception("La ventana debe ampliarse para mostrar los datos técnicos.");
            if (!state.PromptDetailOpen || window.PromptDetailModal.Visibility != Visibility.Visible ||
                window.PromptDetailModal.FindName("OpenChatBtn") is not null)
                throw new Exception("El inspector perdió el acceso al detalle técnico.");
            detail.TokenTab.IsSelected = true;
            Layout();
            if (new[] { detail.CallsValue, detail.InteractionTokens }
                .Any(value => value.Foreground.ToString() != detail.FindResource("TextPrimary").ToString()))
                throw new Exception("El contenido de las pestañas debe seguir la paleta del tema.");
            if (new FrameworkElement[] { detail.MaxContextMetric, detail.ReuseMetric, detail.TokenBar, detail.TokenBarLegend, detail.CostDetails }
                .Any(item => item.Visibility != Visibility.Collapsed))
                throw new Exception("Sin datos de tokens no deben quedar barras, leyendas ni importes vacíos.");
            if (!detail.TokenTab.IsSelected || detail.TechnicalModel.Duration != "3 min 45 s" ||
                detail.CallsValue.Text != "8" ||
                detail.ContextValue.Text != "—" || detail.CacheReuseValue.Text != "—" ||
                detail.InteractionApiCost.Text != "Equivalente API · —")
                throw new Exception($"Datos técnicos perdió las mediciones del turno o mostró un cero sin respaldo. " +
                    $"Duración {detail.TechnicalModel.Duration}, llamadas {detail.CallsValue.Text}, contexto {detail.ContextValue.Text}, " +
                    $"reutilización {detail.CacheReuseValue.Text}, {detail.InteractionApiCost.Text}.");
            Click(window.PromptDetailModal.CloseDetailButton);
            if (state.PromptDetailOpen || SummaryKey() != null || detail.Visibility == Visibility.Visible)
                throw new Exception("Cerrar los datos técnicos debe volver al chat sin mostrar otro diálogo.");
            Click(ChatPeriods().Weeks);
            if (state.SelectedChatBlock?.Key != "wk" || state.PromptDetailOpen || chat.LastPromptAmount.Text != "2 %" ||
                chat.ChatTotalAmount.Text != "2 %" || Buttons(chat.ChatCurve).Count() != 7)
                throw new Exception("Al cambiar a semanal debe conservarse la ventana sin reabrir el detalle.");
            Click(chat.HistoryButton);
            if (state.SelectedChatBlock is not null || chat.InteractionsGrid.Items.Count != 2)
                throw new Exception("Todo el historial debe mostrar los turnos de todas las ventanas.");
            if (ChatPeriods().Rail.Visibility != Visibility.Collapsed || chat.ChatSummary.Visibility != Visibility.Collapsed ||
                !HasModules() || !HasChatModel("Bajo") || !HasChatModel("Alto"))
                throw new Exception("El historial del chat debe incluir los modelos de todos sus prompts.");
            Click(chat.ExpandPrompts);
            var durationHeader = Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(chat.InteractionsGrid)
                .Single(header => header.Column == chat.PromptDurationColumn);
            durationHeader.GetType().GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(durationHeader, null);
            Layout();
            if (chat.InteractionsGrid.Items[0] is not InteractionRow { Key: "t1" } ||
                chat.ResetInteractionSortButton.Visibility != Visibility.Visible)
                throw new Exception("La columna Duración no ordenó los prompts del historial.");
            Click(chat.ExpandPrompts);
            if (chat.InteractionsGrid.Items[0] is not InteractionRow { Key: "t2" } ||
                chat.ResetInteractionSortButton.Visibility != Visibility.Collapsed)
                throw new Exception("La lista compacta conservó un orden oculto.");
            void FilterChatSkill()
            {
                Click(Buttons(chat).Single(b => AutomationProperties.GetName(b).StartsWith("Ver ficha de pruebas-primero")));
                var card = Descendants<Border>(window.ActivityDialogs).Single(b => b.Name == "ActivityDialogCard");
                if (!Descendants<TextBlock>(card).Any(t => t.Text.Contains("Todo el historial")) ||
                    !Descendants<TextBox>(card).Any(t => t.Text == activity[0].Item3))
                    throw new Exception("Falta el alcance del historial o la vista previa del prompt.");
                Click(Buttons(card).Single(b => AutomationProperties.GetName(b) == "Ver en Chats"));
            }
            FilterChatSkill();
            if (chat.InteractionsGrid.Items.Count != 1 || !HasChatModel("Bajo") ||
                !HasChatModel("Alto") || !Buttons(chat.ChatDetails).Any(b =>
                    AutomationProperties.GetName(b).StartsWith("Ver ficha de pruebas-primero")))
                throw new Exception("Elegir una skill solo debe filtrar los prompts.");
            Click(Buttons(chat).Single(b => AutomationProperties.GetName(b) == "Quitar filtro de skill"));
            if (chat.InteractionsGrid.Items.Count != 2)
                throw new Exception("Quitar el filtro de skill no restauró el historial.");
            FilterChatSkill();
            Click(ChatPeriods().Hours);
            if (state.SelectedChatBlock is not null || chat.InteractionsGrid.Items.Count != 2 || chat.ClearSkill.Visibility != Visibility.Collapsed)
                throw new Exception("Cambiar de escala debe conservar el historial y quitar la selección de skill.");
            Click(chat.HistoryButton);
            CheckChat();
            chat.SearchBox.Text = "ningún resultado";
            Click(chat.HistoryButton);
            if (chat.InteractionsGrid.Items.Count != 0 || !HasChatModel("Bajo") || !HasChatModel("Alto") ||
                !HasModules() || chat.HistoryHeading.Visibility != Visibility.Visible || !chat.HistoryHeading.Text.StartsWith("Todo el historial"))
                throw new Exception("La búsqueda de prompts alteró la tabla de modelos del historial.");
            chat.CloseSearch();
            Click(ChatPeriods().Weeks);
            Click(chat.HistoryButton);
            if (state.SelectedChatBlock?.Key != "wk" || chat.InteractionsGrid.Items.Count != 0 ||
                chat.Latest?.Row is null || HasChatModel("Bajo") || !HasChatModel("Alto"))
                throw new Exception("Volver del historial no recuperó el período y sus modelos.");
            Click(chat.HistoryButton);
            Click(view.NavBack);
            if (state.SelectedChatFilter != "*" || state.SelectedProject != "p" ||
                !System.Windows.Controls.Primitives.Selector.GetIsSelected(aggregate.AccountPeriods.Hours) ||
                !Descendants<TextBlock>(Find("Ordenar por mayor uso")).Any(t => t.Text == "Cuota total ↑") ||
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
                tree.ExplorerSearchBox.RaiseEvent(new KeyEventArgs(TestKeyboard.Plain, keySource, 0, key)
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
            CheckChat(filtered: true);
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
            CheckChat(filtered: true);
            Click(view.NavBack);
            Click(aggregate.AccountPeriods.PrepareHistory().Single(b => Equals(b.Tag, "w3")));
            Click(Find("Abrir proyecto Demo"));
            Click(Find("Abrir chat Optimizar"));
            if (state.SelectedChatBlock?.Key != "w3" || chat.InteractionsGrid.Items.Count != 0)
                throw new Exception("Una ventana sin coincidencia mostró turnos de otro período.");
            if (chat.ChatDetails.Visibility != Visibility.Collapsed || chat.ChatDetails.Content is not null ||
                chat.ChatSummary.Visibility != Visibility.Collapsed || chat.Latest?.Row is not null)
                throw new Exception("Una ventana vacía heredó el total o los modelos del chat anterior.");
            var untouched = ChatPeriods().VisiblePeriods.Single(period => period.Key == "w1");
            Click(ChatPeriods().PrepareHistory().Last());
            if (!ReferenceEquals(untouched, ChatPeriods().VisiblePeriods.Single(period => period.Key == "w1")))
                throw new Exception("Navegar en un mismo chat no debe reconstruir los períodos que no cambiaron.");
            var originalReport = state.CurrentAnalytics;
            var revised = System.Text.Json.Nodes.JsonNode.Parse(originalReport.GetRawText())!;
            revised["periods"]!["30d"]!["quotaHierarchy"]![0]!["blocks5h"]![1]!["usedPct"] = 83;
            state.CurrentAnalytics = JsonSerializer.SerializeToElement(revised);
            Click(ChatPeriods().PrepareHistory().Single(b => Equals(b.Tag, "w1")));
            if (ChatPeriods().SelectedPeriod?.Account != 83)
                throw new Exception("Una lectura nueva de la cuenta debe reemplazar los datos del mismo período.");
            var originalChat = state.CurrentInteractions;
            var updatedChat = System.Text.Json.Nodes.JsonNode.Parse(originalChat.GetRawText())!;
            updatedChat["sessionQuotaHistory"]!["blocks"]![0]!["short"]!["questions"]!["deltaPp"] = 7;
            state.CurrentInteractions = JsonSerializer.SerializeToElement(updatedChat);
            Click(ChatPeriods().PrepareHistory().Last());
            if (ChatPeriods().SelectedPeriod?.Value != 7)
                throw new Exception("Cambiar el informe del chat sin cambiar la cuenta debe renovar sus períodos.");
            state.CurrentInteractions = originalChat;
            state.CurrentAnalytics = originalReport;
            Click(ChatPeriods().PrepareHistory().Single(b => Equals(b.Tag, "w1")));
            Click(ChatPeriods().PrepareHistory().Last());
            CheckChat();
            Click(chat.FindPrompt);
            chat.SearchBox.Text = "Compará";
            Click(ChatPeriods().ParentProject);
            if (state.SelectedProject != "p" || state.SelectedChatFilter != "*" ||
                !ProjectPeriodSelected("w0"))
                throw new Exception("Al subir al proyecto se perdió la ventana histórica elegida dentro del chat.");
            if (view.NavForward.IsEnabled) throw new Exception("Una ruta nueva debe descartar la rama de avance.");
            Click(view.NavBack);
            if (state.SelectedChatBlock?.Key != "w0" || chat.Latest?.Row is not null ||
                chat.InteractionsGrid.Items.Count != 1 || chat.InteractionsGrid.Items[0] is not InteractionRow { Key: "t1" } || chat.SearchBox.Text != "Compará") throw new Exception("Atrás perdió la búsqueda del chat.");
            chat.SearchBox.Clear();
            state.PromptsPager.PageSize = 1;
            Click(chat.HistoryButton);
            if (chat.InteractionsGrid.Items.Count != 1 || !HasModules() || !HasChatModel("Bajo") || !HasChatModel("Alto"))
                throw new Exception("La página de prompts limitó el desglose de modelos del historial.");
            ChatOptionsChecks.ClickRow(chat.InteractionsGrid, 0);
            Layout();
            Click(detail.NextPromptBtn);
            Layout();
            if (SummaryKey() != "t1" || state.PromptsPager.Page != 1 || !state.PromptDetailOpen || detail.Expanded)
                throw new Exception("El inspector no avanzó al otro prompt al cruzar una página.");
            var skillLink = Buttons(detail.Summary).SingleOrDefault(b => AutomationProperties.GetName(b).Contains("pruebas-primero"))
                ?? throw new Exception("La skill del resumen debe abrir su detalle en el inspector.");
            Click(skillLink);
            Layout();
            if (!detail.Expanded || detail.DetailTabs.SelectedItem is not TabItem { Name: "SkillsTab", Header: "Skills (1)" } ||
                !Program.Descendants<TextBlock>(detail).Any(t => t.Text == "pruebas-primero/SKILL.md") ||
                !Program.Descendants<TextBlock>(detail).Any(t => t.Text == "Instrucciones cargadas por el proveedor"))
                throw new Exception("La vista técnica no conservó la skill, su evidencia y la versión instalada.");
            Click(detail.ToggleDetails);
            Click(detail.PrevPromptBtn);
            Layout();
            Click(detail.ToggleDetails);
            Layout();
            if (detail.DetailTabs.Items.OfType<TabItem>().Single(t => t.Name == "SkillsTab").Visibility != Visibility.Collapsed)
                throw new Exception("El siguiente prompt sin skills heredó las del anterior.");
            Click(window.PromptDetailModal.NextPromptBtn);
            if (!state.PromptDetailOpen || state.PromptsPager.Page != 1 ||
                chat.InteractionsGrid.SelectedItem is not InteractionRow { Key: "t1" })
                throw new Exception("El detalle se desincronizó al avanzar a la página siguiente.");
            Click(detail.ToggleDetails);
            state.TurnDetail = JsonSerializer.SerializeToElement(new
            {
                reference = "t1", session = "a", kind = "question", observedRequests = 8, sentAt = time.AddMinutes(52),
                endedAt = time.AddMinutes(52).AddSeconds(225), status = "error",
                skills = new[] { new { name = "qa-revision", at = time.AddMinutes(54), origin = "agent", evidence = "read" },
                    new { name = "QA-Revision", at = time.AddMinutes(55), origin = "agent", evidence = "read" } },
                requests = new[] {
                    new { at = time.AddMinutes(52.5), actor = "Principal", model = "gpt-6.3-astra", effort = "persistent" },
                    new { at = time.AddMinutes(55), actor = "Auxiliar", model = "gpt-6.3-astra", effort = "high" }
                }
            });
            state.TurnDetailRevision = state.ChatRevision;
            Click(detail.ToggleDetails);
            detail.CallsTab.IsSelected = true;
            Layout();
            var agents = Descendants<ModelMetadata>(detail.RequestsGrid).Select(AutomationProperties.GetName).ToArray();
            if (!agents.Any(n => n.Contains("Persistente")) || !agents.Any(n => n.Contains("Alto")))
                throw new Exception("Las llamadas técnicas perdieron los esfuerzos del agente principal y del auxiliar.");
            detail.ExecutionTimeline.IsSelected = true;
            Layout();
            var skillEvents = Buttons(detail.TimelineRows).Where(b => b.Tag is string).ToArray();
            if (skillEvents.Length != 2 || !Equals(skillEvents[0].Tag, "pruebas-primero") || !Equals(skillEvents[1].Tag, "qa-revision"))
                throw new Exception("La cronología debe incluir una entrada ordenada por skill.");
            if (!Descendants<TextBlock>(detail.TimelineRows).Any(t => t.Text == "Turno con error"))
                throw new Exception("Un turno con error no debe mostrarse como completado.");
            Click(skillEvents[1]);
            if (!detail.SkillsTab.IsSelected || !Equals(detail.SkillsTab.Header, "Skills (2)") ||
                !Descendants<TextBlock>(detail.TechnicalSkills).Any(t => t.Text == "Agente (inferido)") ||
                !Descendants<TextBlock>(detail.TechnicalSkills).Any(t => t.Text == "qa-revision/SKILL.md"))
                throw new Exception("El evento de la cronología debe abrir el documento de esa skill en la misma vista.");
            state.TurnDetail = default;
            Click(window.PromptDetailModal.PrevPromptBtn);
            if (state.PromptsPager.Page != 0 || chat.InteractionsGrid.SelectedItem is not InteractionRow { Key: "t2" })
                throw new Exception("El detalle no recuperó la página anterior.");
            Click(detail.ToggleDetails);
            if (detail.Expanded || SummaryKey() != "t2" || !state.PromptDetailOpen)
                throw new Exception("Ver resumen debe conservar el prompt en la misma ventana.");
            Click(detail.ToggleDetails);
            detail.Backdrop.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            if (state.PromptDetailOpen || detail.Visibility != Visibility.Collapsed)
                throw new Exception("El clic fuera de la vista ampliada debe volver directamente al chat.");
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
            var multiple = System.Text.Json.Nodes.JsonNode.Parse(state.CurrentInteractions.GetRawText())!;
            var current = System.Text.Json.Nodes.JsonNode.Parse("""
                {"windowId":"w3","active":true,"short":{"turns":[{"reference":"t1","status":"observed","deltaPp":2},
                 {"reference":"t2","status":"shared","estimate":{"pp":1.18}}],
                 "questions":{"activities":2,"measured":1,"deltaPp":2,"estimatedPp":1.18}}}
                """)!;
            current["startsAt"] = blocks[3].startsAt;
            current["endsAt"] = blocks[3].endsAt;
            multiple["sessionQuotaHistory"]!["blocks"]!.AsArray().Add(current);
            state.CurrentInteractions = JsonSerializer.SerializeToElement(multiple);
            if (chat.ClearSkill.Visibility == Visibility.Visible) Click(chat.ClearSkill);
            if (state.SelectedChatBlock is null) Click(chat.HistoryButton);
            Click(ChatPeriods().Hours);
            Click(ChatPeriods().PrepareHistory().Single(b => Equals(b.Tag, "w0")));
            Click(ChatPeriods().ReturnCurrent);
            window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { }));
            Layout();
            if (chat.PromptTextColumn.ActualWidth < chat.InteractionsGrid.ActualWidth / 2)
                throw new Exception($"El prompt no aprovecha el ancho del listado {chat.PromptTextColumn.ActualWidth} / {chat.InteractionsGrid.ActualWidth}.");
            if (chat.Latest?.Row is not InteractionRow { Key: "t2" } || chat.LastPromptAmount.Text != "≈ 1,18 %" ||
                chat.ChatTotalAmount.Text != "≈ 3,18 %" || chat.InteractionsGrid.Items.Count != 1 ||
                chat.InteractionsGrid.Items[0] is not InteractionRow { Key: "t1" })
                throw new Exception("Volver al actual debe destacar el último prompt y listar solo los anteriores.");
            if (Buttons(chat.ChatRing).Count() != 2 || !chat.Legend.Text.Contains("≈"))
                throw new Exception("Falta distinguir los dos tramos del anillo o avisar que el total incluye estimaciones.");
            Click(chat.LastPromptButton);
            void PressInspectorKey(Key key)
            {
                detail.CloseDetailButton.RaiseEvent(new KeyEventArgs(TestKeyboard.Plain, keySource, 0, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Layout();
            }
            PressInspectorKey(Key.Right);
            if (SummaryKey() != "t1") throw new Exception("El inspector no avanzó desde la cabecera hasta la primera fila.");
            PressInspectorKey(Key.Left);
            if (SummaryKey() != "t2") throw new Exception("El inspector no regresó al último prompt.");
            Click(detail.ToggleDetails);
            PressInspectorKey(Key.Escape);
            if (state.PromptDetailOpen || detail.Visibility != Visibility.Collapsed)
                throw new Exception("Esc no cerró el detalle emergente.");
            Click(chat.LastPromptButton);
            Click(ChatPeriods().PrepareHistory().Single(b => Equals(b.Tag, "w0")));
            if (SummaryKey() is not null || chat.LastPromptHeading.Text != "Único prompt del período" ||
                chat.LastPromptAmount.Visibility != Visibility.Collapsed || chat.ChatTotalAmount.Text != "8 %")
                throw new Exception("Cambiar de período debe retirar el inspector de un prompt que quedó fuera.");
            CheckFolderRefresh(window, Click, () => Layout());
        }
        finally { window.Close(); }
        Console.WriteLine("OK · Navegación por período, árbol de proyectos, historial y detalle del prompt");
    }

    private static IEnumerable<Button> Buttons(DependencyObject node) => Descendants<Button>(node);

    private static void CheckFolderRefresh(MainWindow window, Action<Button> click, Action layout)
    {
        var state = window.Current;
        var tree = window.ProjectExplorer.ExplorerTreePanel;
        var store = typeof(MainWindow).GetMethod("StoreInteractionIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var data = System.Text.Json.Nodes.JsonNode.Parse(state.CurrentInteractions.GetRawText())!;
        data["selectionId"] = state.SessionSelectionId;
        data["sessions"] = System.Text.Json.Nodes.JsonNode.Parse("""
            [{"reference":"a","projectReference":"p","title":"Optimizar búsquedas"},
             {"reference":"b","projectReference":"sin-id","title":"Chat huérfano"}]
            """);
        void Update(bool missing)
        {
            data["projects"] = System.Text.Json.Nodes.JsonNode.Parse("""
                [{"reference":"p","name":"Demo"},{"reference":"nuevo","name":"Nuevo"}]
                """);
            data["projects"]![0]!["folderMissing"] = missing;
            store.Invoke(window, [state, JsonSerializer.SerializeToElement(data), state.ChatRevision + 1, null]);
            layout();
        }
        bool Visible(string id) => tree.Items.OfType<ExplorerRow>().Any(row => row.Reference == id);
        Button Open(string id) => Buttons(tree).Single(b => b.Name == "Open" &&
            b.DataContext is ExplorerRow row && row.Reference == id);
        Update(true);
        if (!tree.Items.OfType<ExplorerRow>().Any(row => row.Label == "Proyectos anteriores") ||
            !Visible("a") || state.SelectedProject != "p" || state.SelectedChatFilter != "a")
            throw new Exception("Perder la carpeta no debe cerrar el chat activo ni ocultar su ubicación anterior.");
        if (Visible("sin-id") || state.AvailableSessions.Single(s => s.Reference == "b").ProjectReference != "" ||
            !Visible("") || !Visible("nuevo"))
            throw new Exception("Hay una carpeta fantasma o se perdió un proyecto vacío que todavía existe.");
        click(Open("*"));
        var previous = tree.Items.OfType<ExplorerRow>().Single(r => r.Label == "Proyectos anteriores");
        if (Visible("p")) click(Open(previous.Reference));
        Update(true);
        if (Visible("p") || Visible("a")) throw new Exception("El historial plegado se mezcló con proyectos activos.");
        window.ProjectExplorer.ExplorerSearchBox.Text = "Optimizar";
        typeof(MainWindow).GetMethod("RenderActivityScopeTree", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [state, false]);
        if (!Visible("a") || !Visible(previous.Reference) || Visible("nuevo"))
            throw new Exception("Buscar un chat anterior debe identificar su ubicación y mantener el filtro.");
        window.ProjectExplorer.ExplorerSearchBox.Clear();
        Update(true);
        click(Open(previous.Reference));
        if (!Visible("p")) throw new Exception("No se puede volver a consultar un proyecto anterior.");
        Update(false);
        if (!Visible("p") || Visible(previous.Reference) || state.AvailableProjects.Count(p => p.Reference == "p") != 1)
            throw new Exception("Restaurar la carpeta debe recuperar su lugar sin duplicar el proyecto.");
        var providers = (Dictionary<ProviderKind, ProviderState>)typeof(MainWindow)
            .GetField("providers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var background = providers[ProviderKind.Antigravity];
        data["selectionId"] = background.SessionSelectionId;
        data["projects"]![0]!["folderMissing"] = true;
        store.Invoke(window, [background, JsonSerializer.SerializeToElement(data), background.ChatRevision + 1, null]);
        if (!background.AvailableProjects.Any(p => p.Reference == "p" && p.FolderMissing) || Visible(previous.Reference))
            throw new Exception("La lectura de otro agente debe actualizar su catálogo sin sustituir el directorio visible.");
    }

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
            {
                if (!Buttons(body).Any(b => AutomationProperties.GetName(b) == "Skills usadas"))
                    throw new Exception("El directorio sin cuota debe mostrar la sección de skills.");
                click(Buttons(body).Single(b => AutomationProperties.GetName(b).StartsWith("Ver ficha de revisar-codigo")));
                var card = Descendants<Border>(window.ActivityDialogs).Single(b => b.Name == "ActivityDialogCard");
                if (!Descendants<TextBlock>(card).Any(t => t.Text.Contains("Últimos 30 días")))
                    throw new Exception("La ficha sin cuota debe corresponder al calendario disponible.");
                click(Buttons(card).Single(b => AutomationProperties.GetName(b) == "Ver en Chats"));
            }
            click(Buttons(tree).Single(b => b.Name == "Open" && b.DataContext is ExplorerRow { Kind: "project", Reference: "p" }));
            if (kind == ProviderKind.ClaudeCode)
            {
                click(Buttons(body).Single(b => AutomationProperties.GetName(b) == "Quitar filtro de skill"));
                window.Current.CurrentInteractions = JsonSerializer.SerializeToElement(new
                {
                    selectedSession = "a",
                    turns = new[] { new { reference = "claude", kind = "question", promptPreview = "Sin cuota",
                        configuredModels = new[] { "claude-demo" }, observedRequests = 1, tokensObserved = 83, tokenSamples = 1 } }
                });
                click(Buttons(tree).Single(b => b.Name == "Open" && b.DataContext is ExplorerRow { IsChat: true, Reference: "a" }));
                var chat = window.ActivityPanel.SingleChatView;
                if (chat.ChatSummary.Visibility != Visibility.Collapsed || chat.Latest is not null ||
                    chat.PromptQuotaColumn.Visibility != Visibility.Collapsed || chat.HistoryButton.Visibility != Visibility.Collapsed ||
                    chat.InteractionsGrid.Items.OfType<InteractionRow>().Single() is not { Key: "claude", TotalTokens: 83 } ||
                    chat.ChatDetails.Visibility != Visibility.Visible || Buttons(chat.ChatRing).Any() || Buttons(chat.ChatCurve).Any())
                    throw new Exception("Un chat sin cuota debe conservar los prompts y los resúmenes sin inventar una medición.");
                CheckLatestChatWindow(window, click);
            }
        }
        click(nav.Antigravity);
        if (window.Current.SelectedProject != "p" || !window.TitleBar.LocationScope.Text.Contains("Antigravity"))
            throw new Exception("Volver a Antigravity perdió el proyecto seleccionado.");
        click(nav.Codex);
        if (window.Current.SelectedChatFilter != "a" || !window.TitleBar.LocationScope.Text.Contains("Optimizar búsquedas") ||
            !tree.Items.OfType<ExplorerRow>().Any(r => r.IsChat && r.Active && r.Reference == "a"))
            throw new Exception("Al volver a Codex deben coincidir el chat, la cabecera y la selección del árbol.");
    }

    private static void CheckLatestChatWindow(MainWindow window, Action<Button> click)
    {
        var state = window.Current;
        var view = window.ActivityPanel;
        var chat = view.SingleChatView;
        var periods = chat.ChatPeriods;
        var tree = window.ProjectExplorer.ExplorerTreePanel;
        var store = typeof(MainWindow).GetMethod("StoreInteractionIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset Start(int i) => now.AddDays(7 * (i - 2)).AddHours(-1);
        var blocks = Enumerable.Range(0, 3).Select(i => new { pool = "claude", windowId = $"h{i}",
            startsAt = Start(i), endsAt = Start(i).AddHours(5), active = i == 2 }).ToArray();
        var weeks = blocks.Select((block, i) => new { block.pool, windowId = $"s{i}", block.startsAt,
            endsAt = block.startsAt.AddDays(7), block.active, hasOfficialWeek = true, blocks5h = new[] { block } }).ToArray();
        state.LatestSample = new(now, JsonSerializer.SerializeToElement(new
        {
            quota = new { windows = new[] { new { pool = "claude", minutes = 300, usedPercent = 24 },
                new { pool = "claude", minutes = 10080, usedPercent = 36 } } }
        }), false, state.Kind);
        void Report(params object[] quotaHierarchy) => state.CurrentAnalytics = JsonSerializer.SerializeToElement(new {
            periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy } }
        });
        void Refresh(string session, params int[] activity) => Load(session, activity, activity);
        void Load(string session, int[] prompts, int[] activity, object[]? quota = null)
        {
            var turns = prompts.Select(i => new { reference = session + i, sentAt = Start(i).AddMinutes(15),
                kind = "question", promptPreview = $"Pregunta {i}", quota }).ToArray();
            var slices = blocks.Select((_, i) => new { questions = new { activities = activity.Contains(i) ? 1 : 0 },
                turns = turns.Where(t => activity.Contains(i) && t.reference == session + i) }).ToArray();
            object Block(int i) => new { blocks[i].pool, blocks[i].windowId, blocks[i].startsAt, blocks[i].endsAt,
                blocks[i].active, @short = slices[i] };
            var details = JsonSerializer.SerializeToElement(new
            {
                selectionId = state.SessionSelectionId, selectedSession = session, turns,
                sessions = new[] { "a", "b" }.Select(reference => new { reference, title = "Chat " + reference, projectReference = "p" }),
                projects = new[] { new { reference = "p", name = "Claude Code" } },
                sessionQuotaHistory = new
                {
                    blocks = activity.Select(Block), current = activity.Contains(2) ? Array.Empty<object>() : [Block(2)],
                    weeks = activity.Append(2).Distinct().Select(i => new { weeks[i].pool, weeks[i].windowId, weeks[i].startsAt,
                        weeks[i].endsAt, weeks[i].active, slices[i].questions, slices[i].turns })
                }
            });
            store.Invoke(window, [state, details, state.ChatRevision + 1, null]);
            Program.Layout(window.WindowChromeBorder, 1430, 850);
        }
        Button Open(string id) => Buttons(tree).Single(b => b.Name == "Open" && b.DataContext is ExplorerRow row && row.Reference == id);
        void Expect(string period, string prompt)
        {
            if (periods.SelectedPeriod?.Key != period || chat.Latest?.Row.Key != prompt)
                throw new Exception($"Claude Code debía mostrar {period} con {prompt}. Se abrió {periods.SelectedPeriod?.Key} con {chat.Latest?.Row.Key}.");
        }
        Report(weeks);
        Refresh("a", 2, 0);
        click(Open("*"));
        state.PendingSession = "b";
        click(Open("b"));
        Refresh("b", 1, 0);
        Expect("h1", "b1");
        click(periods.ReturnCurrent);
        if (periods.SelectedPeriod?.Key != "h2" || chat.Latest is not null)
            throw new Exception("Volver al actual debe permitir consultar una ventana vacía de la cuenta.");
        click(periods.PrepareHistory().Single(b => Equals(b.Tag, "h0")));
        Refresh("b", 2, 1, 0);
        Expect("h0", "b0");
        state.PendingSession = "a";
        click(Open("a"));
        Refresh("a", 0, 1);
        Expect("h1", "a1");
        click(periods.Weeks);
        Expect("s1", "a1");
        Refresh("a", 1, 2, 0);
        Expect("s2", "a2");
        click(periods.Hours);
        Expect("h2", "a2");
        state.PendingSession = "b";
        click(view.NavBack);
        Refresh("b", 2, 0, 1);
        Expect("h0", "b0");
        click(periods.Weeks);
        Expect("s0", "b0");
        click(chat.HistoryButton);
        Refresh("b", 0, 2, 1);
        if (periods.SelectedPeriod is not null || chat.InteractionsGrid.Items.Count != 3)
            throw new Exception("Actualizar el chat debe respetar la consulta a todo el historial.");
        state.PendingSession = "a";
        click(Open("a"));
        // A session index can arrive before the account report for the new revision.
        Report(weeks[0] with { active = true });
        Refresh("a", 1, 0);
        Expect("s1", "a1");
        Report(weeks);
        Refresh("a", 0, 2, 1);
        Expect("s2", "a2");
        click(periods.PrepareHistory().Single(b => Equals(b.Tag, "s0")));
        click(Open("a"));
        Expect("s2", "a2");
        click(Open("a"));
        click(view.NavBack);
        Expect("s0", "a0");
        click(chat.HistoryButton);
        click(Open("a"));
        Expect("s2", "a2");

        // Local turns can arrive before Claude reports their quota period.
        Load("a", [1, 2, 0], [0, 1]);
        if (periods.SelectedPeriod is not null ||
            !chat.InteractionsGrid.Items.OfType<InteractionRow>().Select(row => row.Key).SequenceEqual(["a2", "a1", "a0"]))
            throw new Exception("Una lectura semanal demorada ocultó el último prompt local o lo mezcló en otra ventana.");
        click(chat.HistoryButton);
        Expect("s1", "a1");
        click(Open("a"));
        Refresh("a", 0, 2, 1);
        Expect("s2", "a2");
        click(periods.Hours);
        Load("a", [2], []);
        if (periods.SelectedPeriod is not null || chat.InteractionsGrid.Items.OfType<InteractionRow>().Single().Key != "a2")
            throw new Exception("La primera lectura pendiente de 5 h debe conservar los prompts locales del chat.");
        Refresh("a", 2);
        Expect("h2", "a2");

        // Desktop may have two balances and no reset timestamp. The activity belongs to
        // calendar weeks, even if an older terminal session had real five-hour windows.
        state.LatestSample = new(now, JsonSerializer.SerializeToElement(new
        {
            accountScope = state.AccountScope, accountComparable = false,
            quota = new { source = "claude-desktop", validUntil = now.AddHours(2),
                windows = new[] { new { pool = "claude", minutes = 300, usedPercent = 24 },
                    new { pool = "claude", minutes = 10080, usedPercent = 36 } } }
        }), false, state.Kind);
        state.LatestSucceeded = true;
        var item = new { reference = "a2", sentAt = Start(2).AddMinutes(15), promptPreview = "Pregunta 2" };
        var project = new { projectReference = "p", project = "Claude Code",
            chats = new[] { new { session = "a", title = "Chat a", items = new[] { item } } } };
        Report(new { windowId = "calendar", pool = "claude", startsAt = Start(2), endsAt = Start(2).AddDays(7),
            hasOfficialWeek = false, active = false, directProjects = new[] { project } });
        click(Open("*"));
        var aggregate = view.AggregateView;
        if (aggregate.AccountPeriods.SelectedPeriod?.Key != "calendar" ||
            aggregate.AccountPeriods.PeriodStatus.Text != "Calendario" ||
            !aggregate.LatestReadingNote.Text.Contains("24 %") || !aggregate.LatestReadingNote.Text.Contains("36 %") ||
            aggregate.UsageHierarchyPanel.Children.Count == 0)
            throw new Exception("Claude Desktop abrió un bloque vacío o perdió los saldos de la cuenta.");
        click(Open("a"));
        Load("a", [2], []);
        Expect("calendar", "a2");
        if (periods.SelectedPeriod?.DisplayValue is not null)
            throw new Exception("El chat heredó el consumo de toda la cuenta de Claude Desktop.");
        var estimate = new { pp = 1.25, method = "desktop-api" };
        var estimated = new { item.reference, item.sentAt, item.promptPreview, estimatedWeekPp = estimate.pp,
            estimateWeek = estimate, statusWeek = "shared" };
        var other = new { reference = "b2", item.sentAt, item.promptPreview, estimatedWeekPp = 2.75,
            estimateWeek = new { pp = 2.75, method = "desktop-api" }, statusWeek = "shared" };
        var split = new { project.projectReference, project.project, estimatedWeekPp = 4,
            chats = new[] { new { session = "a", title = "Chat a", estimatedWeekPp = 1.25, items = new[] { estimated } },
                new { session = "b", title = "Chat b", estimatedWeekPp = 2.75, items = new[] { other } } } };
        Report(new { windowId = "calendar", pool = "claude", startsAt = Start(2), endsAt = Start(2).AddDays(7),
            hasOfficialWeek = false, active = false, directProjects = new[] { split } });
        Load("a", [2], [], [new { pool = "claude", minutes = 10080, status = "shared", estimate }]);
        Expect("calendar", "a2");
        if (periods.SelectedPeriod is not { Value: null, Estimated: 1.25, Account: null } ||
            chat.Latest?.Row.WeeklyQuota.Estimate is not { Pp: 1.25 } share || !share.Method.Contains("Desktop"))
            throw new Exception("El chat no conservó su parte estimada entre informes de Desktop.");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject node) where T : DependencyObject
    {
        if (node is T child) yield return child;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var descendant in Descendants<T>(VisualTreeHelper.GetChild(node, i))) yield return descendant;
    }
}

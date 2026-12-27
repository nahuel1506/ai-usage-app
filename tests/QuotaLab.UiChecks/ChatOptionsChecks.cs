using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Views.Activity;

internal static class ChatOptionsChecks
{
    internal static void Run()
    {
        var chat = new ActivitySingleChatView();
        var grid = chat.InteractionsGrid;
        chat.Measure(new Size(980, 900));
        chat.Arrange(new Rect(0, 0, 980, 900));
        chat.UpdateLayout();
        foreach (var old in new[] { "ColumnOptions", "ColumnsToggle", "FiltersToggle", "SumPrompts", "InteractionFilter", "MeasurementFilter",
            "ModelsButton", "SkillsButton", "TokensButton" })
            if (chat.FindName(old) != null) throw new Exception($"Quedó el control de chat {old}.");
        if (grid.SelectionMode != DataGridSelectionMode.Single || grid.RowDetailsTemplate != null ||
            chat.PromptDateColumn.DisplayIndex != grid.Columns.Count - 1 || chat.PromptQuotaColumn.DisplayIndex != 0 ||
            grid.HeadersVisibility != DataGridHeadersVisibility.None ||
            chat.PromptCostColumn.Visibility != Visibility.Collapsed ||
            chat.PromptTokensColumn.Visibility != Visibility.Collapsed)
            throw new Exception("La lectura rápida prioriza cuota y fecha, con tokens y API a pedido.");
        chat.SetSkillVisibility(true);
        if (chat.PromptSkillsColumn.Visibility != Visibility.Collapsed)
            throw new Exception("La tabla no debe exponer columnas secundarias por defecto.");
        var columns = chat.FindName("ExpandPrompts") as Button ?? throw new Exception("Falta el acceso al detalle por prompt.");
        Program.ClickAndLayout(chat, columns);
        if (grid.HeadersVisibility != DataGridHeadersVisibility.Column || !grid.CanUserSortColumns ||
            grid.Columns.Any(c => c.Visibility != Visibility.Visible || !c.CanUserSort))
            throw new Exception("El detalle por prompt debe permitir ordenar por cuota, texto, skills, tokens, duración, API y fecha.");
        chat.SetSkillVisibility(false);
        if (chat.PromptSkillsColumn.Visibility != Visibility.Collapsed)
            throw new Exception("Se heredaron skills de una ventana anterior.");
        Program.ClickAndLayout(chat, columns);
        if (grid.HeadersVisibility != DataGridHeadersVisibility.None ||
            new[] { chat.PromptCostColumn, chat.PromptDurationColumn, chat.PromptTokensColumn }.Any(c => c.Visibility != Visibility.Collapsed))
            throw new Exception("Volver a la bitácora debe restaurar la lista compacta.");

        foreach (var available in new[] { false, true })
        {
            chat.SetQuotaVisibility(available);
            if ((chat.PromptQuotaColumn.Visibility == Visibility.Visible) != available)
                throw new Exception("La tabla mostró una cuota que el plan no tiene.");
        }

        if (chat.PromptSearch.Visibility != Visibility.Collapsed) throw new Exception("La búsqueda debería abrirse a pedido.");
        chat.FindPrompt.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (chat.PromptSearch.Visibility != Visibility.Visible) throw new Exception("La lupa no abrió el buscador.");
        chat.SearchBox.Text = "algo";
        foreach (var width in new[] { 480, 580, 820, 960, 1520 })
        {
            chat.Measure(new Size(width, 900));
            chat.Arrange(new Rect(0, 0, width, 900));
            chat.UpdateLayout();
            var control = chat.SearchBox;
            if (control.ActualWidth <= 0 || control.TranslatePoint(default, chat).X + control.ActualWidth > width + 1)
                throw new Exception($"La búsqueda del chat se recorta a {width}px.");
            if (chat.SearchBox.Text != "algo")
                throw new Exception("Cambiar de tamaño reinició la búsqueda.");
        }
        CheckRowActivation(chat);
        CheckPageScroll(chat);
        CheckPromptRows();
        CheckSummary();
        CheckChatSeries();
        CheckSkills();
    }

    private static void CheckSummary()
    {
        var chat = new ActivitySingleChatView();
        var shared = new PromptQuotaCell(null, ActivityReading.Shared, "", AccountDelta: 2);
        var estimated = new PromptQuotaCell(null, ActivityReading.Shared, "",
            Estimate: new QuotaEstimate(1.18, false, 0, 0, null));
        var latest = new InteractionRow("last", null, "13:08", "Ajustá la vista", "", "gpt-demo", "Alto", 2, 1000, 1.73, shared, estimated, true, 272000, default);
        var period = new ActivityPeriod("a", "Semana", null, null, true, true, 35, "Detalle del período", Estimated: 45.49, Account: 91);
        chat.ShowSummary(period, new PromptPreview(latest), false);
        chat.InteractionsGrid.ItemsSource = new[] { latest with { Key = "previous" } };
        Program.Layout(chat, 960, 850);
        chat.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Program.Layout(chat, 960, 850);
        if (chat.ChatTotalAmount.Text != "≈ 80,49 %" || chat.LastPromptAmount.Text != "≈ 1,18 %" ||
            chat.LastPromptHeading.Text != "Último prompt" || chat.LastPromptPrice.Text != "US$1,73")
            throw new Exception("La cabecera debe separar el total atribuido y el último prompt sin duplicar estimaciones.");
        if (chat.ChatTotalButton.ToolTip != null || chat.LastPromptButton.ToolTip != null ||
            !Program.Descendants<TextBlock>(chat.ChatSummary).Any(t => t.Text.Contains("9 % disponible")) ||
            Program.Descendants<TextBlock>(chat.ChatTotalButton).Any(t => t == chat.ChatTotalAmount))
            throw new Exception("El saldo de la cuenta debe quedar a la vista y el total del chat fuera del disparador de ayuda.");
        foreach (FrameworkElement part in new FrameworkElement[] { chat.LastPromptButton, chat.InteractionsGrid })
        {
            var marks = Program.Descendants<System.Windows.Shapes.Path>(part).Where(p => p.ActualWidth > 0);
            var text = Program.Descendants<TextBlock>(part).Select(t => t.Text).ToArray();
            if (!Program.Descendants<Image>(part).Any(i => i.Source != null) ||
                !marks.Any(p => p.Data == part.FindResource("IconEffortGeo") && p.Stroke == part.FindResource("AccentPurple")) ||
                marks.Count(p => p.Data == part.FindResource("IconTimerGeo") && p.Stroke == part.FindResource("AccentSecondary")) != 1 ||
                !text.Contains("gpt-demo") || !text.Contains("Alto") || !text.Contains("4 min 32 s"))
                throw new Exception($"La marca de modelo, el esfuerzo y el cronómetro deben verse una vez en {part.Name}.");
        }
        chat.SetSkillVisibility(true);
        Program.ClickAndLayout(chat, chat.ExpandPrompts);
        Program.Layout(chat, 960, 850);
        var durationHeader = Program.Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(chat.InteractionsGrid)
            .Single(h => h.Column == chat.PromptDurationColumn);
        if (Program.Descendants<System.Windows.Shapes.Path>(durationHeader).Count(p => p.ActualWidth > 0 &&
            p.Data == chat.FindResource("IconTimerGeo") && p.Stroke == chat.FindResource("AccentSecondary")) != 1)
            throw new Exception("La tabla ampliada debe identificar la columna de duración con un solo cronómetro.");
        Program.Layout(chat, 365, 650);
        chat.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Program.Layout(chat, 365, 650);
        if (chat.PromptQuotaColumn.ActualWidth < 82 || chat.PromptDateColumn.ActualWidth < 75 ||
            chat.PromptCostColumn.ActualWidth < 78 || chat.PromptSkillsColumn.ActualWidth < 55 ||
            Program.Descendants<ScrollViewer>(chat.InteractionsGrid).First().ScrollableWidth <= 0)
            throw new Exception("La tabla ampliada debe permitir recorrer todas las columnas sin recortar fecha, cuota o importe.");
        Program.ClickAndLayout(chat, chat.ExpandPrompts);
        var detail = Program.ReadDetail(chat.ChatTotalButton);
        if (!detail.Contains("35 %") || !detail.Contains("≈ 45,49 %") || !detail.Contains(period.Hint) ||
            detail.Contains(period.ValueLabel) || detail.Contains(period.AccountLabel) || detail.Contains("9 %"))
            throw new Exception("El total perdió el acceso al desglose.");
        chat.ShowSummary(period with { Current = false }, new PromptPreview(latest), false);
        if (chat.ChatBalance.Text != "9 % sin usar" || chat.ChatUsed.Text != "Cuenta · 91 % usado")
            throw new Exception("El saldo de una ventana cerrada no está disponible en la actual.");
        chat.ShowSummary(period with { Current = false, Account = null }, new PromptPreview(latest with { Weekly = false }), true);
        if (Program.Descendants<TextBlock>(chat.ChatSummary).Any(t => t.Text.Contains("disponible") || t.Text.Contains("sin usar")))
            throw new Exception("Sin lectura de la cuenta, el resto de la cuota del chat no es el saldo.");
        if (chat.LastPromptHeading.Text != "Último del período" || chat.LastPromptAmount.Text != "Compartida")
            throw new Exception("El último del histórico atribuyó la baja conjunta al prompt.");
        chat.ShowSummary(null, null, false);
        if (chat.ChatSummary.Visibility != Visibility.Collapsed || chat.Latest is not null)
            throw new Exception("El historial sin período conservó el último prompt de otra ventana.");
    }

    private static void CheckChatSeries()
    {
        var start = DateTimeOffset.Parse("2026-12-20T14:15:00Z");
        var period = new ActivityPeriod("5h", "5 h", start, start.AddHours(5), true, false, 12.8, "", Estimated: 6.4);
        var shared = new PromptQuotaCell(null, ActivityReading.Shared, "", AccountDelta: 9);
        var estimate = shared with { Estimate = new QuotaEstimate(6.4, false, 0, 0, null) };
        var latest = new InteractionRow("a", start.AddHours(4), "", "Último", "", "demo", "Alto", 2, 1000, 1.73, new(12.8, ActivityReading.Complete, ""), shared, false, 272000, default);
        var previous = latest with { Key = "b", At = start.AddHours(2), ShortQuota = estimate };
        var unknown = latest with { Key = "c", At = start.AddHours(1), ShortQuota = shared };
        var series = ChatQuotaSeries.Create(period, [latest, previous, unknown]);
        if (series.Last != 12.8 || series.Previous != 6.4 || series.FirstEstimatedIndex != 2 ||
            !series.Increments.SequenceEqual(new double?[] { 0, null, 6.4, 0, 12.8 }))
            throw new Exception("El anillo y la curva deben usar los puntos de cuota del chat sin sumar la baja de la cuenta.");
        var zero = latest with { ShortQuota = new(0, ActivityReading.Complete, "") };
        if (ChatQuotaSeries.Create(period with { Value = 0, Estimated = null }, [zero]).Increments is not [0, 0, 0, 0, 0] ||
            ChatQuotaSeries.Create(period with { Value = null, Estimated = null }, [unknown]).Increments.Length != 0 ||
            ChatQuotaSeries.Create(null, [latest, previous]).Increments.Length != 0)
            throw new Exception("Un cero, una lectura compartida sin atribución y el historial no representan la misma cuota.");
        if (ChatQuotaSeries.Create(period, [latest with { At = null }, previous]).Increments.Length != 0 ||
            ChatQuotaSeries.Create(period, [latest]).Increments.Length != 0)
            throw new Exception("Una fecha ausente o un subtotal distinto no permiten dibujar la cuota acumulada completa.");
        var week = period with { End = start.AddDays(7), Weekly = true, Estimated = null };
        var row = latest with { Weekly = true, WeeklyQuota = latest.ShortQuota, At = start.AddDays(6) };
        if (ChatQuotaSeries.Create(week, [row]).Increments is not [0, 0, 0, 0, 0, 0, 12.8])
            throw new Exception("La curva semanal no agrupó las lecturas según los días del período.");
        var now = start.AddHours(2);
        var only = row with { At = now };
        var firstDay = ChatQuotaSeries.Create(week, [only], now);
        if (firstDay.Increments is not [0, 0, 12.8] || firstDay.Labels[0] != "HORA" ||
            firstDay.IntervalLabel(week, 2) != $"{now.ToLocalTime():HH:mm}–{now.AddHours(1).ToLocalTime():HH:mm}" ||
            firstDay.Buckets?.Index(now) != 2)
            throw new Exception("En el primer día semanal, curva y filtro deben usar las horas desde el reinicio.");
        var monthlyStart = start.AddDays(10);
        var crossing = week with { Start = monthlyStart, End = monthlyStart.AddDays(7) };
        var yearEnd = ChatQuotaSeries.Create(crossing, [row with { At = monthlyStart }]);
        if (!yearEnd.Labels.Contains("31 dic") || !yearEnd.Labels.Contains("1 ene"))
            throw new Exception("Una semana que cruza el año tiene que distinguir diciembre de enero.");
        var chat = new ActivitySingleChatView();
        chat.SetChart(firstDay, _ => { });
        chat.ShowSummary(week, new PromptPreview(only), false, firstDay);
        Program.Layout(chat, 900, 580);
        if (chat.LastPromptAmount.Visibility != Visibility.Collapsed || chat.LastPromptHeading.Text != "Único prompt del período" ||
            chat.ChatTotalAmount.Text != "12,8 %" || chat.LastPromptButton.Visibility != Visibility.Visible)
            throw new Exception("Cuando un único prompt explica el total, debe poder abrirse sin repetir el porcentaje.");
        string Explore(int index)
        {
            var point = Program.Descendants<Button>(chat.ChatCurve).ElementAt(index);
            point.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            return chat.CurveValue.Text;
        }
        var lastReading = Explore(2);
        if (lastReading.Contains(week.ValueLabel) || !lastReading.Contains("1 prompt"))
            throw new Exception("En el último punto se explica cuántos prompts hubo sin repetir el total del chat.");
        var mixedPeriod = period with { Value = 14.8 };
        var mixed = ChatQuotaSeries.Create(mixedPeriod, [latest, previous, latest with
        {
            Key = "early", At = start, ShortQuota = new(2, ActivityReading.Complete, "")
        }]);
        chat.SetChart(mixed, _ => { });
        chat.ShowSummary(mixedPeriod, new PromptPreview(latest), false, mixed);
        Program.Layout(chat, 900, 580);
        if (!Explore(0).EndsWith(" · 2 %") || !Explore(2).Contains("≈ 8,4 %") || !Explore(3).Contains("≈ 8,4 %"))
            throw new Exception("El acumulado se vuelve aproximado recién al incorporar la primera estimación.");
        if (chat.LastPromptAmount.Visibility != Visibility.Visible || chat.LastPromptHeading.Text != "Último prompt")
            throw new Exception("Al volver a varios prompts debe reaparecer el consumo del último.");
        var active = period with { Estimated = null };
        var recent = latest with { At = now };
        if (ChatQuotaSeries.Create(active, [recent], now).Increments is not [0, 0, 12.8] ||
            ChatQuotaSeries.Create(active with { Current = false }, [recent], now).Increments is not [0, 0, 12.8, 0, 0])
            throw new Exception("La curva en curso debe terminar en la última lectura, sin proyectar ceros en horas futuras.");
    }

    private static void CheckSkills()
    {
        var from = DateTimeOffset.Parse("2026-12-15T10:00:00Z");
        var turns = JsonSerializer.SerializeToElement(new[] {
            new { reference = "a", kind = "question", skills = new[] {
                new { name = "pruebas-primero", at = from, origin = "manual", evidence = "injected" },
                new { name = "revisar-codigo", at = from.AddHours(5), origin = "unknown", evidence = "read" } } },
            new { reference = "b", kind = "question", skills = new[] {
                new { name = "pruebas-primero", at = from.AddHours(1), origin = "agent", evidence = "read" } } },
        });
        var window = JsonSerializer.SerializeToElement(new { @short = new { turns } });
        var rows = ChatPromptRows.Build(turns.EnumerateArray(), null, false, window,
            new("w", "5 h", 300, from, from.AddHours(5)), null);
        if (!ChatPromptRows.Matches(rows[0], "PRUEBAS-PRIMERO") || ChatPromptRows.Matches(rows[0], "revisar-codigo"))
            throw new Exception("La búsqueda debe limitar las skills a la ventana elegida.");
        if (SkillUsage.Rank(rows) is not [{ Name: "pruebas-primero", Total: 2, Manual: 1, Agent: 1, Unknown: 0 }])
            throw new Exception("El recuento de skills mezcla orígenes o períodos.");
        var all = ChatPromptRows.Build(turns.EnumerateArray(), null, true, default, null, null);
        if (SkillUsage.Rank(all) is not [{ Total: 2 }, { Name: "revisar-codigo", Unknown: 1 }])
            throw new Exception("El historial perdió una skill sin origen.");
    }

    private static void CheckPromptRows()
    {
        var turns = JsonSerializer.SerializeToElement(new object[]
        {
            new { kind = "question", reference = "a", configuredModels = new[] { "Modelo", "Modelo" },
                messages = new[] { new { preview = "Segundo mensaje" } }, reasoningEfforts = new[] { "high" },
                quota = new[] { new { minutes = 10080, status = "observed", deltaPp = 0 } } },
            new { kind = "question", reference = "b", apiCost = new { usd = 1.25, totalRequests = 3, pricedRequests = 2,
                breakdown = new { inputUsd = 0.5, cacheReadUsd = 0.25, cacheWriteUsd = 0, outputUsd = 0.5 } }, quota = new[] { new { minutes = 10080, status = "shared", deltaPp = 4 } } },
            new { kind = "question", reference = "c", quota = new[] { new { minutes = 10080, status = "partial", deltaPp = 2 } } },
            new { kind = "question", reference = "d", observedRequests = 2, tokenSamples = 1, tokensObserved = 150 },
            new { kind = "automatic", reference = "fondo" }
        });
        var rows = ChatPromptRows.Build(turns.EnumerateArray(), null, true, default, null, null);
        if (!rows[3].PartialTokens || rows[3].TokenAmount != "150*" || rows[0].TokenAmount != "—")
            throw new Exception("La cuota de tokens parcial debe distinguirse de la ausencia de datos.");
        if (!rows.Select(r => r.Quota.Status).SequenceEqual(["Medida", "Compartida", "Parcial", "Sin lectura"]) ||
            rows[0].WeeklyQuota.Value != 0 || rows[1].WeeklyQuota.Value.HasValue || rows[2].WeeklyQuota.Value != 2)
            throw new Exception("Los prompts con distintos estados deben convivir sin sumar la actividad automática.");
        if (!rows[1].WeeklyQuota.Text.Contains("4 %") || !rows[1].WeeklyQuota.Text.Contains("cuenta", StringComparison.OrdinalIgnoreCase))
            throw new Exception("La baja compartida debe identificar la cuenta sin sumarse al prompt.");
        var week = JsonSerializer.SerializeToElement(new
        {
            turns = new[] { new { reference = "b", status = "shared", accountDeltaPp = 0 } }
        });
        var selected = ChatPromptRows.Build(turns.EnumerateArray(), null, true, week, new ChatBlockSelection("w", "Semana", 10080), null).Single();
        if (selected.Quota.Text != "Cuenta 0 %" || selected.Quota.Value.HasValue || selected.Quota.Complete)
            throw new Exception("El cero observado de la cuenta en la ventana elegida no se debe atribuir al prompt.");
        var shared = JsonSerializer.SerializeToElement(new
        {
            turns = new[] { new { reference = "b", status = "shared", accountDeltaPp = 3,
                estimate = new { pp = 1.25, method = "calibrated", validation = 4, training = 10, maePp = 0.2 } } }
        });
        var estimated = ChatPromptRows.Build(turns.EnumerateArray(), null, true, shared, new ChatBlockSelection("w", "Semana", 10080), null).Single();
        if (estimated.Quota.Status != "Estimada" || estimated.Quota.Text != "≈ 1,25 %" || estimated.Quota.Value.HasValue ||
            estimated.Quota.Complete || !estimated.Quota.Hint.Contains("0,2 pp") || !estimated.Quota.Hint.Contains("3 %"))
            throw new Exception("La estimación debe distinguir el consumo de cuenta, el error y la cuota medida.");
        var chat = new ActivitySingleChatView();
        var split = JsonSerializer.SerializeToElement(new
        {
            turns = new[] { new { reference = "b", usage = new { observedRequests = 1, tokensObserved = 17, tokenSamples = 1,
                apiCost = new { usd = 0.25, pricedRequests = 1, totalRequests = 1, breakdown = new { inputUsd = 0.25 } } } } }
        });
        var slice = ChatPromptRows.Build(turns.EnumerateArray(), null, true, split, new ChatBlockSelection("w", "Semana", 10080), null).Single();
        if (slice.TotalTokens != 17 || slice.CostUsd != 0.25 || slice.PartialCost || slice.Count != 1 ||
            new PromptInspection(slice, new(false, true), 1).Parts.Single().Amount != 0.25)
            throw new Exception("Un prompt que cruza un reinicio debe mostrar solo las llamadas del tramo seleccionado.");
        var modal = new PromptDetailModalView();
        var unresolved = estimated with
        {
            Model = "MODEL_M792", Effort = "—", CostUsd = null, PartialCost = false,
            ApiCost = JsonSerializer.SerializeToElement(new { missingReasons = new[] { "unpriced-model" } })
        };
        modal.ShowSummary(new(unresolved, new(false, true), null));
        Program.Layout(modal, 980, 860);
        if (!unresolved.ModelAndEffort.Contains("sin identificar") || !unresolved.ModelAndEffort.Contains("M792") ||
            modal.Summary.Cost.Text != "—" || !modal.Summary.PriceNote.Text.Contains("modelo") ||
            modal.Summary.PriceNote.Visibility != Visibility.Visible || Program.Descendants<Image>(modal.Summary.ModelLine).Any())
            throw new Exception("Un código interno sin resolver debe conservar la referencia sin inventar marca ni precio.");
        var newModel = unresolved with { Model = "gpt-ejemplo" };
        modal.ShowSummary(new(newModel, new(false, true), null));
        Program.Layout(modal, 980, 860);
        if (!Program.Descendants<Image>(modal.Summary.ModelLine).Any() || !modal.Summary.PriceNote.Text.Contains("tarifa"))
            throw new Exception("El precio faltante de un modelo nuevo debe distinguirse de una lectura incompleta.");
        var noTokens = newModel with { ApiCost = JsonSerializer.SerializeToElement(new { missingReasons = new[] { "missing-usage" } }) };
        modal.ShowSummary(new(noTokens, new(false, true), null));
        if (!modal.Summary.PriceNote.Text.Contains("tokens") || modal.Summary.PriceNote.Text.Contains("tarifa"))
            throw new Exception("Las llamadas sin tokens no deben confundirse con modelos sin tarifa.");
        modal.ShowSummary(new(estimated, new QuotaAvailability(false, true), null));
        var inspector = modal.Summary;
        if (inspector.Five.Visibility != Visibility.Collapsed || inspector.WeekAmount.Text != "≈ 1,25 %" ||
            inspector.Bar.Children.Count != 3 || inspector.Breakdown.Children.Count != 3 || !estimated.PartialCost ||
            estimated.ApiAmount != "1,25*" || inspector.Cost.Text != "US$1,25 · parcial" || inspector.Metrics.Children.Count != 2)
            throw new Exception("El detalle semanal perdió el desglose parcial o calculó una participación sin total.");
        foreach (var width in new[] { 560, 830, 1280 })
        {
            const double height = 340;
            modal.Measure(new Size(width, height));
            modal.Arrange(new Rect(0, 0, width, height));
            modal.UpdateLayout();
            var card = modal.ModalCard;
            var origin = card.TranslatePoint(default, modal);
            if (Math.Abs(origin.X * 2 + card.ActualWidth - width) > 2 ||
                Math.Abs(origin.Y * 2 + card.ActualHeight - height) > 2 ||
                origin.X < 18 || origin.Y < 18 || card.ActualWidth > 584 ||
                inspector.Body.ViewportHeight <= 0 || inspector.Body.ScrollableHeight <= 0)
                throw new Exception($"El detalle emergente no queda centrado o no se puede recorrer a {width}px.");
        }
        if (rows[0].Model != "Modelo" || !ChatPromptRows.Matches(rows[0], "MODELO") ||
            !ChatPromptRows.Matches(rows[0], "alto") || !ChatPromptRows.Matches(rows[0], "segundo mensaje"))
            throw new Exception("La búsqueda perdió el modelo, el esfuerzo o el texto de los mensajes.");
    }

    internal static void ClickRow(DataGrid grid, int index)
    {
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(index);
        var cell = grid.Columns[1].GetCellContent(row);
        RaiseMouse(cell, Mouse.PreviewMouseDownEvent);
        RaiseMouse(cell, Mouse.PreviewMouseUpEvent);
    }

    private static void RaiseMouse(UIElement target, RoutedEvent signal) =>
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = signal });

    private static void CheckPageScroll(ActivitySingleChatView chat)
    {
        var page = new ScrollViewer { Content = chat, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        page.Measure(new Size(760, 175));
        page.Arrange(new Rect(0, 0, 760, 175));
        page.UpdateLayout();
        var row = (DataGridRow)chat.InteractionsGrid.ItemContainerGenerator.ContainerFromIndex(0);
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
        row.RaiseEvent(wheel);
        if (!wheel.Handled)
        {
            wheel.RoutedEvent = Mouse.MouseWheelEvent;
            row.RaiseEvent(wheel);
        }
        page.UpdateLayout();
        if (page.ScrollableHeight <= 0 || page.VerticalOffset <= 0)
            throw new Exception("La lista de prompts atrapó la rueda e impide llegar al desglose de modelos.");
    }

    private static void CheckRowActivation(ActivitySingleChatView chat)
    {
        var missing = new PromptQuotaCell(null, ActivityReading.Missing, "");
        var row = new InteractionRow("p1", null, "11:00", "Hola", "", "gpt-demo", "Alto", 2, 1000, null, missing, missing, true, null, default);
        var grid = chat.InteractionsGrid;
        var opened = new List<string>();
        chat.PromptRequested += opened.Add;
        grid.ItemsSource = new[] { row, row with { Key = "p2" } };
        grid.SelectedIndex = 1;
        chat.UpdateLayout();
        if (row.Metadata != "gpt-demo · Alto · 2 llamadas · 1 k tokens")
            throw new Exception("Se perdió el modelo, el esfuerzo o el uso de la fila.");
        var first = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
        var second = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(1);
        RaiseMouse(first, Mouse.PreviewMouseDownEvent);
        RaiseMouse(second, Mouse.PreviewMouseUpEvent);
        if (opened.Count != 0) throw new Exception("Seleccionar o arrastrar abrió un prompt.");
        ClickRow(grid, 0);
        if (!opened.SequenceEqual(["p1"]) || !ReferenceEquals(grid.SelectedItem, row))
            throw new Exception("El clic debe abrir una vez el prompt de la fila.");
        using var surface = new System.Windows.Interop.HwndSource(new("Prueba de teclado") { WindowStyle = 0 });
        grid.RaiseEvent(new KeyEventArgs(TestKeyboard.WithCtrl, surface, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        if (opened.Count != 1) throw new Exception("Ctrl+Enter abrió el prompt como si se hubiera pulsado Enter.");
        grid.RaiseEvent(new KeyEventArgs(TestKeyboard.Plain, surface, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        if (!opened.SequenceEqual(["p1", "p1"])) throw new Exception("Enter no abrió el prompt seleccionado.");
    }
}

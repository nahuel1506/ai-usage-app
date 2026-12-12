using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Pricing;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed record ModalPromptContext(
        string Key,
        string? SessionRef,
        string? ChatTitle,
        string? Pool,
        InteractionRow ChatRow);

    private ModalPromptContext? activeModalPrompt;

    private bool HasCurrentSession => Current.PendingSession is null && ActiveSessionOption(Current) is { } session &&
        session.Reference == Current.CurrentInteractions.Text("selectedSession");

    private void OpenPromptModalFromChatRow(InteractionRow row, bool refreshPage = false)
    {
        var session = ActiveSessionOption(Current);
        var prompt = new ModalPromptContext(row.Key, session?.Reference, session?.Label, SelectedChatQuotaPool(), row);
        if (activeModalPrompt?.Key != prompt.Key || activeModalPrompt.SessionRef != prompt.SessionRef)
        {
            PromptDetailModal.ResetDetail();
            Current.ToolsPager.Reset();
            Current.RequestsPager.Reset();
            Current.TurnDetailError = null;
        }
        Current.PromptDetailOpen = true;
        activeModalPrompt = prompt;
        if (refreshPage) RenderPromptPage();
        else UpdateSelectedInteractionDetail();
    }

    private void CloseInteractionDetail(object sender, RoutedEventArgs e)
    {
        var restoreRow = activeModalPrompt?.ChatRow;
        Current.PromptDetailOpen = false;
        Current.TurnDetailRequest = null;
        activeModalPrompt = null;
        var grid = ChatUi?.InteractionsGrid;
        if (ChatUi?.InspectedKey is null) grid?.UnselectAll();
        else if (restoreRow is not null && promptRows.Find(r => r.Key == restoreRow.Key) is { } current)
            InspectPrompt(current);
        PromptDetailModal?.Dismiss(() =>
        {
            if (restoreRow is null || grid?.IsVisible != true ||
                Keyboard.FocusedElement is UIElement target && target.IsVisible && !PromptDetailModal.IsKeyboardFocusWithin) return;
            if (grid.ItemContainerGenerator.ContainerFromItem(restoreRow) is not DataGridRow row) return;
            row.Focus();
        });
    }

    private void NavigatePrevPrompt(object sender, RoutedEventArgs e) => NavigateModalPrompt(-1);
    private void NavigateNextPrompt(object sender, RoutedEventArgs e) => NavigateModalPrompt(1);

    private void NavigateModalPrompt(int delta)
    {
        if (activeModalPrompt?.ChatRow is not { } current) return;
        var index = promptRows.FindIndex(row => row.Key == current.Key);
        var next = index + delta;
        if (index < 0 || next < 0 || next >= promptRows.Count) return;

        var target = promptRows[next];
        var page = next / Current.PromptsPager.PageSize;
        if (page != Current.PromptsPager.Page)
        {
            Current.PromptsPager.Page = page;
            OpenPromptModalFromChatRow(target, refreshPage: true);
            if (ChatUi.InteractionsGrid.SelectedItem is InteractionRow selected)
                ChatUi.InteractionsGrid.ScrollIntoView(selected);
            return;
        }
        ChatUi.InteractionsGrid.SelectedItem = target;
        ChatUi.InteractionsGrid.ScrollIntoView(target);
        OpenPromptModalFromChatRow(target);
    }

    private JsonElement? ActiveModalTurnForBenchmark()
    {
        if (activeModalPrompt is not { } ctx) return null;
        if (Current.TurnDetail.ValueKind == JsonValueKind.Object && Current.TurnDetail.Text("reference") == ctx.Key)
            return InteractionAnalyticsService.TurnForPool(Current.TurnDetail, ctx.Pool);
        return ctx.ChatRow?.Raw;
    }

    private void UpdateSelectedInteractionDetail()
    {
        if (PromptDetailModal is null) return;
        if (!Current.PromptDetailOpen || activeModalPrompt is not { } ctx)
        {
            PromptDetailModal.Dismiss(() => { });
            return;
        }

        // Keep ChatRow synchronized if single-chat grid refreshed in place
        if (ChatUi.InteractionsGrid.SelectedItem is InteractionRow gridRow && gridRow.Key == ctx.Key)
        {
            ctx = ctx with { ChatRow = gridRow };
            activeModalPrompt = ctx;
        }

        var state = Current;
        var detail = InteractionAnalyticsService.TurnForPool(state.TurnDetail, ctx.Pool);
        var matchesRow = detail.ValueKind == JsonValueKind.Object && detail.Text("reference") == ctx.Key &&
            detail.Text("lastRequestAt") == ctx.ChatRow.Raw.Text("lastRequestAt") &&
                detail.Text("endedAt") == ctx.ChatRow.Raw.Text("endedAt") &&
                detail.Count("observedRequests") == ctx.ChatRow.Count;

        var turn = matchesRow ? detail : ctx.ChatRow.Raw;
        var hasTurnObject = turn.ValueKind == JsonValueKind.Object;
        var hasDetails = hasTurnObject && turn.Get("requests").ValueKind == JsonValueKind.Array;

        var modal = PromptDetailModal;
        var origin = state.AvailableSessions.FirstOrDefault(s => s.Reference == ctx.SessionRef);
        var project = origin is null ? null : state.AvailableProjects.FirstOrDefault(p => p.Reference == origin.ProjectReference);
        var title = origin?.Label ?? ctx.ChatTitle;
        modal.ModalChatEyebrowRow.Visibility = VisibleWhen(!string.IsNullOrWhiteSpace(title));
        modal.ModalChatEyebrow.Text = project is null ? title ?? "" : $"{project.RawName ?? project.Label}  ›  {title}";
        modal.ModalChatEyebrow.ToolTip = modal.ModalChatEyebrow.Text;

        var idx = promptRows.FindIndex(row => row.Key == ctx.Key);
        modal.PromptNavGroup.Visibility = VisibleWhen(idx >= 0 && promptRows.Count > 1);
        modal.PromptPosition.Text = idx >= 0 ? $"{Number(idx + 1)} / {Number(promptRows.Count)}" : "";
        modal.PrevPromptBtn.IsEnabled = idx > 0;
        modal.NextPromptBtn.IsEnabled = idx >= 0 && idx < promptRows.Count - 1;

        modal.TurnDetailStatus.Visibility = hasDetails ? Visibility.Collapsed : Visibility.Visible;
        if (!hasDetails)
        {
            modal.TurnDetailStatus.Text = state.TurnDetailError == ctx.Key ? "No se pudo cargar el detalle de llamadas."
                : state.Active is null || state.Stopping ? "Reanudá el monitor para consultar las llamadas."
                : "Cargando prompt completo, llamadas y herramientas…";
            if (state.TurnDetailError != ctx.Key) _ = RequestTurnDetailAsync(state, ctx.Key);
        }
        else if (matchesRow && state.TurnDetailRevision != state.ChatRevision && state.TurnDetailError != ctx.Key)
            _ = RequestTurnDetailAsync(state, ctx.Key);

        modal.Open();

        var question = turn.Text("kind") == "question";
        modal.BenchmarkUsePrompt.Visibility = VisibleWhen(hasTurnObject && question && turn.Date("sentAt").HasValue && turn.Date("endedAt").HasValue);
        var sent = turn.Date("sentAt");
        var requests = turn.Rows("requests").ToArray();
        var observedCalls = turn.Count("observedRequests") ?? (hasDetails ? requests.LongLength : null);
        var steps = observedCalls ?? 0;
        var delegated = turn.Count("childRequests") ?? 0;
        var messages = turn.Rows("messages").ToArray();

        var fullPromptText = question ? CleanPromptPreview(turn.Text("promptFullText") ?? turn.Text("promptPreview") ?? ctx.ChatRow.Label) : "";

        modal.InteractionTitle.Text = question
            ? (sent is { } st ? $"Prompt · {LocalTime(st)}" : "Prompt")
            : $"Ejecución automática · {(sent is { } ast ? LocalTime(ast) : ctx.ChatRow.Time)}";
        modal.PromptTextCard.Visibility = VisibleWhen(question && !string.IsNullOrWhiteSpace(fullPromptText));
        if (modal.PromptFullTextBox.Text != fullPromptText)
        {
            modal.PromptFullTextBox.Text = fullPromptText;
            modal.PromptFullTextBox.CaretIndex = 0;
            modal.CopyPromptLabel.Text = "Copiar";
        }
        modal.CopyPromptBtn.ToolTip = messages.Length > 1 ? "Copiar el mensaje inicial" : "Copiar el prompt completo";
        modal.MessageHeading.Text = messages.Length > 1 ? $"Tus mensajes ({messages.Length})" : "Tu mensaje";

        modal.InteractionChips.Children.Clear();
        AddModelMeta(ctx.ChatRow.Model, ctx.ChatRow.Effort);

        modal.TurnMessagesPanel.Children.Clear();
        modal.TurnMessagesPanel.Visibility = VisibleWhen(messages.Length > 1);
        // The first message is already displayed in the selectable prompt above.
        foreach (var message in messages.Skip(1))
        {
            var time = message.Date("sentAt");
            var label = time.HasValue ? $"Mensaje adicional · {LocalTime(time.Value)}" : "Mensaje adicional";
            modal.TurnMessagesPanel.Children.Add(new TextBlock
            {
                Text = label, Style = Ui.FindStyle("Meta"), Margin = new Thickness(0, 14, 0, 4)
            });
            modal.TurnMessagesPanel.Children.Add(new TextBox
            {
                Text = CleanPromptPreview(message.Text("fullText") ?? message.Text("preview")),
                Style = (Style)modal.FindResource("MessageText")
            });
        }
        if (hasTurnObject) RenderPromptTechnicalData(turn, observedCalls, delegated);

        var activePool = ctx.Pool;
        if (activeProvider == ProviderKind.Antigravity && string.IsNullOrWhiteSpace(activePool) && hasTurnObject)
            activePool = InteractionAnalyticsService.ChatTurnPools(turn).FirstOrDefault() ?? AggregatePool;
        var poolTitle = activePool == "claude_gpt" ? "Claude / GPT" : activeProvider == ProviderKind.Antigravity ? "Gemini" : null;
        modal.ShortImpactTitle.Text = poolTitle is null ? "Cuota de 5 horas" : $"{poolTitle} · 5 h";
        modal.WeekImpactTitle.Text = poolTitle is null ? "Cuota semanal" : $"{poolTitle} · Semanal";

        var quota = ChatQuota();
        modal.ImpactStrip.Visibility = VisibleWhen(quota.Any);
        modal.ShortImpactCard.Visibility = VisibleWhen(quota.HasFiveHours);
        modal.WeekImpactCard.Visibility = VisibleWhen(quota.HasWeekly);
        modal.ShortImpactCol.Width = new GridLength(quota.HasFiveHours ? 1 : 0, GridUnitType.Star);
        modal.WeekImpactCol.Width = new GridLength(quota.HasWeekly ? 1 : 0, GridUnitType.Star);

        SetImpact(InteractionAnalyticsService.TurnImpact(turn, 300, activePool), turn.Text("status") == "end-unobserved", modal.ShortImpactCard,
            modal.ShortImpact, modal.ShortReadings, modal.ShortExplanation);
        SetImpact(InteractionAnalyticsService.TurnImpact(turn, 10080, activePool), turn.Text("status") == "end-unobserved", modal.WeekImpactCard,
            modal.WeekImpact, modal.WeekReadings, modal.WeekExplanation);

        // When the selected period clips a turn, keep the same value as the row.
        // The full-turn reading remains available in the tooltip.
        if (state.SelectedChatBlock is { CalendarWeek: false } block)
        {
            var row = ctx.ChatRow;
            if (block.Minutes == 300 && quota.HasFiveHours)
                SetSliceImpact(row.ShortQuota, modal.ShortImpactCard, modal.ShortImpact, modal.ShortReadings, modal.ShortExplanation);
            if (quota.HasWeekly)
                SetSliceImpact(row.WeeklyQuota, modal.WeekImpactCard, modal.WeekImpact, modal.WeekReadings, modal.WeekExplanation);
        }

        var tools = hasTurnObject ? turn.Rows("toolCalls").ToArray() : [];
        var toolCount = hasTurnObject ? (turn.Count("observedTools") ?? 0) : 0;
        modal.ToolsTab.Visibility = VisibleWhen(tools.Length > 0);
        modal.ToolsTab.Header = $"Herramientas ({Number(Math.Max(toolCount, tools.Length))})";
        modal.ToolsCoverage.Visibility = VisibleWhen(toolCount > tools.Length);
        modal.ToolsCoverage.Text = $"Se muestran las últimas {Number(tools.Length)} de {Number(toolCount)} invocaciones.";

        var (toolsPageRaw, _) = Current.ToolsPager.Slice(tools);
        modal.InteractionToolGrid.ItemsSource = toolsPageRaw.Select(tool => (object)new
        {
            Time = tool.Date("at") is { } at ? ClockTime(at) : "—",
            Actor = tool.Text("actor"),
            Name = tool.Text("name"),
        }).ToArray();
        Paginator.RenderBar(modal.ToolsPagerBar, modal.ToolsPager, modal.ToolsPageInfo,
            tools.Length, Current.ToolsPager, Paginator.TableSizes, UpdateSelectedInteractionDetail);

        RenderPromptAgents(turn, activePool, quota, steps, delegated);
        RenderPromptTimeline(turn, hasDetails, activePool, quota);
        modal.CallsTab.Header = "Llamadas";
        modal.CallsTab.Visibility = VisibleWhen(requests.Length > 0);
        modal.CallsCoverage.Visibility = VisibleWhen(steps > requests.Length);
        modal.CallsCoverage.Text = $"Se muestran las últimas {Number(requests.Length)} de {Number(steps)} llamadas.";
        modal.DetailTabs.Visibility = VisibleWhen(hasTurnObject);
        modal.UpdateExecutionViews();
        var (reqsPageRaw, _) = Current.RequestsPager.Slice(requests);
        modal.RequestsGrid.ItemsSource = reqsPageRaw.Select(request =>
        {
            var parts = TokenComposition.Read(request);
            var ctxTok = request.Count("contextTokens");
            var isLong = request.Text("tier") == "long-context";
            var rawKind = request.Text("kind");
            return (object)new
            {
                Time = request.Date("at")?.ToLocalTime().ToString("HH:mm:ss", Locale) ?? "—",
                Model = request.Text("model") ?? "—",
                Kind = request.Text("actor") ?? (rawKind switch
                {
                    "first" => "1.º paso",
                    "followup" => "Iteración",
                    "related" => "Subagente",
                    _ => "Paso",
                }),
                KindHint = rawKind switch
                {
                    "first" => "Primera ida al modelo al recibir tu prompt.",
                    "followup" => "Vuelta extra al modelo tras leer archivos, ejecutar comandos o editar código.",
                    "related" => "Llamada vinculada a este mensaje por los registros locales.",
                    _ => "Ida al modelo registrada para este prompt.",
                },
                Context = ctxTok is { } tokens ? ShortNumber(tokens) + (isLong ? " (largo)" : "") : "—",
                Input = parts.Samples > 0 ? Number(parts.FreshInput) : "—",
                Cache = parts.Samples > 0 ? Number(parts.Cache) : "—",
                Output = parts.Samples > 0 ? Number(parts.Output) : "—",
                Reasoning = request.Get("usage").Count("reasoning_output_tokens") is { } reasoning ? Number(reasoning) : "—",
            };
        }).ToArray();
        Paginator.RenderBar(modal.RequestsPagerBar, modal.RequestsPager, modal.RequestsPageInfo,
            requests.Length, Current.RequestsPager, Paginator.TableSizes, UpdateSelectedInteractionDetail);
    }

    private void RenderPromptAgents(JsonElement turn, string? activePool, QuotaAvailability quota, long steps, long delegated)
    {
        var modal = PromptDetailModal;
        var actors = turn.Rows("activity").ToArray();
        var subagents = actors.Count(actor => actor.Text("kind") == "subagent");
        // The collector only assigns isolated readings to the sole agent using a pool.
        // These always describe the full turn, even when the prompt was opened from a window.
        IEnumerable<JsonElement> ActorQuota(JsonElement actor) => actor.Rows("quota").Where(impact =>
            InteractionAnalyticsService.MatchesPool(impact, activePool) &&
            (impact.Count("minutes") == 300 && quota.HasFiveHours || impact.Count("minutes") == 10080 && quota.HasWeekly) &&
            impact.Number("deltaPp") is >= 0);
        var hasPerActorQuota = actors.Any(actor => ActorQuota(actor).Any());
        var showActorsSection = actors.Length > 1 || subagents > 0 || delegated > 0 || hasPerActorQuota;
        modal.ActorQuotaColumn.Visibility = VisibleWhen(hasPerActorQuota);
        modal.ActorQuotaNote.Visibility = VisibleWhen(!hasPerActorQuota);
        modal.InteractionActivity.Text = delegated > 0 && delegated <= steps
            ? $"Llamadas del agente principal · {Number(steps - delegated)}   /   Delegadas · {Number(delegated)}"
            : "";
        modal.InteractionActivity.ToolTip = "Las lecturas corresponden a la cuenta y pueden incluir actividad simultánea de otro dispositivo.";
        modal.AgentsTab.Header = subagents == 0 ? "Agentes" : $"Agentes ({Number(actors.Length)})";
        modal.AgentsTab.Visibility = VisibleWhen(showActorsSection);
        modal.InteractionActors.ItemsSource = actors.Select(actor =>
        {
            var first = actor.Date("firstAt");
            var last = actor.Date("lastAt");
            var tokens = actor.Get("tokens");
            var readings = ActorQuota(actor).Select(impact =>
                $"{WindowName(impact.Count("minutes"))} · {Percent(impact.Number("deltaPp"))}").ToArray();
            return new
            {
                Actor = actor.Text("label"),
                Models = InteractionAnalyticsService.JoinLabels(actor, "models"),
                Time = first is null ? "—" : first == last || last is null
                    ? ClockTime(first.Value) : $"{ClockTime(first.Value)} → {ClockTime(last.Value)}",
                Calls = Number(actor.Count("calls")),
                Tokens = tokens.Count("tokenSamples") is > 0 ? ShortNumber(tokens.Count("tokensObserved")) : "—",
                Quota = readings.Length > 0 ? string.Join(" · ", readings) : "—",
            };
        }).ToArray();
    }

    private void RenderPromptTechnicalData(JsonElement turn, long? calls, long delegated)
    {
        var modal = PromptDetailModal;
        var steps = calls ?? 0;
        modal.DurationValue.Text = PromptDuration(turn.Count("durationMs"));
        modal.DurationValue.ToolTip = turn.Date("startedAt") is { } start && turn.Date("endedAt") is { } end
            ? $"{LocalTime(start)} → {LocalTime(end)}"
            : null;
        var delegation = delegated == 1 ? "1 delegada" : $"{Number(delegated)} delegadas";
        modal.CallsValue.Text = calls is { } count ? Number(count) + (delegated > 0 ? $" · {delegation}" : "") : "—";
        modal.CallsValue.ToolTip = "Total de llamadas al modelo, incluidas las delegadas.";

        var turnTotalTokens = turn.Count("tokensObserved") ?? 0;
        var apiCost = turn.Get("apiCost");
        var maxCtxTok = turn.Count("maxContextTokens");
        if (turn.Get("maxContextTokens").ValueKind == JsonValueKind.Undefined &&
            apiCost.Count("maxContextTokens") is > 0 and var legacyContext)
            maxCtxTok = legacyContext;
        modal.ContextValue.Text = maxCtxTok is { } maximum ? $"{ShortNumber(maximum)} tokens" : "—";

        var parts = TokenComposition.Read(turn);
        modal.CacheReuseValue.Text = parts.Context > 0 ? Percent(100.0 * parts.CacheRead / parts.Context) : "—";
        modal.CacheReuseValue.ToolTip = parts.Context > 0
            ? $"{Number(parts.CacheRead)} tokens leídos de caché sobre {Number(parts.Context)} tokens de entrada con desglose."
            : "Requiere un desglose de los tokens de entrada.";

        var counted = turn.Count("tokenSamples") ?? 0;
        modal.InteractionTokens.Text = counted == 0 ? "Sin lectura de tokens" : $"{ShortNumber(turnTotalTokens)} tokens";
        modal.TokenNote.Text = parts.Samples < counted
            ? $"Desglose parcial · {Number(parts.Samples)} de {Number(steps)} llamadas con partes comparables."
            : counted > 0 && counted < steps
                ? $"Total parcial · {Number(counted)} de {Number(steps)} llamadas con datos de tokens."
                : "";
        modal.TokenNote.Visibility = VisibleWhen(modal.TokenNote.Text.Length > 0);
        modal.InteractionTokens.ToolTip = calls.HasValue
            ? $"{Number(counted)} de {Number(steps)} llamadas con lectura de tokens"
            : "";
        if (parts.Samples > 0)
            modal.InteractionTokens.ToolTip += $"\nEntrada {Number(parts.FreshInput)} · Lectura de caché {Number(parts.CacheRead)} · Escritura {Number(parts.CacheWrite)}"
                + $"\nSalida {Number(parts.Output)} · Razonamiento {Number(parts.Reasoning)}";
        modal.BarInputCol.Width = new GridLength(parts.FreshInput, GridUnitType.Star);
        modal.BarCacheCol.Width = new GridLength(parts.Cache, GridUnitType.Star);
        modal.BarOutputCol.Width = new GridLength(parts.Output, GridUnitType.Star);
        modal.BarReasonCol.Width = new GridLength(parts.Reasoning, GridUnitType.Star);

        modal.TokenBarLegend.Children.Clear();
        void AddLegendDot(string brushKey, string label, long countVal)
        {
            if (countVal <= 0) return;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new Border
            {
                Width = 7.5, Height = 7.5, CornerRadius = new CornerRadius(2),
                Background = Ui.Theme(brushKey), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            sp.Children.Add(new TextBlock
            {
                Text = $"{label}  {ShortNumber(countVal)}", ToolTip = Number(countVal), FontSize = 13, Foreground = Ui.Theme("TextMuted"), VerticalAlignment = VerticalAlignment.Center,
            });
            modal.TokenBarLegend.Children.Add(sp);
        }
        AddLegendDot("AccentPrimary", "Entrada", parts.FreshInput);
        AddLegendDot("AccentSecondary", "Caché", parts.Cache);
        AddLegendDot("AccentAmber", "Salida", parts.Output);
        AddLegendDot("AccentPurple", "Razonamiento", parts.Reasoning);

        var coverage = ApiPriceCoverage.Read(turn);
        modal.InteractionApiCost.Text = $"Equivalente API · {Money(coverage.Usd)}";
        var costs = new List<string>();
        if (coverage.IsPartial)
            costs.Add($"Subtotal · {coverage.CoverageLabel}");
        else if (coverage.Usd is null && coverage.CoverageLabel is { } available)
            costs.Add(available);
        if (coverage.Usd.HasValue)
        {
            foreach (var part in PromptInspection.CostParts(apiCost))
                costs.Add($"{part.Label} {part.Price}");
            if (apiCost.Number("cacheSavingsUsd") is > 0 and var savings) costs.Add($"Ahorro de caché {Money(savings)}");
            if (apiCost.Count("longContextRequests") is > 0 and var longContexts)
                costs.Add($"{Number(longContexts)} con tarifa de contexto largo");
        }
        modal.InteractionCostBreakdown.Text = string.Join(" · ", costs);
        modal.InteractionCostBreakdown.Visibility = VisibleWhen(costs.Count > 0);
        modal.TokenBar.Visibility = VisibleWhen(modal.TokenBarLegend.Children.Count > 0);
    }

    private static void SetSliceImpact(PromptQuotaCell slice, Border card, TextBlock amount, TextBlock readings, TextBlock explanation)
    {
        var fullAmount = amount.Text;
        var fullTip = card.ToolTip as string;
        if (slice.Estimate is { } estimate)
        {
            if (fullAmount == estimate.Amount && explanation.Text.Contains(estimate.Method)) return;
            ShowEstimate(estimate, slice.AccountDelta, card, amount, explanation);
            readings.Visibility = Visibility.Collapsed;
            card.ToolTip = $"{slice.Hint}\n\nTurno completo · {fullAmount}\n{fullTip}";
            return;
        }
        SetImpactValue(amount, slice.AccountDelta ?? slice.Value, slice.IsShared);
        if (slice.CrossedReset) amount.Text = slice.Text;
        if (fullAmount == amount.Text && slice.Status != "Parcial") return;
        if (fullAmount == amount.Text && readings.Visibility == Visibility.Visible)
            readings.Text = $"Turno completo · {readings.Text}";
        else
            readings.Visibility = Visibility.Collapsed;
        explanation.Visibility = Visibility.Visible;
        explanation.Text = slice.IsShared ? "Compartida · ventana elegida" :
            slice.Status == "Parcial" ? "Parcial · ventana elegida" : "Ventana elegida";
        card.ToolTip = $"{slice.Hint}\n\nTurno completo · {fullAmount}\n{fullTip}";
    }

    private static void ShowEstimate(QuotaEstimate estimate, double? account, Border card, TextBlock amount, TextBlock explanation)
    {
        amount.FontSize = 20;
        amount.Text = estimate.Amount;
        amount.SetResourceReference(TextBlock.ForegroundProperty, "AccentPrimary");
        explanation.Text = $"Estimada · {estimate.Method}\nCuenta {Percent(account)} en conjunto\n{estimate.Reliability}";
        explanation.TextWrapping = TextWrapping.Wrap;
        explanation.Visibility = Visibility.Visible;
        card.ToolTip = $"{estimate.Hint}\n{card.ToolTip}";
    }

    private static void SetImpactValue(TextBlock amount, double? delta, bool isShared)
    {
        amount.FontSize = isShared || delta is null ? 15 : 22;
        amount.Text = (isShared, delta) switch
        {
            (true, not null) => $"Cuenta {Percent(delta)}",
            (true, _) => "Compartida",
            (_, null) => "Sin lectura",
            (_, 0) => "0 %",
            _ => $"Bajó {Percent(delta)}",
        };
        if (isShared || delta is null or 0)
            amount.SetResourceReference(TextBlock.ForegroundProperty, isShared ? "AccentAmber" : "TextMuted");
        else
            amount.SetResourceReference(TextBlock.ForegroundProperty, amount.Name == "WeekImpact" ? "AccentSecondary" : "AccentPrimary");
    }

    private void AddModelMeta(string model, string effort)
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 2),
        };
        sp.Children.Add(new TextBlock { Text = model, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Theme("TextPrimary"), VerticalAlignment = VerticalAlignment.Center });
        if (!string.IsNullOrWhiteSpace(effort) && effort != "—")
            sp.Children.Add(new TextBlock { Text = $" · {effort}", FontSize = 12, Foreground = Ui.Theme("TextMuted"), VerticalAlignment = VerticalAlignment.Center });
        PromptDetailModal.InteractionChips.Children.Add(sp);
    }

    private async Task RequestTurnDetailAsync(ProviderState state, string key)
    {
        if (state.ChatRevision <= 0 || state.Stopping || state.Active is not { } process ||
            (state.TurnDetailRequest is { } pending && pending.Key == key && pending.Revision == state.ChatRevision)) return;
        var id = (++turnDetailSequence).ToString(CultureInfo.InvariantCulture);
        var revision = state.ChatRevision;
        state.TurnDetailRequest = (key, id, revision);
        try
        {
            await SendMonitorCommandAsync(state, process, FormattableString.Invariant($"turn {key} {id} {revision}"));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            if (state.TurnDetailRequest?.Id != id) return;
            state.TurnDetailRequest = null;
            state.TurnDetailError = key;
            if (state.Kind == activeProvider) UpdateSelectedInteractionDetail();
        }
    }

    private static void SetImpact(JsonElement impact, bool endUnobserved, Border card, TextBlock amount, TextBlock readings, TextBlock explanation)
    {
        var before = impact.Get("before");
        var after = impact.Get("after");
        var others = impact.Count("otherTurns") ?? 0;
        var status = impact.Text("status");
        var delta = impact.Number("deltaPp");
        var isShared = status == "shared" || others > 0;
        var fluctuated = impact.Get("fluctuated").ValueKind == JsonValueKind.True;

        if (impact.Get("crossedReset").ValueKind == JsonValueKind.True)
        {
            SetImpactValue(amount, null, isShared);
            if (!isShared) amount.Text = "Reinicio";
            readings.Visibility = Visibility.Collapsed;
            explanation.Visibility = Visibility.Visible;
            explanation.Text = "Consultá cada ventana por separado.";
            card.ToolTip = "El turno cruzó un reinicio. Los porcentajes corresponden a cuotas distintas.";
            return;
        }
        SetImpactValue(amount, status is "partial" or "observed" or "shared" ? delta : null, isShared);

        var first = ChatPromptRows.AvailableReading(before);
        var last = ChatPromptRows.AvailableReading(after);
        readings.Text = (first, last) switch
        {
            (not null, not null) => $"{first} → {last} disponible",
            (not null, null) => $"Una lectura · {first} disponible",
            (null, not null) => $"Una lectura · {last} disponible",
            _ => "",
        };
        readings.Visibility = string.IsNullOrEmpty(readings.Text) ? Visibility.Collapsed : Visibility.Visible;

        explanation.Text = status switch
        {
            "discontinuity" => "Lecturas incompatibles",
            "unavailable" or null => "Sin lecturas comparables",
            "coverage-incomplete" => "Cobertura incompleta",
            "shared" => others > 0 ? $"Cuenta · {Number(others + 1)} turnos simultáneos" : "Actividad simultánea",
            "partial" when isShared => "Compartida · parcial",
            "partial" => endUnobserved ? "En curso · parcial" : fluctuated ? "Parcial · baja neta" : "Parcial",
            _ when isShared => "Compartida en la cuenta",
            _ when delta == 0 => "Sin cambio",
            _ => fluctuated ? "Parcial · baja neta" : "Medida",
        };

        if (isShared && delta.HasValue)
            explanation.Text = status == "partial" ? "Compartida · lectura parcial" : "Compartida entre varios turnos";
        explanation.Visibility = VisibleWhen(readings.Visibility != Visibility.Visible || explanation.Text != "Medida");
        var tipParts = new List<string>();
        if (before.Date("at") is { } bt && after.Date("at") is { } at)
            tipParts.Add($"Lecturas · {first ?? "—"} → {last ?? "—"} ({ClockTime(bt)} → {ClockTime(at)})");
        var longNote = status switch
        {
            "discontinuity" => "Ventana reiniciada o cambio de cuenta entre lecturas.",
            "unavailable" or null => "Faltan lecturas comparables antes y después del prompt.",
            "coverage-incomplete" => "Faltan registros locales en ese tramo para atribuir la baja.",
            "shared" => $"Coincide con {others} {(others == 1 ? "otra ejecución local" : "otras ejecuciones locales")}. La baja corresponde a la cuenta en conjunto.",
            "partial" when isShared => "Lecturas parciales con actividad simultánea en el mismo grupo de cuota.",
            "partial" => endUnobserved ? "Prompt en curso o lectura parcial." : "Medición parcial del tramo.",
            _ when delta == 0 => "Mismo porcentaje disponible antes y después del prompt.",
            _ => "Baja medida entre dos lecturas comparables que rodean el prompt.",
        };
        tipParts.Add(longNote);
        if (fluctuated)
            tipParts.Add("La cuota fluctuó entre lecturas. Se muestra la baja neta.");
        card.ToolTip = string.Join("\n", tipParts);
        if (QuotaEstimate.Read(impact) is { } estimate)
            ShowEstimate(estimate, delta, card, amount, explanation);
    }
}

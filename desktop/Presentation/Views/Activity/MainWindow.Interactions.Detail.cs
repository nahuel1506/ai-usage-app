using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed record ModalPromptContext(
        string Key,
        string? SessionRef,
        string? ChatTitle,
        string? Pool,
        InteractionRow? ChatRow,
        JsonElement? ExplorerItem);

    private ModalPromptContext? activeModalPrompt;

    private void RenderSessionComparison()
    {
        var hasChat = Current.PendingSession is null &&
            ActiveSessionOption(Current) is { } session &&
            session.Reference == Current.CurrentInteractions.Text("selectedSession");
        var compRows = hasChat ? Current.CurrentInteractions.Rows("sessionModelComparison").ToArray() : [];
        ChatUi.SessionComparisonCard.Visibility = compRows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChatUi.SessionComparisonEmpty.Visibility = hasChat && compRows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ChatUi.SessionCompChartPanel.Visibility = compRows.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (ChatUi.SessionCompHeader is not null)
            ChatUi.SessionCompHeader.Text = compRows.Length > 0
                ? $"Modelos usados en este chat ({compRows.Length} {(compRows.Length == 1 ? "configuración" : "configuraciones")})"
                : "Modelos usados en este chat";
        var (pagedCompRaw, _) = Current.SessionCompPager.Slice(compRows);
        ChatUi.SessionCompGrid.ItemsSource = FormatComparisonRows(pagedCompRaw);
        Paginator.RenderBar(ChatUi.SessionCompPagerBar, ChatUi.SessionCompPager, ChatUi.SessionCompPageInfo,
            compRows.Length, Current.SessionCompPager, Paginator.CompactTableSizes, RenderSessionComparison);
        if (ChatUi.SessionCompChart.IsVisible)
        {
            var quota = Current.QuotaFor(SelectedChatQuotaPool());
            ChartRenderer.DrawModelComparisonChart(ChatUi.SessionCompChart, ChatUi.SessionCompEmpty, compRows,
                quota.HasFiveHours ? "drop5h" : "dropWeek", quota);
        }
    }

    private void SelectInteraction(object sender, SelectionChangedEventArgs e)
    {
        if (suppressPromptSelection) return;
        if (ChatUi.InteractionsGrid.SelectedItem is InteractionRow row)
        {
            OpenPromptModalFromChatRow(row);
        }
    }

    private void OpenPromptModalFromChatRow(InteractionRow row)
    {
        Current.PromptDetailOpen = true;
        if (lastOpenedPromptKey != row.Key)
        {
            Current.ToolsPager.Reset();
            Current.RequestsPager.Reset();
            Current.TurnDetailError = null;
        }
        lastOpenedPromptKey = row.Key;
        activeModalPrompt = new ModalPromptContext(
            row.Key,
            Current.SelectedChatFilter is { Length: > 0 } s && s != "*" ? s : null,
            ActiveSessionOption(Current)?.Label,
            SelectedChatQuotaPool(),
            row,
            null);
        UpdateSelectedInteractionDetail();
    }

    private void OpenPromptFromExplorer(string? turnReference, string? sessionRef, string? chatTitle, JsonElement item, string? pool)
    {
        if (string.IsNullOrWhiteSpace(turnReference))
        {
            if (!string.IsNullOrWhiteSpace(sessionRef))
                OpenChatFromExplorer(sessionRef);
            return;
        }

        Current.PromptDetailOpen = true;
        if (lastOpenedPromptKey != turnReference)
        {
            Current.ToolsPager.Reset();
            Current.RequestsPager.Reset();
            Current.TurnDetailError = null;
        }
        lastOpenedPromptKey = turnReference;
        activeModalPrompt = new ModalPromptContext(
            turnReference,
            sessionRef,
            chatTitle,
            pool ?? (activeProvider == ProviderKind.Antigravity ? Current.PrimaryQuotaPool : activeProvider == ProviderKind.ClaudeCode ? "claude" : null),
            null,
            item);
        UpdateSelectedInteractionDetail();
    }

    private void ClickInteractionRow(object sender, MouseButtonEventArgs e)
    {
        if (Ui.FindClickedRowItem<InteractionRow>(e.OriginalSource as DependencyObject) is { } clicked)
        {
            if (Current.PromptDetailOpen && clicked.Key == lastOpenedPromptKey)
            {
                CloseInteractionDetail(sender, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (ReferenceEquals(ChatUi.InteractionsGrid.SelectedItem, clicked))
            {
                OpenPromptModalFromChatRow(clicked);
                e.Handled = true;
            }
        }
    }

    private void CloseInteractionDetail(object sender, RoutedEventArgs e)
    {
        Current.PromptDetailOpen = false;
        Current.TurnDetailRequest = null;
        activeModalPrompt = null;
        lastOpenedPromptKey = null;
        suppressPromptSelection = true;
        try { if (ChatUi?.InteractionsGrid is not null) ChatUi.InteractionsGrid.SelectedItem = null; }
        finally { suppressPromptSelection = false; }
        if (PromptDetailModal is not null) PromptDetailModal.Visibility = Visibility.Collapsed;
    }

    private void OpenParentChatFromModal(object sender, RoutedEventArgs e)
    {
        var sessionRef = activeModalPrompt?.SessionRef
            ?? (Current.TurnDetail.ValueKind == JsonValueKind.Object ? Current.TurnDetail.Text("session") : null);
        CloseInteractionDetail(sender, e);
        if (!string.IsNullOrWhiteSpace(sessionRef))
            OpenChatFromExplorer(sessionRef);
    }

    private void NavigatePrevPrompt(object sender, RoutedEventArgs e) => NavigateModalPrompt(-1);
    private void NavigateNextPrompt(object sender, RoutedEventArgs e) => NavigateModalPrompt(1);

    private void NavigateModalPrompt(int delta)
    {
        if (activeModalPrompt?.ChatRow is null || ChatUi.InteractionsGrid.ItemsSource is not IList<InteractionRow> rows || rows.Count == 0)
            return;
        var idx = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Key == activeModalPrompt.Key) { idx = i; break; }
        }
        var next = idx + delta;
        if (idx < 0 || next < 0 || next >= rows.Count) return;
        suppressPromptSelection = true;
        try { ChatUi.InteractionsGrid.SelectedItem = rows[next]; }
        finally { suppressPromptSelection = false; }
        OpenPromptModalFromChatRow(rows[next]);
    }

    private JsonElement? ActiveModalTurnForBenchmark()
    {
        if (activeModalPrompt is not { } ctx) return null;
        if (Current.TurnDetail.ValueKind == JsonValueKind.Object && Current.TurnDetail.Text("reference") == ctx.Key)
            return Current.TurnDetail;
        return ctx.ChatRow?.Raw;
    }

    private void UpdateSelectedInteractionDetail()
    {
        if (PromptDetailModal is null) return;
        if (!Current.PromptDetailOpen || activeModalPrompt is not { } ctx)
        {
            PromptDetailModal.Visibility = Visibility.Collapsed;
            return;
        }

        // Keep ChatRow synchronized if single-chat grid refreshed in place
        if (ctx.ChatRow is not null && ChatUi.InteractionsGrid.SelectedItem is InteractionRow gridRow && gridRow.Key == ctx.Key)
        {
            ctx = ctx with { ChatRow = gridRow };
            activeModalPrompt = ctx;
        }

        var state = Current;
        var detail = state.TurnDetail;
        var matchesRow = detail.ValueKind == JsonValueKind.Object && detail.Text("reference") == ctx.Key &&
            (ctx.ChatRow is null || (
                detail.Text("lastRequestAt") == ctx.ChatRow.Raw.Text("lastRequestAt") &&
                detail.Text("endedAt") == ctx.ChatRow.Raw.Text("endedAt") &&
                detail.Count("observedRequests") == ctx.ChatRow.Count));

        var turn = matchesRow ? detail : (ctx.ChatRow?.Raw ?? default);
        var hasTurnObject = turn.ValueKind == JsonValueKind.Object;
        var hasDetails = hasTurnObject && turn.Get("requests").ValueKind == JsonValueKind.Array;

        var modal = PromptDetailModal;
        var fromExplorer = ctx.ChatRow is null;
        var sessionTarget = ctx.SessionRef ?? (hasTurnObject ? turn.Text("session") : null);
        modal.OpenChatBtn.Visibility = VisibleWhen(fromExplorer && !string.IsNullOrWhiteSpace(sessionTarget));
        modal.ModalChatEyebrowRow.Visibility = VisibleWhen(fromExplorer && !string.IsNullOrWhiteSpace(ctx.ChatTitle));
        modal.ModalChatEyebrow.Text = ctx.ChatTitle ?? "";

        // Prev / Next buttons inside single-chat view
        if (!fromExplorer && ChatUi.InteractionsGrid.ItemsSource is IList<InteractionRow> rows && rows.Count > 1)
        {
            var idx = -1;
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].Key == ctx.Key) { idx = i; break; }
            }
            modal.PromptNavGroup.Visibility = VisibleWhen(idx >= 0);
            modal.PrevPromptBtn.IsEnabled = idx > 0;
            modal.NextPromptBtn.IsEnabled = idx >= 0 && idx < rows.Count - 1;
        }
        else
        {
            modal.PromptNavGroup.Visibility = Visibility.Collapsed;
        }

        modal.TurnDetailStatus.Visibility = hasDetails ? Visibility.Collapsed : Visibility.Visible;
        modal.CallsExpanderCard.Visibility = hasDetails ? Visibility.Visible : Visibility.Collapsed;
        if (!hasDetails)
        {
            modal.TurnDetailStatus.Text = state.TurnDetailError == ctx.Key ? "No se pudo cargar el detalle de llamadas."
                : state.Active is null || state.Stopping ? "Reanudá el monitor para consultar las llamadas."
                : "Cargando prompt completo, llamadas y herramientas…";
            if (state.TurnDetailError != ctx.Key) _ = RequestTurnDetailAsync(state, ctx.Key);
        }
        else if (matchesRow && state.TurnDetailRevision != state.ChatRevision && state.TurnDetailError != ctx.Key)
            _ = RequestTurnDetailAsync(state, ctx.Key);

        var wasHidden = modal.Visibility != Visibility.Visible;
        modal.Visibility = Visibility.Visible;
        if (wasHidden)
        {
            modal.ModalScroll.ScrollToTop();
            Motion.RevealView(modal.ModalCard, offsetY: 8, durationMs: 140);
        }

        var explorerItem = ctx.ExplorerItem ?? default;
        var hasExplorer = ctx.ExplorerItem.HasValue && explorerItem.ValueKind == JsonValueKind.Object;

        var duration = hasTurnObject ? turn.Count("durationMs") : null;
        var elapsed = duration is { } ms && ms >= 0 && ms <= TimeSpan.MaxValue.TotalMilliseconds
            ? TimeSpan.FromMilliseconds(ms).ToString(@"mm\:ss") : "—";

        var question = hasTurnObject ? turn.Text("kind") == "question" : true;
        modal.BenchmarkUsePrompt.IsEnabled = hasTurnObject && question && turn.Date("sentAt").HasValue && turn.Date("endedAt").HasValue;
        var sent = hasTurnObject ? turn.Date("sentAt") : (hasExplorer ? explorerItem.Date("at") : null);
        var finished = hasTurnObject ? turn.Date("endedAt") : null;
        var steps = hasTurnObject ? (turn.Count("observedRequests") ?? 0) : (hasExplorer ? (explorerItem.Count("steps") ?? 0) : 0);
        var turnTotalTokens = hasTurnObject ? (turn.Count("tokensObserved") ?? 0) : (hasExplorer ? (explorerItem.Count("tokens") ?? 0) : 0);
        var messages = hasTurnObject ? turn.Rows("messages").ToArray() : [];

        var fullPromptText = hasTurnObject && question
            ? CleanPromptPreview(turn.Text("promptFullText") ?? turn.Text("promptPreview") ?? (hasExplorer ? explorerItem.Text("preview") : null))
            : ctx.ChatRow is not null
                ? (question ? ctx.ChatRow.Label : "")
                : hasExplorer
                    ? CleanPromptPreview(explorerItem.Text("preview"))
                    : "";

        modal.InteractionTitle.Text = question
            ? (sent is { } st ? $"Prompt · {LocalTime(st)}" : "Prompt")
            : $"Ejecución automática · {(sent is { } ast ? LocalTime(ast) : ctx.ChatRow?.Time ?? "—")}";
        modal.PromptTextCard.Visibility = VisibleWhen(question && !string.IsNullOrWhiteSpace(fullPromptText));
        modal.PromptFullTextBox.Text = fullPromptText;
        modal.CopyPromptLabel.Text = "Copiar";

        var modelText = ctx.ChatRow?.Model
            ?? (hasTurnObject ? Labels(turn, "configuredModels") : null)
            ?? (hasExplorer ? explorerItem.Text("model") : null)
            ?? "—";
        var effortText = ctx.ChatRow?.Effort
            ?? (hasTurnObject
                ? string.Join(", ", turn.Rows("reasoningEfforts").Where(v => v.ValueKind == JsonValueKind.String).Select(v => EffortLabel(v.GetString())))
                : hasExplorer && explorerItem.Text("effort") is { } ef && ef != "unspecified"
                    ? EffortLabel(ef)
                    : "—");
        if (string.IsNullOrWhiteSpace(effortText)) effortText = "—";

        modal.InteractionChips.Children.Clear();
        AddModelMeta(modelText, effortText);
        if (elapsed != "—")
        {
            var timeTip = sent is { } sTime
                ? $"Horario: {LocalTime(sTime)}" + (finished is { } eTime ? $" → {ClockTime(eTime)}" : "")
                : "Duración del turno";
            AddIconMetaPill("IconTimerGeo", elapsed, timeTip);
        }
        var apiCost = hasTurnObject ? turn.Get("apiCost") : default;
        var maxCtxTok = hasTurnObject ? (apiCost.Count("maxContextTokens") ?? 0) : 0;
        if (maxCtxTok > 0) AddIconMetaPill("IconLayersGeo", $"{ShortNumber(maxCtxTok)} ctx", "Contexto máximo observado en una llamada");
        AddIconMetaPill("IconPulseGeo", $"{Number(steps)} {(steps == 1 ? "paso" : "pasos")}", "Llamadas registradas al modelo");

        modal.TurnMessagesPanel.Children.Clear();
        if (messages.Length > 1)
        {
            modal.TurnMessagesExpander.Header = $"{messages.Length} mensajes enviados en este turno";
            modal.TurnMessagesExpander.IsExpanded = false;
            for (var i = 0; i < messages.Length; i++)
            {
                var msgTime = messages[i].Date("sentAt") is { } mt ? ClockTime(mt) : "—";
                var msgText = messages[i].Text("fullText") ?? messages[i].Text("preview") ?? "Sin vista previa";
                modal.TurnMessagesPanel.Children.Add(new Border
                {
                    Background = Ui.Theme("BgSurface"),
                    BorderBrush = Ui.Theme("BorderSubtle"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 0, 5),
                    Child = new TextBlock
                    {
                        Text = $"{i + 1}. [{msgTime}]  {msgText}",
                        FontSize = 11.5, Foreground = Ui.Theme("TextPrimary"), TextWrapping = TextWrapping.Wrap,
                    },
                });
            }
            modal.TurnMessagesBox.Visibility = Visibility.Visible;
        }
        else
        {
            modal.TurnMessagesBox.Visibility = Visibility.Collapsed;
        }

        if (hasTurnObject)
        {
            var counts = turn.Get("observedCounts");
            var counted = turn.Count("tokenSamples") ?? 0;
            modal.InteractionTokens.Text = counted == 0 ? "Sin total de tokens" :
                $"{ShortNumber(turnTotalTokens)} tokens" + (counted < steps ? " · parcial" : "");
            modal.InteractionTokens.ToolTip = $"{Number(counted)} de {Number(steps)} pasos con total"
                + $"\nEntrada {Number(counts.Count("input_tokens"))} · Caché {Number(counts.Count("cached_input_tokens"))}"
                + $"\nSalida {Number(counts.Count("output_tokens"))} · Razonamiento {Number(counts.Count("reasoning_output_tokens"))}";

            var vCache = Math.Max(0, counts.Count("cached_input_tokens") ?? 0);
            var vIn = Math.Max(0, (counts.Count("input_tokens") ?? 0) - (activeProvider == ProviderKind.Codex ? vCache : 0));
            var vReason = Math.Max(0, counts.Count("reasoning_output_tokens") ?? 0);
            var vOut = Math.Max(0, (counts.Count("output_tokens") ?? 0) - vReason);
            if (vIn + vCache + vOut + vReason > 0)
            {
                modal.BarInputCol.Width = new GridLength(vIn, GridUnitType.Star);
                modal.BarCacheCol.Width = new GridLength(vCache, GridUnitType.Star);
                modal.BarOutputCol.Width = new GridLength(vOut, GridUnitType.Star);
                modal.BarReasonCol.Width = new GridLength(vReason, GridUnitType.Star);
            }
            else
            {
                modal.BarInputCol.Width = modal.BarCacheCol.Width = modal.BarOutputCol.Width = modal.BarReasonCol.Width = new GridLength(0);
            }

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
                    Text = $"{label} {ShortNumber(countVal)}", FontSize = 11, Foreground = Ui.Theme("TextMuted"), VerticalAlignment = VerticalAlignment.Center,
                });
                modal.TokenBarLegend.Children.Add(sp);
            }
            AddLegendDot("AccentPrimary", "Entrada", vIn);
            AddLegendDot("AccentSecondary", "Caché", vCache);
            AddLegendDot("AccentAmber", "Salida", vOut);
            AddLegendDot("AccentPurple", "Razonam.", vReason);

            var turnUsd = apiCost.Number("usd");
            var longCtxReqs = apiCost.Count("longContextRequests") ?? 0;
            var savedUsd = apiCost.Number("cacheSavingsUsd");
            if (turnUsd.HasValue)
            {
                var bd = apiCost.Get("breakdown");
                modal.InteractionApiCost.Text = $"API {Money(turnUsd)}"
                    + (savedUsd is > 0 ? $" · ahorro caché {Money(savedUsd)}" : "");
                var parts = new List<string>
                {
                    $"Entrada {Money(bd.Number("inputUsd"))}",
                    $"Caché {Money(bd.Number("cacheReadUsd"))}",
                    $"Salida {Money(bd.Number("outputUsd"))}",
                };
                if (bd.Number("cacheWriteUsd") is > 0) parts.Insert(2, $"Esc. caché {Money(bd.Number("cacheWriteUsd"))}");
                if (longCtxReqs > 0) parts.Add($"{longCtxReqs} contexto largo");
                modal.InteractionCostBreakdown.Text = string.Join(" · ", parts);
            }
            else
            {
                modal.InteractionApiCost.Text = "Sin tarifa API";
                modal.InteractionCostBreakdown.Text = "";
            }
        }
        else
        {
            modal.TokenBarLegend.Children.Clear();
            modal.InteractionTokens.Text = turnTotalTokens > 0 ? $"{ShortNumber(turnTotalTokens)} tokens" : "Cargando tokens…";
            modal.InteractionTokens.ToolTip = null;
            modal.BarInputCol.Width = modal.BarCacheCol.Width = modal.BarOutputCol.Width = modal.BarReasonCol.Width = new GridLength(0);
            modal.InteractionApiCost.Text = "Cargando desglose API…";
            modal.InteractionCostBreakdown.Text = "";
        }

        var activePool = ctx.Pool;
        if (activeProvider == ProviderKind.Antigravity && string.IsNullOrWhiteSpace(activePool) && hasTurnObject)
            activePool = ChatTurnPools(turn).FirstOrDefault() ?? Current.PrimaryQuotaPool;
        var poolTitle = activePool == "claude_gpt" ? "Claude / GPT" : activeProvider == ProviderKind.Antigravity ? "Gemini" : null;
        modal.ShortImpactTitle.Text = poolTitle is null ? "Ventana de 5 horas" : $"{poolTitle} · 5 horas";
        modal.WeekImpactTitle.Text = poolTitle is null ? "Ventana semanal" : $"{poolTitle} · Semanal";

        var quota = Current.QuotaFor(activePool);
        modal.ShortImpactCard.Visibility = VisibleWhen(quota.HasFiveHours);
        modal.WeekImpactCard.Visibility = VisibleWhen(quota.HasWeekly);
        modal.ShortImpactCol.Width = new GridLength(quota.HasFiveHours ? 1 : 0, GridUnitType.Star);
        modal.WeekImpactCol.Width = new GridLength(quota.HasWeekly ? 1 : 0, GridUnitType.Star);
        modal.ImpactSpacerCol.Width = new GridLength(quota.Both ? 12 : 0);

        if (hasTurnObject)
        {
            SetImpact(Impact(turn, 300, activePool), turn.Text("status") == "end-unobserved", modal.ShortImpactCard, modal.ShortImpact, modal.ShortReadings, modal.ShortExplanation);
            SetImpact(Impact(turn, 10080, activePool), turn.Text("status") == "end-unobserved", modal.WeekImpactCard, modal.WeekImpact, modal.WeekReadings, modal.WeekExplanation);
        }
        else if (hasExplorer)
        {
            SetExplorerFallbackImpact(explorerItem.Number("drop5h"), explorerItem.Text("status5h"), modal.ShortImpactCard, modal.ShortImpact, modal.ShortReadings, modal.ShortExplanation);
            SetExplorerFallbackImpact(explorerItem.Number("dropWeek"), explorerItem.Text("statusWeek"), modal.WeekImpactCard, modal.WeekImpact, modal.WeekReadings, modal.WeekExplanation);
        }

        var requests = hasTurnObject ? turn.Rows("requests").ToArray() : [];
        var actors = hasTurnObject ? turn.Rows("activity").ToArray() : [];
        var tools = hasTurnObject ? turn.Rows("toolCalls").ToArray() : [];
        var toolCount = hasTurnObject ? (turn.Count("observedTools") ?? 0) : 0;
        modal.InteractionToolsCard.Visibility = tools.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        modal.InteractionToolsLabel.Text = toolCount > tools.Length
            ? $"Herramientas registradas (últimas {Number(tools.Length)} de {Number(toolCount)})"
            : $"Herramientas registradas ({Number(toolCount)})";

        var (toolsPageRaw, _) = Current.ToolsPager.Slice(tools);
        modal.InteractionToolGrid.ItemsSource = toolsPageRaw.Select(tool => (object)new
        {
            Time = tool.Date("at") is { } at ? ClockTime(at) : "—",
            Actor = tool.Text("actor"),
            Name = tool.Text("name"),
        }).ToArray();
        Paginator.RenderBar(modal.ToolsPagerBar, modal.ToolsPager, modal.ToolsPageInfo,
            tools.Length, Current.ToolsPager, Paginator.TableSizes, UpdateSelectedInteractionDetail);

        var calls = hasTurnObject ? (turn.Count("observedRequests") ?? requests.Length) : steps;
        var subagents = actors.Count(actor => actor.Text("kind") == "subagent");
        var delegated = hasTurnObject ? (turn.Count("childRequests") ?? 0) : 0;
        var hasPerActorQuota = actors.Any(actor => actor.Rows("quota").Any());
        var showActorsSection = actors.Length > 1 || subagents > 0 || delegated > 0 || hasPerActorQuota;
        modal.InteractionActivity.Text = hasTurnObject && (delegated > 0 || subagents > 0)
            ? $"{Number(calls)} llamadas ({Number(calls - delegated)} propias · {Number(delegated)} delegadas)" + (subagents > 0 ? $" · {Number(subagents)} subagentes" : "")
            : $"{Number(calls)} {(calls == 1 ? "llamada" : "llamadas")}";
        modal.InteractionActivity.ToolTip = "Las lecturas de cuota corresponden a la cuenta; puede existir uso simultáneo en otro dispositivo.";
        modal.InteractionActorsSection.Visibility = VisibleWhen(showActorsSection);
        modal.InteractionActors.ItemsSource = actors.Select(actor =>
        {
            var first = actor.Date("firstAt");
            var last = actor.Date("lastAt");
            var tokens = actor.Get("tokens");
            var pricedWindows = actor.Rows("quota").Select(impact =>
                $"{WindowName(impact.Count("minutes"))} · {Percent(impact.Number("deltaPp"))} observado");
            return new
            {
                Actor = actor.Text("label"),
                Models = Labels(actor, "models"),
                Time = first is null ? "—" : first == last || last is null
                    ? ClockTime(first.Value) : $"{ClockTime(first.Value)} → {ClockTime(last.Value)}",
                Calls = Number(actor.Count("calls")),
                Tokens = tokens.Count("tokenSamples") is > 0 ? ShortNumber(tokens.Count("tokensObserved")) : "—",
                Quota = actor.Rows("quota").Any() ? string.Join(" · ", pricedWindows) : "—",
            };
        }).ToArray();

        modal.CallsExpanderLabel.Text = calls > requests.Length
            ? $"Llamadas al modelo (últimas {Number(requests.Length)} de {Number(calls)})"
            : $"Llamadas al modelo ({Number(requests.Length)})";
        var (reqsPageRaw, _) = Current.RequestsPager.Slice(requests);
        modal.RequestsGrid.ItemsSource = reqsPageRaw.Select(request =>
        {
            var usage = request.Get("usage");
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
                Context = ctxTok is > 0 ? ShortNumber(ctxTok) + (isLong ? " (largo)" : "") : "—",
                Input = Number(usage.Count("input_tokens")),
                Cache = Number(usage.Count("cached_input_tokens")),
                Output = Number(usage.Count("output_tokens")),
                Reasoning = Number(usage.Count("reasoning_output_tokens")),
            };
        }).ToArray();
        Paginator.RenderBar(modal.RequestsPagerBar, modal.RequestsPager, modal.RequestsPageInfo,
            requests.Length, Current.RequestsPager, Paginator.TableSizes, UpdateSelectedInteractionDetail);
    }

    private static void SetExplorerFallbackImpact(double? delta, string? status, Border card, TextBlock amount, TextBlock readings, TextBlock explanation)
    {
        var isShared = status == "shared";
        card.Opacity = delta.HasValue ? 1.0 : 0.72;
        amount.Text = delta switch
        {
            null => "Sin medición",
            0 => "0 %",
            double change => $"↓ {Percent(change)}",
        };
        amount.SetResourceReference(TextBlock.ForegroundProperty,
            delta is null or 0 ? "TextMuted" : isShared ? "AccentAmber" : "AccentPrimary");
        readings.Text = "";
        readings.Visibility = Visibility.Collapsed;
        explanation.Text = status switch
        {
            "shared" => "Compartida en la cuenta",
            "partial" => "Parcial",
            "observed" => "Exacta",
            _ => "Cargando lecturas…",
        };
    }

    private void AddModelMeta(string model, string effort)
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 2),
        };
        if (Ui.ModelFamilyBadge(model, 13.5, new Thickness(0, 0, 6, 0)) is { } badge)
            sp.Children.Add(badge);
        else
            sp.Children.Add(Ui.Icon("IconModelGeo", Ui.Theme("AccentPrimary"), 12.5, new Thickness(0, 0, 6, 0)));
        sp.Children.Add(new TextBlock { Text = model, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Theme("TextPrimary"), VerticalAlignment = VerticalAlignment.Center });
        if (!string.IsNullOrWhiteSpace(effort) && effort != "—")
            sp.Children.Add(new TextBlock { Text = $" · {effort}", FontSize = 11.8, Foreground = Ui.Theme("TextMuted"), VerticalAlignment = VerticalAlignment.Center });
        PromptDetailModal.InteractionChips.Children.Add(sp);
    }

    private void AddIconMetaPill(string iconKey, string value, string? tooltip = null)
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 2),
            ToolTip = tooltip,
        };
        sp.Children.Add(Ui.Icon(iconKey, Ui.Theme("TextMuted"), 12, new Thickness(0, 0, 5, 0)));
        sp.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 11.8,
            Foreground = Ui.Theme("TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
        });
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

    private static JsonElement Impact(JsonElement turn, int minutes, string? pool = null) =>
        turn.Rows("quota").FirstOrDefault(row =>
            row.Count("minutes") == minutes && (pool is null || row.Text("pool") == pool));

    private static void SetImpact(JsonElement impact, bool endUnobserved, Border card, TextBlock amount, TextBlock readings, TextBlock explanation)
    {
        var before = impact.Get("before");
        var after = impact.Get("after");
        var others = impact.Count("otherTurns") ?? 0;
        var status = impact.Text("status");
        var delta = impact.Number("deltaPp");
        var isShared = status == "shared" || others > 0;
        var fluctuated = impact.Get("fluctuated").ValueKind == JsonValueKind.True;

        card.Opacity = delta.HasValue ? 1.0 : 0.72;
        amount.Text = delta switch
        {
            null => "Sin medición",
            0 => "0 %",
            double change => $"↓ {Percent(change)}",
        };
        amount.SetResourceReference(TextBlock.ForegroundProperty,
            delta is null or 0 ? "TextMuted" : isShared ? "AccentAmber" : "AccentPrimary");

        var first = AvailableReading(before);
        var last = AvailableReading(after);
        readings.Text = (first, last) switch
        {
            (not null, not null) => $"{first} → {last}",
            (not null, null) => $"Solo {first}",
            (null, not null) => $"Solo {last}",
            _ => "",
        };
        readings.Visibility = string.IsNullOrEmpty(readings.Text) ? Visibility.Collapsed : Visibility.Visible;

        explanation.Text = status switch
        {
            "discontinuity" => "Reinicio / cambio de cuenta",
            "unavailable" or null => "Sin lecturas comparables",
            "coverage-incomplete" => "Cobertura incompleta",
            "shared" => $"Compartida en la cuenta ({others + 1} turnos)",
            "partial" when isShared => "Compartida · parcial",
            "partial" => endUnobserved ? "En curso · parcial" : fluctuated ? "Parcial · baja neta" : "Parcial",
            _ when isShared => "Compartida en la cuenta",
            _ when delta == 0 => "Sin cambio",
            _ => fluctuated ? "Baja neta" : "Exacta",
        };

        var tipParts = new List<string>();
        if (before.Date("at") is { } bt && after.Date("at") is { } at)
            tipParts.Add($"Lecturas: {first ?? "—"} → {last ?? "—"} ({ClockTime(bt)} → {ClockTime(at)})");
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
            tipParts.Add("La cuota fluctuó levemente entre réplicas; se muestra la baja neta.");
        card.ToolTip = string.Join("\n", tipParts);
    }

    private static string? AvailableReading(JsonElement point) =>
        point.Number("usedPercent") is { } used ? Percent(100 - used) : null;

    private static string Labels(JsonElement turn, string field)
    {
        var values = turn.Rows(field).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).ToArray();
        return values.Length == 0 ? "—" : string.Join(", ", values);
    }
}

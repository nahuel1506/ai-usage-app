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
    private void RenderSessionComparison()
    {
        var hasChat = Current.PendingSession is null &&
            ActivityUi.SessionPicker.SelectedItem is SessionOption session && session.Reference != "*" &&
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
            Current.PromptDetailOpen = true;
            if (lastOpenedPromptKey != row.Key)
            {
                Current.ToolsPager.Reset();
                Current.RequestsPager.Reset();
                Current.TurnDetailError = null;
            }
            lastOpenedPromptKey = row.Key;
        }
        UpdateSelectedInteractionDetail();
    }

    private void ClickInteractionRow(object sender, MouseButtonEventArgs e)
    {
        if (Ui.FindClickedRowItem<InteractionRow>(e.OriginalSource as DependencyObject) is { } clicked &&
            Current.PromptDetailOpen && clicked.Key == lastOpenedPromptKey)
        {
            CloseInteractionDetail(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void CloseInteractionDetail(object sender, RoutedEventArgs e)
    {
        Current.PromptDetailOpen = false;
        Current.TurnDetailRequest = null;
        lastOpenedPromptKey = null;
        suppressPromptSelection = true;
        try { ChatUi.InteractionsGrid.SelectedItem = null; }
        finally { suppressPromptSelection = false; }
        if (ChatUi.InteractionDetail is not null) ChatUi.InteractionDetail.Visibility = Visibility.Collapsed;
    }

    private void UpdateSelectedInteractionDetail()
    {
        if (ChatUi.InteractionDetail is null) return;
        if (!Current.PromptDetailOpen || ChatUi.InteractionsGrid.SelectedItem is not InteractionRow row)
        {
            ChatUi.InteractionDetail.Visibility = Visibility.Collapsed;
            return;
        }

        var state = Current;
        var detail = state.TurnDetail;
        var matchesRow = detail.Text("reference") == row.Key &&
            detail.Text("lastRequestAt") == row.Raw.Text("lastRequestAt") &&
            detail.Text("endedAt") == row.Raw.Text("endedAt") &&
            detail.Count("observedRequests") == row.Count;
        var turn = matchesRow ? detail : row.Raw;
        var hasDetails = turn.Get("requests").ValueKind == JsonValueKind.Array;
        ChatUi.TurnDetailStatus.Visibility = hasDetails ? Visibility.Collapsed : Visibility.Visible;
        ChatUi.CallsExpander.Visibility = hasDetails ? Visibility.Visible : Visibility.Collapsed;
        if (!hasDetails)
        {
            ChatUi.TurnDetailStatus.Text = state.TurnDetailError == row.Key ? "No se pudo cargar el detalle de llamadas."
                : state.Active is null || state.Stopping ? "Reanudá el monitor para consultar las llamadas."
                : "Cargando llamadas y herramientas…";
            if (state.TurnDetailError != row.Key) _ = RequestTurnDetailAsync(state, row.Key);
        }
        else if (matchesRow && state.TurnDetailRevision != state.ChatRevision && state.TurnDetailError != row.Key)
            _ = RequestTurnDetailAsync(state, row.Key);

        var duration = turn.Count("durationMs");
        var elapsed = duration is { } ms && ms >= 0 && ms <= TimeSpan.MaxValue.TotalMilliseconds
            ? TimeSpan.FromMilliseconds(ms).ToString(@"mm\:ss") : "—";

        var question = turn.Text("kind") == "question";
        ChatUi.BenchmarkUsePrompt.IsEnabled = question && turn.Date("sentAt").HasValue && turn.Date("endedAt").HasValue;
        var sent = turn.Date("sentAt");
        var finished = turn.Date("endedAt");
        var steps = turn.Count("observedRequests") ?? 0;
        var turnTotalTokens = turn.Count("tokensObserved") ?? 0;
        var messages = turn.Rows("messages").ToArray();

        var wasHidden = ChatUi.InteractionDetail.Visibility != Visibility.Visible;
        ChatUi.InteractionDetail.Visibility = Visibility.Visible;
        if (wasHidden) Motion.RevealDrawer(ChatUi.InteractionDetail, bringIntoView: true);
        ChatUi.InteractionTitle.Text = question ? row.Label : $"Ejecución automática · {row.Time}";

        ChatUi.InteractionChips.Children.Clear();
        AddChip("Modelo", row.Model);
        if (row.Effort != "—") AddChip("Esfuerzo", row.Effort);
        AddChip("Duración", elapsed);
        if (sent is { } sTime) AddChip("Horario", ClockTime(sTime) + (finished is { } eTime ? $" → {ClockTime(eTime)}" : " → en curso"));
        var apiCost = turn.Get("apiCost");
        var maxCtxTok = apiCost.Count("maxContextTokens") ?? 0;
        if (maxCtxTok > 0) AddChip("Contexto máx.", ShortNumber(maxCtxTok));
        AddChip("Pasos del modelo", Number(steps));

        ChatUi.TurnMessagesPanel.Children.Clear();
        if (messages.Length > 1)
        {
            ChatUi.TurnMessagesPanel.Children.Add(new TextBlock
            {
                Text = $"Mensajes enviados en este turno ({messages.Length})",
                FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Ui.Theme("TextMuted"),
                Margin = new Thickness(0, 0, 0, 4),
            });
            for (var i = 0; i < messages.Length; i++)
            {
                var msgTime = messages[i].Date("sentAt") is { } mt ? ClockTime(mt) : "—";
                var msgText = messages[i].Text("preview") ?? "Sin vista previa";
                ChatUi.TurnMessagesPanel.Children.Add(new TextBlock
                {
                    Text = $"{i + 1}. [{msgTime}]  {msgText}",
                    FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 2),
                });
            }
            ChatUi.TurnMessagesBox.Visibility = Visibility.Visible;
        }
        else
        {
            ChatUi.TurnMessagesBox.Visibility = Visibility.Collapsed;
        }

        var counts = turn.Get("observedCounts");
        var counted = turn.Count("tokenSamples") ?? 0;
        ChatUi.InteractionTokens.Text = counted == 0 ? "Sin total de tokens" :
            $"{ShortNumber(turnTotalTokens)} tokens" + (counted < steps ? " · parcial" : "");
        ChatUi.InteractionTokens.ToolTip = $"{Number(counted)} de {Number(steps)} pasos con total"
            + $"\nEntrada {Number(counts.Count("input_tokens"))} · Caché {Number(counts.Count("cached_input_tokens"))}"
            + $"\nSalida {Number(counts.Count("output_tokens"))} · Razonamiento {Number(counts.Count("reasoning_output_tokens"))}";

        var vCache = Math.Max(0, counts.Count("cached_input_tokens") ?? 0);
        var vIn = Math.Max(0, (counts.Count("input_tokens") ?? 0) - (activeProvider == ProviderKind.Codex ? vCache : 0));
        var vReason = Math.Max(0, counts.Count("reasoning_output_tokens") ?? 0);
        var vOut = Math.Max(0, (counts.Count("output_tokens") ?? 0) - vReason);
        if (vIn + vCache + vOut + vReason > 0)
        {
            ChatUi.BarInputCol.Width = new GridLength(vIn, GridUnitType.Star);
            ChatUi.BarCacheCol.Width = new GridLength(vCache, GridUnitType.Star);
            ChatUi.BarOutputCol.Width = new GridLength(vOut, GridUnitType.Star);
            ChatUi.BarReasonCol.Width = new GridLength(vReason, GridUnitType.Star);
        }
        else
        {
            ChatUi.BarInputCol.Width = ChatUi.BarCacheCol.Width = ChatUi.BarOutputCol.Width = ChatUi.BarReasonCol.Width = new GridLength(0);
        }

        var turnUsd = apiCost.Number("usd");
        var longCtxReqs = apiCost.Count("longContextRequests") ?? 0;
        var savedUsd = apiCost.Number("cacheSavingsUsd");
        if (turnUsd.HasValue)
        {
            var bd = apiCost.Get("breakdown");
            ChatUi.InteractionApiCost.Text = $"Equivalente API: {Money(turnUsd)} · {Number(apiCost.Count("pricedRequests"))}/{Number(apiCost.Count("totalRequests"))} llamadas"
                + (savedUsd is > 0 ? $"  (ahorro caché: {Money(savedUsd)})" : "");
            var parts = new List<string>
            {
                $"Entrada {Money(bd.Number("inputUsd"))}",
                $"Caché {Money(bd.Number("cacheReadUsd"))}",
                $"Salida {Money(bd.Number("outputUsd"))}",
            };
            if (bd.Number("cacheWriteUsd") is > 0) parts.Insert(2, $"Esc. caché {Money(bd.Number("cacheWriteUsd"))}");
            if (longCtxReqs > 0) parts.Add($"{longCtxReqs} pasos en tarifa contexto largo");
            ChatUi.InteractionCostBreakdown.Text = string.Join("  ·  ", parts);
        }
        else
        {
            ChatUi.InteractionApiCost.Text = "Equivalente API: Sin tarifa publicada";
            ChatUi.InteractionCostBreakdown.Text = "";
        }

        var activePool = SelectedChatQuotaPool();
        var poolTitle = activePool == "claude_gpt" ? "Claude / GPT" : activeProvider == ProviderKind.Antigravity ? "Gemini" : null;
        ChatUi.ShortImpactTitle.Text = poolTitle is null ? "Ventana de 5 horas" : $"{poolTitle} · 5 horas";
        ChatUi.WeekImpactTitle.Text = poolTitle is null ? "Ventana semanal" : $"{poolTitle} · Semanal";

        var quota = Current.QuotaFor(activePool);
        ChatUi.ShortImpactCard.Visibility = VisibleWhen(quota.HasFiveHours);
        ChatUi.WeekImpactCard.Visibility = VisibleWhen(quota.HasWeekly);
        ChatUi.ShortImpactCol.Width = new GridLength(quota.HasFiveHours ? 1 : 0, GridUnitType.Star);
        ChatUi.WeekImpactCol.Width = new GridLength(quota.HasWeekly ? 1 : 0, GridUnitType.Star);
        ChatUi.ImpactSpacerCol.Width = new GridLength(quota.Both ? 12 : 0);

        SetImpact(Impact(row.Raw, 300, activePool), row.Raw.Text("status") == "end-unobserved", ChatUi.ShortImpact, ChatUi.ShortReadings, ChatUi.ShortExplanation);
        SetImpact(Impact(row.Raw, 10080, activePool), row.Raw.Text("status") == "end-unobserved", ChatUi.WeekImpact, ChatUi.WeekReadings, ChatUi.WeekExplanation);

        var requests = turn.Rows("requests").ToArray();
        var actors = turn.Rows("activity").ToArray();
        var tools = turn.Rows("toolCalls").ToArray();
        var toolCount = turn.Count("observedTools") ?? 0;
        ChatUi.InteractionTools.Visibility = tools.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChatUi.InteractionTools.Header = toolCount > tools.Length
            ? $"Últimas {Number(tools.Length)} de {Number(toolCount)} herramientas registradas"
            : $"Herramientas registradas · {Number(toolCount)}";

        var (toolsPageRaw, _) = Current.ToolsPager.Slice(tools);
        ChatUi.InteractionToolGrid.ItemsSource = toolsPageRaw.Select(tool => (object)new
        {
            Time = tool.Date("at") is { } at ? ClockTime(at) : "—",
            Actor = tool.Text("actor"),
            Name = tool.Text("name"),
        }).ToArray();
        Paginator.RenderBar(ChatUi.ToolsPagerBar, ChatUi.ToolsPager, ChatUi.ToolsPageInfo,
            tools.Length, Current.ToolsPager, Paginator.TableSizes, UpdateSelectedInteractionDetail);

        var calls = turn.Count("observedRequests") ?? requests.Length;
        var subagents = actors.Count(actor => actor.Text("kind") == "subagent");
        var delegated = turn.Count("childRequests") ?? 0;
        ChatUi.InteractionActivity.Text = $"{Number(calls)} llamadas registradas · {Number(calls - delegated)} propias · {Number(delegated)} vinculadas"
            + (subagents > 0 ? $" · {Number(subagents)} subagentes identificados" : "")
            + (delegated > 0 ? "\nLa cuota de los pasos que usan el mismo grupo se mide en conjunto." : "")
            + (toolCount > 0 ? "\nLos eventos de herramientas no incluyen cuota individual." : "")
            + "\nLas lecturas son de la cuenta. Puede haber uso en otro dispositivo que el monitor no pueda identificar.";
        ChatUi.InteractionActors.Visibility = actors.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChatUi.InteractionActors.ItemsSource = actors.Select(actor =>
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

        ChatUi.CallsExpander.Header = calls > requests.Length
            ? $"Últimas {Number(requests.Length)} de {Number(calls)} llamadas"
            : "Ver llamadas al modelo";
        var (reqsPageRaw, _) = Current.RequestsPager.Slice(requests);
        ChatUi.RequestsGrid.ItemsSource = reqsPageRaw.Select(request =>
        {
            var usage = request.Get("usage");
            var ctx = request.Count("contextTokens");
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
                Context = ctx is > 0 ? ShortNumber(ctx) + (isLong ? " (largo)" : "") : "—",
                Input = Number(usage.Count("input_tokens")),
                Cache = Number(usage.Count("cached_input_tokens")),
                Output = Number(usage.Count("output_tokens")),
                Reasoning = Number(usage.Count("reasoning_output_tokens")),
            };
        }).ToArray();
        Paginator.RenderBar(ChatUi.RequestsPagerBar, ChatUi.RequestsPager, ChatUi.RequestsPageInfo,
            requests.Length, Current.RequestsPager, Paginator.TableSizes, UpdateSelectedInteractionDetail);
    }

    private void AddChip(string label, string value)
    {
        var border = new Border
        {
            Background = Ui.Theme("BgSurfaceAlt"),
            BorderBrush = Ui.Theme("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 6, 6),
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = label + ": ", FontSize = 11, Foreground = Ui.Theme("TextMuted") });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 11, FontWeight = FontWeights.SemiBold });
        border.Child = sp;
        ChatUi.InteractionChips.Children.Add(border);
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

    private static void SetImpact(JsonElement impact, bool endUnobserved, TextBlock amount, TextBlock readings, TextBlock explanation)
    {
        var before = impact.Get("before");
        var after = impact.Get("after");
        var others = impact.Count("otherTurns") ?? 0;
        var status = impact.Text("status");
        var delta = impact.Number("deltaPp");
        amount.Text = others > 0 ? $"La cuenta bajó {Percent(delta)} · compartida" : delta switch
        {
            null => "Sin medición",
            0 => "0 % observado",
            double change => $"Bajó {Percent(change)}",
        };

        var first = AvailableReading(before);
        var last = AvailableReading(after);
        readings.Text = (first, last) switch
        {
            (not null, not null) => $"{first} → {last}",
            (not null, null) => $"Única lectura: {first}",
            (null, not null) => $"Única lectura: {last}",
            _ => "",
        };
        if (before.Date("at") is { } bt && after.Date("at") is { } at)
            readings.Text += $"  ({ClockTime(bt)} → {ClockTime(at)})";
        readings.Visibility = string.IsNullOrEmpty(readings.Text) ? Visibility.Collapsed : Visibility.Visible;

        explanation.Text = status switch
        {
            "discontinuity" => "Ventana reiniciada o incomparable.",
            "unavailable" or null => "Faltan lecturas antes y después del prompt.",
            "coverage-incomplete" => "Faltan registros locales en ese tramo para atribuir la baja.",
            "shared" => $"Coincide con {others} {(others == 1 ? "otra ejecución local" : "otras ejecuciones locales")}. El reparto no se puede medir.",
            "partial" when others > 0 => "Lecturas parciales con actividad simultánea.",
            "partial" => endUnobserved ? "Prompt en curso o lectura parcial." : "Medición parcial del tramo.",
            _ when delta == 0 => "Mismo porcentaje en ambas lecturas.",
            _ => "Baja observada entre las lecturas que rodean el mensaje.",
        };
        if (impact.Get("fluctuated").ValueKind == JsonValueKind.True)
            explanation.Text += " La cuota fluctuó entre lecturas. Se muestra la baja neta.";
    }

    private static string? AvailableReading(JsonElement point) =>
        point.Number("usedPercent") is { } used ? Percent(100 - used) : null;

    private static string Labels(JsonElement turn, string field)
    {
        var values = turn.Rows(field).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).ToArray();
        return values.Length == 0 ? "—" : string.Join(", ", values);
    }
}

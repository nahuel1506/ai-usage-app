using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private void FilterInteractions(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingSessionPicker && ChatUi.InteractionsGrid is not null && Current.PendingSession is null)
        {
            Current.PromptsPager.Reset();
            RenderInteractions();
        }
    }

    private void SearchInteractions(object sender, TextChangedEventArgs e)
    {
        if (ChatUi.InteractionsGrid is null || Current.PendingSession is not null) return;
        searchDebounce.Stop();
        searchDebounce.Start();
    }

    private void RenderInteractions()
    {
        var state = Current;
        if (ActivityUi.SessionPicker.SelectedItem is not SessionOption session || session.Reference == "*" || session.Reference != state.CurrentInteractions.Text("selectedSession"))
        {
            ChatUi.InteractionsGrid.ItemsSource = null;
            if (ChatUi.SessionQuotaCard is null || ActivityUi.ChatState is null) return;
            ChatUi.SessionQuotaCard.Visibility = Visibility.Collapsed;
            ChatUi.InteractionDetail.Visibility = Visibility.Collapsed;
            ChatUi.InteractionCoverage.Text = "";
            if (ActivityUi.SessionPicker.SelectedItem is SessionOption { Reference: not "*" })
                SetChatStatus(state.CurrentInteractions.ValueKind == JsonValueKind.Undefined ? "Buscando chats…" : "Cargando chat…");
            else
                SetChatStatus(null);
            RenderSessionComparison();
            return;
        }
        SetChatStatus(state.Kind == ProviderKind.Antigravity && state.LatestSample?.AccountScope is null
            ? "Cuenta sin verificar. La cuota disponible se muestra en Resumen."
            : state.CurrentInteractions.Get("projectCatalogStale").ValueKind == JsonValueKind.True
                ? "Catálogo de proyectos pendiente de actualizar." : null);
        SyncWindowMode(state);
        var allTurns = state.CurrentInteractions.Rows("turns").ToArray();

        if (state.SelectedChatBlockSession != session.Reference)
        {
            state.SelectedChatBlockSession = session.Reference;
            state.SelectedChatBlock = null;
            state.ChatTimelineViewportStart = -1;
            state.ChatTimelineFollowSelection = true;
            state.PromptsPager.Reset();
            state.ToolsPager.Reset();
            state.RequestsPager.Reset();
            state.SessionCompPager.Reset();
            state.PromptDetailOpen = false;
            if (state.Kind == ProviderKind.Antigravity)
            {
                var preferredPool = allTurns.SelectMany(ChatTurnPools).FirstOrDefault();
                var wasUpdating = updatingSessionPicker;
                updatingSessionPicker = true;
                try { ChatUi.ChatQuotaPoolPicker.SelectedIndex = preferredPool == "claude_gpt" ? 1 : 0; }
                finally { updatingSessionPicker = wasUpdating; }
            }
        }

        var questions = ChatUi.InteractionFilter.SelectedIndex != 1;
        var pool = SelectedChatQuotaPool();
        var scopedTurns = allTurns.Where(turn =>
            {
                if (pool is null || ChatUi.ChatQuotaPoolBox.Visibility != Visibility.Visible) return true;
                var groups = ChatTurnPools(turn).ToArray();
                return groups.Length == 0 || groups.Contains(pool);
            }).ToArray();
        var typedTurns = scopedTurns.Where(turn => (turn.Text("kind") == "question") == questions).ToArray();
        var quotaHistory = state.CurrentInteractions.Get("sessionQuotaHistory");
        var quota = state.QuotaFor(pool);
        var useWeekly = !quota.HasFiveHours || (quota.HasWeekly && chatBlocksGranularity == 10080);
        RenderChatSummaryStrip(state, scopedTurns, quotaHistory, pool, useWeekly);
        ChatUi.PromptDrop5hColumn.Visibility = VisibleWhen(quota.HasFiveHours);
        ChatUi.PromptDropWeekColumn.Visibility = VisibleWhen(quota.HasWeekly);
        ChatUi.PromptMeasurementColumn.Visibility = VisibleWhen(quota.Any);
        if ((!quota.HasFiveHours && interactionSortColumn == nameof(InteractionRow.ShortQuota)) ||
            (!quota.HasWeekly && interactionSortColumn == nameof(InteractionRow.WeeklyQuota)) ||
            (!quota.Any && interactionSortColumn == nameof(InteractionRow.Measurement)))
        {
            interactionSortColumn = nameof(InteractionRow.At);
            interactionSortDirection = ListSortDirection.Descending;
        }
        var block = RenderSessionQuota(state, quotaHistory, typedTurns.Length, questions, pool, quota, useWeekly);

        var activeBlock = state.SelectedChatBlock;
        var query = ChatUi.SearchBox.Text?.Trim();
        var selected = (ChatUi.InteractionsGrid.SelectedItem as InteractionRow)?.Key;
        var shortTurns = WindowTurns(block.Get("short"));
        var weekWindows = activeBlock?.Minutes == 10080 ? new[] { block } : block.Rows("weekly").ToArray();
        var weeklyTurns = weekWindows.SelectMany(w => w.Rows("turns").Select(turn => (
            Turn: turn, Reset: w.Date("resetsAt")))).ToLookup(r => r.Turn.Text("reference") ?? "");

        var filteredTurns = activeBlock is not null
            ? typedTurns.Where(t => t.Text("reference") is { } id &&
                (activeBlock.Minutes == 300 ? shortTurns.ContainsKey(id) : weeklyTurns.Contains(id)))
            : typedTurns;

        var rawRows = filteredTurns.Select(turn =>
        {
            var id = turn.Text("reference") ?? "";
            return SessionRow(turn, pool, questions, quota, activeBlock is not null,
                shortTurns.GetValueOrDefault(id), weeklyTurns[id].ToArray());
        });

        if (!string.IsNullOrEmpty(query))
        {
            rawRows = rawRows.Where(row =>
                row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Model.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Raw.Rows("messages").Any(m => m.Text("preview")?.Contains(query, StringComparison.OrdinalIgnoreCase) == true));
        }

        var allRows = OrderInteractions(rawRows);
        var (pageRowsArr, totalPromptPages) = state.PromptsPager.Slice(allRows);
        var pageRows = pageRowsArr.ToList();

        suppressPromptSelection = true;
        try
        {
            ChatUi.InteractionsGrid.ItemsSource = pageRows;
            if (state.PromptDetailOpen && selected is not null && pageRows.Find(r => r.Key == selected) is { } match)
                ChatUi.InteractionsGrid.SelectedItem = match;
            else
            {
                ChatUi.InteractionsGrid.SelectedItem = null;
                if (state.PromptDetailOpen && selected is not null && !pageRows.Any(r => r.Key == selected))
                    state.PromptDetailOpen = false;
            }
        }
        finally { suppressPromptSelection = false; }

        UpdateSelectedInteractionDetail();
        ShowInteractionSort();

        ChatUi.PromptsPagerTop.Children.Clear();
        if (totalPromptPages > 1)
        {
            ChatUi.PromptsPagerTop.Children.Add(Paginator.BuildCompact(state.PromptsPager.Page, totalPromptPages, p =>
            {
                state.PromptsPager.Page = p;
                state.PromptDetailOpen = false;
                RenderInteractions();
            }));
        }
        Paginator.RenderBar(ChatUi.PromptsPagerBottomBar, ChatUi.PromptsPagerBottom, ChatUi.PromptsPageHint,
            allRows.Count, state.PromptsPager, Paginator.LargeTableSizes,
            () => { state.PromptDetailOpen = false; RenderInteractions(); },
            allRows.Count > 0 ? null : "El filtro no tiene resultados.");

        var count = allRows.Count;
        var chatCost = allRows.Where(r => r.CostUsd.HasValue).Sum(r => r.CostUsd!.Value);
        if (ChatUi.ChatPromptsHeading is not null)
            ChatUi.ChatPromptsHeading.Text = activeBlock is null
                ? (questions ? "Prompts del chat" : "Actividad automática del chat")
                : (questions ? "Prompts de la ventana" : "Actividad automática de la ventana");
        if (ChatUi.ClearBlockFilterBtn is not null)
            ChatUi.ClearBlockFilterBtn.Visibility = activeBlock is not null ? Visibility.Visible : Visibility.Collapsed;
        ChatUi.InteractionCoverage.Text = $"{Number(count)} {(questions ? count == 1 ? "prompt" : "prompts" : count == 1 ? "ejecución automática" : "ejecuciones automáticas")}"
            + (activeBlock is not null ? $" · {activeBlock.Label}" : "")
            + (session.Partial ? " · Parcial" : "");
        ChatUi.InteractionCoverage.ToolTip = chatCost > 0 ? $"Costo API de las filas visibles · {Money(chatCost)}" : null;
        RenderSessionComparison();
    }

    private void RenderChatSummaryStrip(ProviderState state, JsonElement[] allTurns, JsonElement quotaHistory,
        string? pool, bool useWeekly)
    {
        if (ChatUi.ChatKpiLiveVal is null) return;
        var summary = InteractionAnalyticsService.ComputeChatSummary(state.Kind, allTurns, quotaHistory, pool, useWeekly);

        var defaultBrushKey = useWeekly ? "AccentSecondary" : "AccentPrimary";
        if (summary.FocusWindow is { } focusWin)
        {
            ChatUi.ChatKpiLiveTitle.Text = focusWin.Active
                ? (useWeekly ? "Semana en curso · este chat" : "Ventana en curso · este chat")
                : (useWeekly ? "Última semana · este chat" : "Última ventana · este chat");
            ChatUi.ChatKpiLiveVal.Text = focusWin.Drop.HasValue ? Ui.FormatDropText(focusWin.Drop) : "Sin baja medida";
            var barVal = focusWin.Drop ?? focusWin.AccountUsed;
            if (barVal.HasValue)
            {
                var brushKey = barVal >= 85 ? "AccentDanger" : barVal >= 70 ? "AccentAmber" : defaultBrushKey;
                ChatUi.ChatKpiLiveVal.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
                ChatUi.ChatKpiLiveBar.SetResourceReference(ProgressBar.ForegroundProperty, brushKey);
                Motion.AnimateProgress(ChatUi.ChatKpiLiveBar, Math.Clamp(barVal.Value, 0, 100));
                ChatUi.ChatKpiLiveBar.Visibility = Visibility.Visible;
            }
            else
            {
                ChatUi.ChatKpiLiveVal.SetResourceReference(TextBlock.ForegroundProperty, defaultBrushKey);
                ChatUi.ChatKpiLiveBar.Visibility = Visibility.Collapsed;
            }
            var winRange = useWeekly
                ? HierarchyRenderer.FormatShortWeekRange(focusWin.StartsAt, focusWin.EndsAt)
                : HierarchyRenderer.Format5hRange(focusWin.StartsAt, focusWin.EndsAt);
            ChatUi.ChatKpiLiveSub.Text = focusWin.Active
                ? $"{Number(focusWin.Prompts)} {(focusWin.Prompts == 1 ? "prompt" : "prompts")}"
                    + (focusWin.AccountUsed.HasValue ? $" · {Percent(focusWin.AccountUsed)} en la cuenta" : "")
                : $"{winRange} · {Number(focusWin.Prompts)} {(focusWin.Prompts == 1 ? "prompt" : "prompts")}";
        }
        else
        {
            ChatUi.ChatKpiLiveTitle.Text = useWeekly ? "Semana en curso · este chat" : "Ventana en curso · este chat";
            ChatUi.ChatKpiLiveVal.Text = "—";
            ChatUi.ChatKpiLiveVal.SetResourceReference(TextBlock.ForegroundProperty, defaultBrushKey);
            ChatUi.ChatKpiLiveBar.Visibility = Visibility.Collapsed;
            ChatUi.ChatKpiLiveSub.Text = "Sin actividad medida aún";
        }

        RenderWindowAverage(ChatUi.ChatKpiWindowAvgTitle, ChatUi.ChatKpiWindowAvgVal, ChatUi.ChatKpiWindowAvgSub, useWeekly, summary.ActiveWindowDrops);

        ChatUi.ChatKpiPromptTitle.Text = useWeekly ? "Promedio / prompt (sem.)" : "Promedio / prompt (5 h)";
        if (summary.PrimaryAvgDrop.HasValue)
        {
            ChatUi.ChatKpiPromptVal.Text = Ui.FormatDropText(summary.PrimaryAvgDrop);
            ChatUi.ChatKpiPromptSub.Text = $"{Number(summary.PrimaryMeasuredCount)} {(summary.PrimaryMeasuredCount == 1 ? "prompt medido" : "prompts medidos")}"
                + (summary.SecondaryWeekAvgDrop.HasValue ? $" · {Ui.FormatDropText(summary.SecondaryWeekAvgDrop)} sem." : "");
        }
        else
        {
            ChatUi.ChatKpiPromptVal.Text = "—";
            ChatUi.ChatKpiPromptSub.Text = summary.PartialCount > 0
                ? $"{Number(summary.PartialCount)} parciales (sin lecturas aisladas)"
                : "Sin bajas aisladas en este chat";
        }

        ChatUi.ChatKpiActivityTitle.Text = "Actividad del chat";
        ChatUi.ChatKpiActivityVal.Text = $"{Number(summary.QuestionCount)} {(summary.QuestionCount == 1 ? "prompt" : "prompts")}";
        var subParts = new List<string>();
        if (summary.TotalSteps > 0) subParts.Add($"{Number(summary.TotalSteps)} pasos");
        if (summary.TotalUsd.HasValue) subParts.Add($"{MoneyCompact(summary.TotalUsd)} API");
        else if (summary.TotalTokens > 0) subParts.Add($"{ShortNumber(summary.TotalTokens)} tok");
        ChatUi.ChatKpiActivitySub.Text = subParts.Count > 0 ? string.Join(" · ", subParts) : "Sin tokens medidos";

        var tipLines = new List<string> { $"{Number(summary.QuestionCount)} prompts · {Number(summary.TotalSteps)} pasos al modelo" };
        if (summary.TotalTokens > 0) tipLines.Add($"Tokens acumulados: {ShortNumber(summary.TotalTokens)}" + (summary.CachePct.HasValue ? $" (caché {summary.CachePct.Value.ToString("0.#", Locale)} %)" : ""));
        if (summary.TotalUsd.HasValue) tipLines.Add($"Equivalente API estimado: {Money(summary.TotalUsd)}");
        if (summary.Models.Length > 0) tipLines.Add($"Modelos: {string.Join(", ", summary.Models)}");
        ChatUi.ChatKpiActivityCard.ToolTip = string.Join("\n", tipLines);
    }

    private sealed record ChatQuotaEntry(ChatBlockSelection Selection, JsonElement Window, JsonElement Total)
    {
        public bool Active => Window.Get("active").ValueKind == JsonValueKind.True;
    }

    private static Dictionary<string, JsonElement> WindowTurns(JsonElement window) =>
        window.Rows("turns").ToDictionary(t => t.Text("reference") ?? "");

    private JsonElement RenderSessionQuota(ProviderState state, JsonElement summary, int turnCount,
        bool questions, string? pool, QuotaAvailability quota, bool useWeekly)
    {
        ChatUi.ChatBlocksModeBox.Visibility = VisibleWhen(quota.Both);
        ChatUi.SessionQuotaCard.Visibility = VisibleWhen(quota.Any);
        if (!quota.Any)
        {
            state.SelectedChatBlock = null;
            lastChatTimelineBars = [];
            return default;
        }

        Ui.ApplySegmentedSelection(useWeekly ? "10080" : "300", ChatUi.ChatBlocks5hBtn, ChatUi.ChatBlocksWeekBtn);

        ChatUi.SessionBlocksTitle.Text = (useWeekly ? "Consumo semanal de este chat" : "Consumo de este chat por ventanas de 5 h")
            + (pool is null ? "" : $" · {Ui.PoolLabel(pool)}");

        var windows = useWeekly ? summary.Rows("weeks") : summary.Rows("blocks").Concat(summary.Rows("current"));
        var minutes = useWeekly ? 10080 : 300;
        var entries = windows.Where(w => pool is null || w.Text("pool") == pool)
            .Select(w =>
            {
                var total = (useWeekly ? w : w.Get("short")).Get(questions ? "questions" : "automatic");
                var label = useWeekly
                    ? HierarchyRenderer.FormatShortWeekRange(w.Date("startsAt"), w.Date("endsAt"))
                    : HierarchyRenderer.Format5hRange(w.Date("startsAt"), w.Date("endsAt"));
                var key = HierarchyRenderer.WindowKey(w, minutes);
                return new ChatQuotaEntry(new ChatBlockSelection(key, label, minutes), w, total);
            })
            .Where(entry => entry.Active || entry.Total.Count("activities") is > 0)
            .DistinctBy(entry => entry.Selection.Key, StringComparer.Ordinal)
            .OrderBy(entry => entry.Active ? 1 : 0)
            .ThenBy(entry => entry.Window.Date("startsAt") ?? DateTimeOffset.MinValue)
            .ToArray();

        var selectedIdx = Array.FindIndex(entries, e => e.Selection.Key == state.SelectedChatBlock?.Key);
        var selectedEntry = selectedIdx >= 0 ? entries[selectedIdx] : null;
        if (state.SelectedChatBlock is not null && selectedEntry is null)
        {
            state.SelectedChatBlock = null;
            state.PromptsPager.Reset();
        }
        else if (selectedEntry is not null)
            state.SelectedChatBlock = selectedEntry.Selection;

        ChatUi.AllBlocksPillBtn.Content = $"Todo el chat ({Number(turnCount)})";
        Ui.SetButtonSelection(ChatUi.AllBlocksPillBtn, state.SelectedChatBlock is null);

        lastChatTimelineWeekly = useWeekly;
        lastChatTimelineBars = entries.Select(entry =>
        {
            string? weeklySummary = null;
            if (!useWeekly && quota.HasWeekly)
            {
                var weeklyDrops = entry.Window.Rows("weekly")
                    .Select(p => p.Get(questions ? "questions" : "automatic").Number("deltaPp"))
                    .Where(d => d.HasValue)
                    .ToArray();
                if (weeklyDrops.Length > 0)
                    weeklySummary = weeklyDrops.Length == 1
                        ? $"Semanal: {Ui.FormatDropText(weeklyDrops[0])}"
                        : $"Semanal: {string.Join(" / ", weeklyDrops.Select(Ui.FormatDropText))}";
            }
            return new ChartRenderer.ChatTimelineBar(
                entry.Selection.Key,
                entry.Selection.Label,
                entry.Window.Date("startsAt"),
                entry.Window.Date("endsAt"),
                entry.Window.Text("pool"),
                entry.Active,
                entry.Total.Number("deltaPp"),
                entry.Total.Number("exactPp") ?? 0,
                entry.Total.Number("partialPp") ?? 0,
                entry.Total.Number("usedPct"),
                entry.Total.Count("activities") ?? 0,
                entry.Total.Count("measured") ?? 0,
                entry.Total.Count("partial") ?? 0,
                weeklySummary);
        }).ToArray();

        ChatUi.SessionQuotaCard.Visibility = Visibility.Visible;
        RedrawChatQuotaBlocksChart();
        if (ChatUi.ChatQuotaBlocksChart.ActualWidth < 140)
            _ = Dispatcher.InvokeAsync(RedrawChatQuotaBlocksChart, DispatcherPriority.Loaded);

        RenderSelectedChatWindowBanner(state, entries, selectedIdx, useWeekly, questions);
        return selectedEntry?.Window ?? default;
    }

    private void RedrawChatQuotaBlocksChart()
    {
        if (ChatUi.ChatQuotaBlocksChart is null || !ChatUi.ChatQuotaBlocksChart.IsVisible) return;
        var state = Current;
        state.ChatTimelineViewportStart = ChartRenderer.DrawChatQuotaBlocksChart(
            ChatUi.ChatQuotaBlocksChart,
            ChatUi.SessionQuotaBlocksEmpty,
            ChatUi.ChatQuotaBlocksLegend,
            lastChatTimelineBars,
            lastChatTimelineWeekly,
            state.SelectedChatBlock?.Key,
            clickedKey =>
            {
                var current = Current;
                if (current.SelectedChatBlock?.Key == clickedKey)
                    current.SelectedChatBlock = null;
                else if (lastChatTimelineBars.FirstOrDefault(b => b.Key == clickedKey) is { } match)
                    current.SelectedChatBlock = new ChatBlockSelection(match.Key, match.Label, lastChatTimelineWeekly ? 10080 : 300);
                current.ChatTimelineFollowSelection = true;
                current.PromptsPager.Reset();
                current.PromptDetailOpen = false;
                RenderInteractions();
            },
            viewportStart: state.ChatTimelineViewportStart,
            followSelection: state.ChatTimelineFollowSelection,
            onPanViewport: nextStart =>
            {
                state.ChatTimelineViewportStart = nextStart;
                state.ChatTimelineFollowSelection = false;
                RedrawChatQuotaBlocksChart();
            });
    }

    private void RenderSelectedChatWindowBanner(ProviderState state, ChatQuotaEntry[] entries, int selectedIdx, bool weekly, bool questions)
    {
        if (ChatUi.ChatSelectedWindowCard is null || ChatUi.ChatSelectedWindowPanel is null) return;
        ChatUi.ChatSelectedWindowPanel.Children.Clear();
        if (selectedIdx < 0 || selectedIdx >= entries.Length)
        {
            ChatUi.ChatSelectedWindowCard.Visibility = Visibility.Collapsed;
            return;
        }

        ChatUi.ChatSelectedWindowCard.Visibility = Visibility.Visible;
        var entry = entries[selectedIdx];
        var primary = Ui.Theme("TextPrimary");
        var muted = Ui.Theme("TextMuted");
        var accent = Ui.Theme(weekly ? "AccentSecondary" : "AccentPrimary");
        var total = entry.Total;
        var drop = total.Number("deltaPp");
        var used = total.Number("usedPct");
        var count = total.Count("activities") ?? 0;

        var topBar = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock
        {
            Text = drop is > 0 ? Ui.FormatDropText(drop) : drop == 0 ? "0 % observado" : "Sin baja medida",
            Foreground = drop is > 0 ? accent : muted,
            FontSize = 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
        });
        if (used.HasValue)
            right.Children.Add(new TextBlock
            {
                Text = $" de {Percent(used)} en la cuenta",
                Foreground = muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 1, 0, 0),
            });

        if (entries.Length > 1)
        {
            right.Children.Add(Ui.BuildWindowStepper(selectedIdx, entries.Length, nextIdx =>
            {
                state.SelectedChatBlock = entries[nextIdx].Selection;
                state.ChatTimelineFollowSelection = true;
                state.PromptsPager.Reset();
                state.PromptDetailOpen = false;
                RenderInteractions();
            }));
        }

        var clearBtn = new Button { Content = "Ver todo ✕", Padding = new Thickness(9, 3, 9, 3), FontSize = 11.5, Margin = new Thickness(10, 0, 0, 0) };
        clearBtn.Click += ClearChatBlockFilter;
        right.Children.Add(clearBtn);

        DockPanel.SetDock(right, Dock.Right);
        topBar.Children.Add(right);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Ui.Icon(weekly ? "IconCalendarGeo" : "IconClockGeo", muted, 13, new Thickness(0, 0, 6, 0)));
        left.Children.Add(new TextBlock
        {
            Text = (weekly ? "Semana · " : "Ventana de 5 h · ") + entry.Selection.Label,
            Foreground = primary, FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        });
        if (entry.Active) left.Children.Add(HierarchyRenderer.CurrentBadge());
        left.Children.Add(new TextBlock
        {
            Text = $"· {Number(count)} {(questions ? (count == 1 ? "prompt" : "prompts") : (count == 1 ? "ejecución" : "ejecuciones"))}",
            Foreground = muted, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
        });
        topBar.Children.Add(left);
        ChatUi.ChatSelectedWindowPanel.Children.Add(topBar);

        if (used is > 0)
            ChatUi.ChatSelectedWindowPanel.Children.Add(HierarchyRenderer.QuotaBreakdown(total,
                "Baja medida de los turnos visibles de este chat. El resto incluye otros chats y actividad sin aislar.",
                scopedToSubset: true));
    }

    private static InteractionRow SessionRow(JsonElement turn, string? pool, bool questions, QuotaAvailability quota, bool filtered,
        JsonElement shortSlice, (JsonElement Turn, DateTimeOffset? Reset)[] weekSlices)
    {
        var time = turn.Date("sentAt") ?? turn.Date("startedAt") ?? turn.Date("lastRequestAt");
        var label = questions ? CleanPromptPreview(turn.Text("promptPreview")) : "Actividad automática del agente";
        var extra = questions ? Math.Max(0, (turn.Count("messageCount") ?? turn.Rows("messages").Count()) - 1) : 0;
        var suffix = extra > 0 ? $"[+{Number(extra)}]" : "";
        var effort = turn.Rows("reasoningEfforts").Where(v => v.ValueKind == JsonValueKind.String)
            .Select(v => EffortLabel(v.GetString())).ToArray();
        var calls = turn.Count("observedRequests");
        var totalTokens = turn.Count("tokensObserved") ?? 0;
        var tokenSamples = turn.Count("tokenSamples") ?? 0;
        var tokens = tokenSamples == 0 ? "—" : ShortNumber(totalTokens) + (tokenSamples < calls ? " · parcial" : "");
        var running = turn.Text("status") == "end-unobserved";

        var shortQuota = shortSlice.ValueKind == JsonValueKind.Object
            ? QuotaCell(shortSlice, running, "5 h · tramo de la ventana elegida")
            : QuotaCell(Impact(turn, 300, pool), running, "5 h");
        var measuredWeeks = weekSlices.Where(slice => slice.Turn.Number("deltaPp").HasValue).ToArray();
        var weeklyImpact = measuredWeeks.Length > 0 ? measuredWeeks[0].Turn : weekSlices.FirstOrDefault().Turn;
        var weeklyQuota = filtered ? QuotaCell(weeklyImpact, running, "Semanal · tramo de la ventana elegida")
            : QuotaCell(Impact(turn, 10080, pool), running, "Semanal");
        if (measuredWeeks.Length > 1)
            weeklyQuota = new PromptQuotaCell(null, $"{measuredWeeks.Length} tramos", "Parcial",
                "Semanal · el turno abarcó más de una semana de cuota.\n" + string.Join("\n", measuredWeeks.Select(slice =>
                    $"{Percent(slice.Turn.Number("deltaPp"))} · reinicio {slice.Reset?.ToLocalTime():dd/MM HH:mm}")));

        var measuredWindows = (quota.HasFiveHours, quota.HasWeekly) switch
        {
            (true, true) => new[] { shortQuota, weeklyQuota },
            (true, false) => [shortQuota],
            (false, true) => [weeklyQuota],
            _ => [],
        };
        var measurement = measuredWindows.Any(cell => cell.Status == "Compartida") ? "Compartida"
            : measuredWindows.Length > 0 && measuredWindows.All(cell => cell.Status == "Exacta") ? "Exacta"
            : measuredWindows.Any(cell => cell.Status is "Exacta" or "Parcial") ? "Parcial" : "Sin lectura";
        var hint = string.Join("\n\n", measuredWindows.Select(cell => cell.Hint));

        return new InteractionRow(
            turn.Text("reference") ?? "", time, time is { } stamp ? LocalTime(stamp) : "—",
            label, suffix, Labels(turn, "configuredModels"), effort.Length == 0 ? "—" : string.Join(", ", effort),
            calls, tokens, totalTokens, turn.Get("apiCost").Number("usd"), shortQuota, weeklyQuota,
            Number(calls), measurement, hint, turn);
    }

    private static PromptQuotaCell QuotaCell(JsonElement impact, bool running, string window)
    {
        var shared = impact.Text("status") == "shared" || impact.Count("otherTurns") is > 0;
        var rawDelta = impact.Number("deltaPp");
        var delta = shared ? null : rawDelta;
        var fluctuated = impact.Get("fluctuated").ValueKind == JsonValueKind.True;
        var crossedReset = impact.Get("crossedReset").ValueKind == JsonValueKind.True;
        var status = shared ? "Compartida" : impact.Text("status") switch
        {
            "observed" when !fluctuated => "Exacta",
            "observed" or "partial" => "Parcial",
            _ => "Sin lectura",
        };
        var explanation = status switch
        {
            "Exacta" when crossedReset => "El turno cruzó un reinicio de ventana; se sumó el tramo previo y el posterior al reinicio.",
            "Exacta" => "Dos lecturas comparables rodean el turno sin otra actividad local detectada.",
            "Compartida" => "La baja mostrada corresponde a la cuenta en ese tramo (coincidió con otra actividad simultánea y no se atribuye en exclusiva a este prompt).",
            "Parcial" when crossedReset => "El turno cruzó un reinicio de ventana con una breve brecha previa; se muestra la suma medida.",
            "Parcial" when fluctuated && impact.Get("before").Text("source") == "agy-cli" =>
                "Antigravity alterna entre réplicas de backend con pequeño desfasaje (hasta ~0,9 pp); se muestra la diferencia neta medida.",
            "Parcial" when fluctuated => "La cuota fluctuó levemente. Se muestra la baja neta del tramo con lecturas.",
            "Parcial" => "Se pudo medir un tramo del turno.",
            _ when impact.Text("status") == "coverage-incomplete" => "Faltan registros locales en ese tramo para atribuir la baja.",
            _ when impact.Text("status") == "discontinuity" => "Las lecturas cruzan un reinicio sin muestras previas o un cambio de cuenta.",
            _ when running => "El turno sigue en curso y faltan lecturas comparables.",
            _ => "Faltan dos lecturas comparables para calcular la baja.",
        };

        var before = AvailableReading(impact.Get("before"));
        var after = AvailableReading(impact.Get("after"));
        var readings = before is not null && after is not null ? $"\nCuota disponible · {before} → {after}" : "";
        var integerWeekNote = impact.Count("minutes") == 10080 && delta is 0 or 1
            && impact.Get("before").Text("source") is "app-server" or "rollout"
            ? "\nNota: Codex reporta la cuota en enteros de 1 %, por lo que 0 % o 1 % puede arrastrar fracción de turnos previos."
            : "";
        var displayText = shared
            ? (rawDelta is > 0 ? $"{Percent(rawDelta)} (cta.)" : "—")
            : Percent(delta);
        return new PromptQuotaCell(delta, displayText, status, $"{window} · {status}\n{explanation}{readings}{integerWeekNote}", IsShared: shared);
    }

    private void SortInteractions(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var column = e.Column.SortMemberPath;
        interactionSortDirection = interactionSortColumn == column
            ? interactionSortDirection == ListSortDirection.Descending ? ListSortDirection.Ascending : ListSortDirection.Descending
            : column is nameof(InteractionRow.At) or nameof(InteractionRow.ShortQuota) or nameof(InteractionRow.WeeklyQuota)
                or nameof(InteractionRow.Calls) or nameof(InteractionRow.TotalTokens)
                ? ListSortDirection.Descending : ListSortDirection.Ascending;
        interactionSortColumn = column;
        RenderInteractions();
    }

    private void ResetInteractionSort(object sender, RoutedEventArgs e)
    {
        interactionSortColumn = nameof(InteractionRow.At);
        interactionSortDirection = ListSortDirection.Descending;
        RenderInteractions();
    }

    private void ShowInteractionSort()
    {
        foreach (var column in ChatUi.InteractionsGrid.Columns)
        {
            var selected = column.SortMemberPath == interactionSortColumn;
            column.SortDirection = selected ? interactionSortDirection : null;
            if (column.Header is not string text) continue;
            var name = text.TrimEnd(' ', '↑', '↓');
            var header = selected ? $"{name} {(interactionSortDirection == ListSortDirection.Descending ? "↓" : "↑")}" : name;
            if (text != header) column.Header = header;
        }
        var direction = interactionSortDirection == ListSortDirection.Descending;
        var byDate = interactionSortColumn == nameof(InteractionRow.At);
        ChatUi.ResetInteractionSortButton.Visibility = byDate && direction ? Visibility.Collapsed : Visibility.Visible;
    }

    private List<InteractionRow> OrderInteractions(IEnumerable<InteractionRow> rows) => interactionSortColumn switch
    {
        nameof(InteractionRow.Label) => SortRows(rows, row => row.Label, TextOrder),
        nameof(InteractionRow.Model) => SortRows(rows, row => row.Model == "—" ? null : row.Model, TextOrder),
        nameof(InteractionRow.ShortQuota) => SortRows(rows, row => row.ShortQuota.Value),
        nameof(InteractionRow.WeeklyQuota) => SortRows(rows, row => row.WeeklyQuota.Value),
        nameof(InteractionRow.Calls) => SortRows(rows, row => row.Calls == "—" ? null : row.Count),
        nameof(InteractionRow.TotalTokens) => SortRows(rows, row => row.TokensShort == "—" ? (long?)null : row.TotalTokens),
        nameof(InteractionRow.Measurement) => SortRows(rows, row => row.Measurement, TextOrder),
        _ => SortRows(rows, row => row.At),
    };

    private List<InteractionRow> SortRows<T>(IEnumerable<InteractionRow> rows, Func<InteractionRow, T> key,
        IComparer<T>? comparer = null)
    {
        var presentFirst = rows.Select(row => (Row: row, Key: key(row))).OrderBy(item => item.Key is null);
        var ranked = interactionSortDirection == ListSortDirection.Descending
            ? presentFirst.ThenByDescending(item => item.Key, comparer)
            : presentFirst.ThenBy(item => item.Key, comparer);
        return ranked.ThenByDescending(item => item.Row.At).Select(item => item.Row).ToList();
    }
}

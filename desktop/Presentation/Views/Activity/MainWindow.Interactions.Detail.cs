using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Modules.Analytics;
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
        InteractionRow ChatRow,
        ActivityPromptSelection? Directory = null);

    private ModalPromptContext? activeModalPrompt;
    private long skillPromptRevision;

    private PromptDetailModalView? MountedPrompt => PromptOverlay.Child as PromptDetailModalView;
    internal PromptDetailModalView PromptDetailModal
    {
        get
        {
            if (MountedPrompt is { } mounted) return mounted;
            var modal = new PromptDetailModalView { Visibility = Visibility.Collapsed };
            modal.ModeChanged += UpdateSelectedInteractionDetail;
            modal.CloseInteractionDetailRequested += CloseInteractionDetail;
            modal.UseBenchmarkPromptRequested += UseBenchmarkPrompt;
            modal.NavigatePrevPromptRequested += NavigatePrevPrompt;
            modal.NavigateNextPromptRequested += NavigateNextPrompt;
            PromptOverlay.Child = modal;
            return modal;
        }
    }

    private bool HasCurrentSession => Current.PendingSession is null && ActiveSessionOption(Current) is { } session &&
        session.Reference == Current.CurrentInteractions.Text("selectedSession");

    private void OpenPromptModalFromChatRow(InteractionRow row, bool refreshPage = false)
    {
        var session = ActiveSessionOption(Current);
        OpenPromptModal(new(row.Key, session?.Reference, session?.Label, SelectedChatQuotaPool(), row), refreshPage);
    }

    // A prompt opened from the distribution stays over that distribution. Loading the
    // technical detail uses the same turn request as the chat, without switching sessions.
    private void OpenDirectoryPrompt(ActivityPromptSelection selection)
    {
        if (IsSingleChatSelected() || activePage != "activity" || CurrentActivityWindow()?.Key != selection.Period.Key ||
            hierarchySelections[activeProvider].Timeline) return;
        var item = selection.Current;
        var row = item.ToRow(selection.Period.Minutes == 10080);
        OpenPromptModal(new(row.Key, item.Session, item.Title, AggregatePool, row, selection), false);
    }

    private void OpenPromptModal(ModalPromptContext prompt, bool refreshPage)
    {
        ActivityDialogs.Close();
        if (!Current.PromptDetailOpen) PromptDetailModal.SetExpanded(false);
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
        ActivityDialogs.Close();
        if (activityJourneys.TryGetValue(activeProvider, out var journey)) journey.OpenPrompt = null;
        var restoreRow = activeModalPrompt is { Directory: null } chat ? chat.ChatRow : null;
        Current.PromptDetailOpen = false;
        Current.TurnDetailRequest = null;
        activeModalPrompt = null;
        var grid = ChatUi?.InteractionsGrid;
        grid?.UnselectAll();
        MountedPrompt?.Dismiss(() =>
        {
            if (restoreRow is null ||
                Keyboard.FocusedElement is UIElement target && target.IsVisible && !PromptDetailModal.IsKeyboardFocusWithin) return;
            if (ChatUi?.Latest?.Key == restoreRow.Key)
            {
                ChatUi.LastPromptButton.Focus();
                return;
            }
            if (grid?.IsVisible != true) return;
            if (grid.ItemContainerGenerator.ContainerFromItem(restoreRow) is not DataGridRow row) return;
            row.Focus();
        });
    }

    private void NavigatePrevPrompt(object sender, RoutedEventArgs e) => NavigateModalPrompt(-1);
    private void NavigateNextPrompt(object sender, RoutedEventArgs e) => NavigateModalPrompt(1);

    private void NavigateModalPrompt(int delta)
    {
        if (activeModalPrompt?.Directory is { } directory)
        {
            int target = directory.Index + delta;
            if (target >= 0 && target < directory.Prompts.Length)
                OpenDirectoryPrompt(directory with { Index = target });
            return;
        }
        if (activeModalPrompt?.ChatRow is not { } current) return;
        var index = promptRows.FindIndex(row => row.Key == current.Key);
        var next = index + delta;
        if (index < 0 || next < 0 || next >= promptRows.Count) return;

        OpenPromptModalFromChatRow(promptRows[next], refreshPage: true);
        if (ChatUi.InteractionsGrid.SelectedItem is InteractionRow selected)
            ChatUi.InteractionsGrid.ScrollIntoView(selected);
    }

    private JsonElement SelectedTurn(ModalPromptContext ctx, out bool matchesRow)
    {
        var response = Current.TurnDetail;
        var detail = InteractionAnalyticsService.TurnForPool(response, ctx.Pool);
        matchesRow = detail.ValueKind == JsonValueKind.Object && detail.Text("reference") == ctx.Key &&
            (response.Text("session") is not { } session || session == ctx.SessionRef) &&
            (ctx.Directory is not null || detail.Text("lastRequestAt") == ctx.ChatRow.Raw.Text("lastRequestAt") &&
                    detail.Text("endedAt") == ctx.ChatRow.Raw.Text("endedAt") &&
                    detail.Count("observedRequests") == ctx.ChatRow.Count);
        return matchesRow ? detail : ctx.ChatRow.Raw;
    }

    private void UpdateSkillPrompt(bool request)
    {
        if (ActivityDialogs.CurrentContent is not SkillCardView { Expanded: { } prompt } card) return;
        var state = Current;
        var detail = state.TurnDetail;
        var samePrompt = detail.Text("reference") == prompt.Key && detail.Text("session") == prompt.Session;
        // The collector can advance while a requested message is still in transit.
        if (request) skillPromptRevision = state.ChatRevision;
        var current = samePrompt && state.TurnDetailRevision >= skillPromptRevision;
        if (!request && !current && state.TurnDetailError != prompt.Key) return;
        var (text, partial) = prompt.ReadText(current ? detail : prompt.Source);
        var canLoad = request && !current && partial && state.ChatRevision > 0 && state.Active != null &&
            !state.Stopping && prompt.Session.Length != 0 && prompt.Key.Length != 0;
        var clipped = current && detail.Rows("messages").Any(m => m.Get("truncated").ValueKind == JsonValueKind.True);
        card.ShowText(text, canLoad ? "Cargando el mensaje…" : clipped ? "Texto recortado por su extensión" :
            partial ? "Vista previa · Texto completo no disponible" : null);
        if (canLoad) _ = RequestTurnDetailAsync(state, prompt.Key);
    }

    private void UpdateSelectedInteractionDetail()
    {
        if (ActivityDialogs.CurrentContent is SkillCardView)
        {
            UpdateSkillPrompt(request: false);
            return;
        }
        if (!Current.PromptDetailOpen || activeModalPrompt is not { } ctx)
        {
            MountedPrompt?.Dismiss(() => { });
            return;
        }

        var state = Current;
        var modal = PromptDetailModal;
        var directory = ctx.Directory;
        var idx = directory?.Index ?? promptRows.FindIndex(row => row.Key == ctx.Key);
        var count = directory?.Prompts.Length ?? promptRows.Count;
        if (idx < 0)
        {
            CloseInteractionDetail(this, new RoutedEventArgs());
            return;
        }
        modal.PromptNavGroup.Visibility = VisibleWhen(count > 1);
        modal.PromptPosition.Text = $"{Number(idx + 1)} de {Number(count)}";
        modal.PrevPromptBtn.IsEnabled = idx > 0;
        modal.NextPromptBtn.IsEnabled = idx < count - 1;

        if (directory is null) ctx = ctx with { ChatRow = promptRows[idx] };
        activeModalPrompt = ctx;
        modal.Open();
        if (!modal.Expanded)
        {
            modal.ShowSummary(new PromptInspection(ctx.ChatRow, ChatQuota(),
                directory is null ? completePeriodCost : directory.PeriodCost));
            return;
        }

        var turn = SelectedTurn(ctx, out var matchesRow);
        var hasTurnObject = turn.ValueKind == JsonValueKind.Object;
        var hasDetails = hasTurnObject && turn.Get("requests").ValueKind == JsonValueKind.Array;

        var origin = state.AvailableSessions.FirstOrDefault(s => s.Reference == ctx.SessionRef);
        var project = origin is null ? null : state.AvailableProjects.FirstOrDefault(p => p.Reference == origin.ProjectReference);
        var title = origin?.Label ?? ctx.ChatTitle;
        modal.ModalChatEyebrowRow.Visibility = VisibleWhen(!string.IsNullOrWhiteSpace(title));
        modal.ModalChatEyebrow.Text = project is null ? title ?? "" : $"{project.DisplayName}  ›  {title}";

        modal.TurnDetailStatus.Visibility = hasDetails ? Visibility.Collapsed : Visibility.Visible;
        if (!hasDetails)
        {
            // A response without matching calls won't change until a new snapshot arrives.
            var answered = state.TurnDetailError == ctx.Key ||
                state.TurnDetailRevision == state.ChatRevision && state.TurnDetail.Text("reference") == ctx.Key;
            modal.TurnDetailStatus.Text = answered ? "No se pudo cargar el turno completo."
                : state.Active is null || state.Stopping ? "Reanudá el monitor para cargar el turno completo."
                : "Cargando prompt completo, llamadas y herramientas…";
            if (!answered) _ = RequestTurnDetailAsync(state, ctx.Key);
        }
        else if (matchesRow && state.TurnDetailRevision != state.ChatRevision && state.TurnDetailError != ctx.Key)
            _ = RequestTurnDetailAsync(state, ctx.Key);

        var kind = turn.Text("kind");
        var question = kind == "question" || kind is null && directory is not null;
        modal.BenchmarkUsePrompt.Visibility = VisibleWhen(kind == "question" && turn.Date("sentAt").HasValue && turn.Date("endedAt").HasValue);
        var sent = turn.Date("sentAt") ?? ctx.ChatRow.At;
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
        modal.CopyPromptBtn.ToolTip = messages.Length > 1 ? "Solo se copia el mensaje inicial." : null;
        modal.MessageHeading.Text = messages.Length > 1 ? $"Tus mensajes ({messages.Length})" : "Tu mensaje";

        modal.TechnicalModel.Model = ctx.ChatRow.Model;
        modal.TechnicalModel.Effort = ctx.ChatRow.Effort;
        modal.TechnicalModel.Duration = PromptDuration(turn.Count("durationMs") ?? ctx.ChatRow.DurationMs);
        modal.TechnicalModel.ToolTip = turn.Date("startedAt") is { } start && turn.Date("endedAt") is { } end
            ? $"{LocalTime(start)} → {LocalTime(end)}" : null;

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
        modal.CallsSummary.Visibility = VisibleWhen(observedCalls.HasValue);
        if (observedCalls is { } totalCalls) modal.TotalCalls.Text = CountLabel(totalCalls, "llamada");
        if (hasTurnObject) RenderPromptTechnicalData(turn, observedCalls, delegated);
        else modal.ApiSummary.Visibility = Visibility.Collapsed;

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
        if ((directory?.Period ?? state.SelectedChatBlock) is { CalendarWeek: false } block)
        {
            var row = ctx.ChatRow;
            if (block.Minutes == 300 && quota.HasFiveHours)
                SetSliceImpact(row.ShortQuota, modal.ShortImpactCard, modal.ShortImpact, modal.ShortReadings, modal.ShortExplanation);
            if (quota.HasWeekly)
                SetSliceImpact(row.WeeklyQuota, modal.WeekImpactCard, modal.WeekImpact, modal.WeekReadings, modal.WeekExplanation);
        }

        var comparison = modal.PromptConsumption.Controller;
        if (question && quota.Any && (!matchesRow || kind is null))
        {
            comparison.Unavailable(hasDetails ? "No hay una lectura del turno completo que coincida con este prompt."
                : modal.TurnDetailStatus.Text);
            modal.TurnDetailStatus.Visibility = Visibility.Collapsed;
        }
        else comparison.Render(matchesRow && quota.Any ? turn : default, ctx.ChatRow, activePool, state.AccountScope);

        var tools = hasTurnObject ? turn.Rows("toolCalls").ToArray() : [];
        var toolCount = hasTurnObject ? (turn.Count("observedTools") ?? 0) : 0;
        modal.ToolsTab.Visibility = VisibleWhen(tools.Length > 0);
        modal.ToolsTab.Header = $"Herramientas ({Number(Math.Max(toolCount, tools.Length))})";
        modal.ToolsCoverage.Visibility = VisibleWhen(toolCount > tools.Length);
        modal.ToolsCoverage.Text = $"Invocaciones más recientes · {Number(tools.Length)} de {Number(toolCount)}";

        var (toolsPageRaw, _) = Current.ToolsPager.Slice(tools);
        modal.InteractionToolGrid.ItemsSource = toolsPageRaw.Select(tool => (object)new
        {
            Time = tool.Date("at") is { } at ? ClockTime(at) : "—",
            Actor = tool.Text("actor"),
            Name = tool.Text("name"),
        }).ToArray();
        Paginator.RenderBar(modal.ToolsPagerBar, modal.ToolsPager, modal.ToolsPageInfo,
            tools.Length, Current.ToolsPager, Paginator.TableSizes, UpdateSelectedInteractionDetail);

        var skills = SkillUsage.ForDetail(turn, ctx.ChatRow.Skills);
        modal.TechnicalSkills.Render(skills);
        modal.SkillsTab.Header = $"Skills ({Number(skills.Length)})";
        modal.SkillsTab.Visibility = VisibleWhen(skills.Length > 0);
        RenderPromptAgents(turn, activePool, quota, steps, delegated);
        RenderPromptTimeline(turn, hasDetails, activePool, quota, skills);
        modal.CallsTab.Header = "Llamadas";
        modal.CallsTab.Visibility = VisibleWhen(requests.Length > 0);
        modal.CallsCoverage.Visibility = VisibleWhen(steps > requests.Length);
        modal.CallsCoverage.Text = $"Llamadas más recientes · {Number(requests.Length)} de {Number(steps)}";
        modal.TokenTab.Visibility = VisibleWhen(hasTurnObject);
        modal.DetailTabs.Visibility = VisibleWhen(hasTurnObject || skills.Length > 0);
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
                Model = ModelLabel(request.Text("model") ?? "Sin identificar"),
                Effort = request.Text("effort"),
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
        var delegation = delegated == 1 ? "1 delegada" : $"{Number(delegated)} delegadas";
        modal.CallsValue.Text = calls is { } count ? Number(count) + (delegated > 0 ? $" · {delegation}" : "") : "—";
        modal.CallsValue.ToolTip = "Total de llamadas al modelo, incluidas las delegadas.";

        var turnTotalTokens = turn.Count("tokensObserved") ?? 0;
        var apiCost = turn.Get("apiCost");
        var maxCtxTok = turn.Count("maxContextTokens");
        if (turn.Get("maxContextTokens").ValueKind == JsonValueKind.Undefined &&
            apiCost.Count("maxContextTokens") is > 0 and var legacyContext)
            maxCtxTok = legacyContext;
        modal.MaxContextMetric.Visibility = VisibleWhen(maxCtxTok.HasValue);
        modal.ContextValue.Text = maxCtxTok is { } maximum ? $"{ShortNumber(maximum)} tokens" : "—";

        var parts = TokenComposition.Read(turn);
        modal.ReuseMetric.Visibility = VisibleWhen(parts.Context > 0);
        modal.CacheReuseValue.Text = parts.Context > 0 ? Percent(100.0 * parts.CacheRead / parts.Context) : "—";
        modal.CacheReuseValue.ToolTip = parts.Context > 0
            ? $"{Number(parts.CacheRead)} tokens leídos de caché sobre {Number(parts.Context)} tokens de entrada con desglose."
            : "Requiere un desglose de los tokens de entrada.";

        var counted = turn.Count("tokenSamples") ?? 0;
        modal.InteractionTokens.Text = counted == 0 ? "Sin datos de tokens" : $"{ShortNumber(turnTotalTokens)} tokens";
        modal.TokenNote.Text = parts.Samples < counted
            ? $"Desglose parcial · {Number(parts.Samples)} de {CountLabel(steps, "llamada")} con datos comparables."
            : counted > 0 && counted < steps
                ? $"Total parcial · {Number(counted)} de {CountLabel(steps, "llamada")} con datos de tokens."
                : "";
        modal.TokenNote.Visibility = VisibleWhen(modal.TokenNote.Text.Length > 0);
        modal.InteractionTokens.ToolTip = calls.HasValue
            ? $"Llamadas con datos de tokens · {Number(counted)} de {Number(steps)}"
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
        modal.ApiSummary.Visibility = VisibleWhen(coverage.Usd.HasValue);
        modal.ApiValue.Text = $"API · {UsdAmount(coverage.Usd, coverage.IsPartial)}";
        modal.InteractionApiCost.Text = $"Equivalente API · {UsdAmount(coverage.Usd, coverage.IsPartial)}";
        var costs = new List<string>();
        if ((coverage.IsPartial || coverage.Usd is null) && coverage.CoverageLabel is { } available)
            costs.Add(available);
        if (ApiPriceCoverage.ExplainGap(apiCost, InteractionAnalyticsService.JoinLabels(turn, "configuredModels")) is { } note)
            costs.Add(note);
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
        modal.TokenBar.Visibility = modal.TokenBarLegend.Visibility = VisibleWhen(modal.TokenBarLegend.Children.Count > 0);
        var noEvidence = counted == 0 && !coverage.Usd.HasValue && costs.Count == 0;
        modal.CostDetails.Visibility = VisibleWhen(!noEvidence);
        if (noEvidence) modal.InteractionTokens.Text = "Sin datos de tokens para calcular el equivalente API.";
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
        if (fullAmount == amount.Text && !slice.Partial) return;
        if (fullAmount == amount.Text && readings.Visibility == Visibility.Visible)
            readings.Text = $"Turno completo · {readings.Text}";
        else
            readings.Visibility = Visibility.Collapsed;
        explanation.Text = slice.IsShared ? "Compartida · ventana elegida" :
            slice.Partial ? "Medición parcial" : slice.Value.HasValue ? "Medida" : slice.Status;
        explanation.Visibility = VisibleWhen(!string.IsNullOrWhiteSpace(explanation.Text) && explanation.Text != amount.Text);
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
            _ => Percent(delta),
        };
        if (isShared || delta is null or 0)
            amount.SetResourceReference(TextBlock.ForegroundProperty, isShared ? "AccentAmber" : "TextMuted");
        else
            amount.SetResourceReference(TextBlock.ForegroundProperty, amount.Name == "WeekImpact" ? "AccentSecondary" : "AccentPrimary");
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

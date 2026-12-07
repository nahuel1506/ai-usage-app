using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private string? SelectedProjectFilter()
    {
        if (ActivityUi.ProjectPicker?.SelectedItem is not ProjectOption proj || proj.Reference == "*") return null;
        return proj.Reference == "" ? "Sin proyecto" : (proj.RawName ?? proj.Label);
    }

    private bool IsSingleChatSelected() =>
        ActivityUi.SessionPicker?.SelectedItem is SessionOption s && s.Reference != "*";

    private void UpdateActivityChrome()
    {
        if (ActivityUi.ActProvCodexBtn is null) return;
        var isCodex = activeProvider == ProviderKind.Codex;
        var isAg = activeProvider == ProviderKind.Antigravity;
        var isClaude = activeProvider == ProviderKind.ClaudeCode;

        static void ApplyProviderTabStyle(Button? btn, bool selected)
        {
            if (btn is null) return;
            btn.SetResourceReference(Control.BackgroundProperty, selected ? "BgSurfaceTint" : "BgSurface");
            btn.SetResourceReference(Control.BorderBrushProperty, selected ? "AccentPrimary" : "BorderSubtle");
            btn.BorderThickness = new Thickness(selected ? 1.8 : 1.0);
        }

        ApplyProviderTabStyle(ActivityUi.ActProvCodexBtn, isCodex);
        ApplyProviderTabStyle(ActivityUi.ActProvAgBtn, isAg);
        ApplyProviderTabStyle(ActivityUi.ActProvClaudeBtn, isClaude);

        SyncActivityScopeVisibility();

        if (ActivityUi.ActCodexPlanText is not null && providers[ProviderKind.Codex].LatestSample is { } cs)
            ActivityUi.ActCodexPlanText.Text = FormatPlanLabel(cs.Quota.Text("plan"), cs.IsWeeklyOnly, ProviderKind.Codex);
        if (ActivityUi.ActAgPlanText is not null && providers[ProviderKind.Antigravity].LatestSample is { } ags)
            ActivityUi.ActAgPlanText.Text = AntigravityQuotaLabel(ags);
        if (ActivityUi.ActClaudePlanText is not null && providers[ProviderKind.ClaudeCode].LatestSample is { } cls)
            ActivityUi.ActClaudePlanText.Text = FormatPlanLabel(cls.Quota.Text("plan"), cls.IsWeeklyOnly, ProviderKind.ClaudeCode);
    }

    private void SyncWindowMode(ProviderState state)
    {
        if (state.Kind != activeProvider) return;
        var quota = state.QuotaFor();
        var chatQuota = state.QuotaFor(SelectedChatQuotaPool());
        ChatUi.ChatQuotaPoolBox.Visibility = VisibleWhen(state.Kind == ProviderKind.Antigravity &&
            state.QuotaFor("gemini").Any && state.QuotaFor("claude_gpt").Any);
        ChatUi.ChatKpiLiveCard.Visibility = ChatUi.ChatKpiWindowAvgCard.Visibility =
            ChatUi.ChatKpiPromptCard.Visibility = VisibleWhen(chatQuota.Any);

        ChatUi.SessionCompCol5h.Visibility = VisibleWhen(chatQuota.HasFiveHours);
        ChatUi.SessionCompColWeek.Visibility = VisibleWhen(chatQuota.HasWeekly);

        if (!quota.Any) activeAnalyticsMode = "api";
        else if (activeAnalyticsMode == "5h" && !quota.HasFiveHours) activeAnalyticsMode = "week";
        else if (activeAnalyticsMode == "week" && !quota.HasWeekly) activeAnalyticsMode = "5h";
        else if (!userPickedAnalyticsMode) activeAnalyticsMode = quota.HasFiveHours ? "5h" : "week";
        if (activeAnalyticsMode is "5h" or "week") lastAnalyticsQuotaWindow = activeAnalyticsMode;

        UpdateAnalyticsModeButtons();
        ApplyAnalyticsModeLayout(animate: false);
    }

    private void ClearProviderView()
    {
        AggregateUi.ApiCostCard.Value = AggregateUi.QuotaRateCard.Value = AggregateUi.CacheSavingsCard.Value = AggregateUi.PaceCard.Value = "—";
        AggregateUi.CacheSavingsCard.BadgeLabel.Text = "";
        AggregateUi.CacheSavingsCard.Bar.Value = 0;
        ChatUi.InteractionsGrid.ItemsSource = null;
        ChatUi.InteractionCoverage.Text = "";
        ChatUi.InteractionDetail.Visibility = Visibility.Collapsed;
        ChatUi.SessionQuotaCard.Visibility = Visibility.Collapsed;
        ChatUi.SessionComparisonCard.Visibility = Visibility.Collapsed;
        ChatUi.SessionComparisonEmpty.Visibility = Visibility.Collapsed;
        SetChatStatus("Buscando chats…");
    }

    private void ResetActivityFilters(object sender, RoutedEventArgs e)
    {
        var state = Current;
        state.SelectedProject = "*";
        state.SelectedChatFilter = "*";
        state.SelectedChatBlock = null;
        state.PendingSession = null;
        state.PromptDetailOpen = false;
        state.ModelEffortPager.Reset();
        state.PromptsPager.Reset();
        state.ToolsPager.Reset();
        state.RequestsPager.Reset();
        state.SessionCompPager.Reset();
        hierarchySelections[activeProvider].ResetAll();

        updatingSessionPicker = true;
        try
        {
            if (ActivityUi.ProjectPicker.ItemsSource is ProjectOption[] projs && projs.Length > 0)
                ActivityUi.ProjectPicker.SelectedItem = projs.FirstOrDefault(p => p.Reference == "*") ?? projs[0];
            UpdateSessionPicker(state);
            if (ActivityUi.SessionPicker.ItemsSource is SessionOption[] items && items.Length > 0)
                ActivityUi.SessionPicker.SelectedItem = items.FirstOrDefault(s => s.Reference == "*") ?? items[0];
        }
        finally { updatingSessionPicker = false; }

        SetChatStatus(null);
        ShowAggregateSelection(AggregateUi.IsVisible);
    }

    private void ShowAggregateSelection(bool wasVisible)
    {
        SyncActivityScopeVisibility();
        if (!wasVisible) RenderCostAnalytics();
        RenderAnalyticsPage();
        if (!wasVisible) _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
    }

    private async void OpenChatFromExplorer(string sessionRef)
    {
        try
        {
            var state = Current;
            var target = state.AvailableSessions.FirstOrDefault(s => s.Reference == sessionRef);
            if (target is null) return;
            state.SelectedChatFilter = sessionRef;
            state.SelectedChatBlock = null;
            state.PromptsPager.Reset();
            state.ToolsPager.Reset();
            state.RequestsPager.Reset();
            state.PromptDetailOpen = false;

            updatingSessionPicker = true;
            try
            {
                if (ActivityUi.ProjectPicker.ItemsSource is ProjectOption[] projs && !string.IsNullOrEmpty(target.ProjectReference))
                {
                    var projMatch = projs.FirstOrDefault(p => p.Reference == target.ProjectReference);
                    if (projMatch is not null) ActivityUi.ProjectPicker.SelectedItem = projMatch;
                }
                UpdateSessionPicker(state);
                if (ActivityUi.SessionPicker.ItemsSource is SessionOption[] sess)
                {
                    var sMatch = sess.FirstOrDefault(s => s.Reference == sessionRef);
                    if (sMatch is not null) ActivityUi.SessionPicker.SelectedItem = sMatch;
                }
            }
            finally { updatingSessionPicker = false; }

            SyncActivityScopeVisibility();
            MainScroll.ScrollToTop();
            if (ActivityUi.SessionPicker.SelectedItem is SessionOption chosen && chosen.Reference != "*" && NeedsSession(state, chosen))
                await RequestSession(state, chosen);
            else
                RenderInteractions();
        }
        catch (Exception error)
        {
            App.LogCrash("OpenChatFromExplorer", error);
            NotifyRecoverableError(error);
        }
    }

    private void SyncActivityScopeVisibility()
    {
        var singleChat = IsSingleChatSelected();
        var hasFilter = SelectedProjectFilter() is not null || singleChat;
        var wasSingleChat = ChatUi?.Visibility == Visibility.Visible;
        if (AggregateUi is not null)
            AggregateUi.Visibility = singleChat ? Visibility.Collapsed : Visibility.Visible;
        if (ChatUi is not null)
            ChatUi.Visibility = singleChat ? Visibility.Visible : Visibility.Collapsed;
        if (wasSingleChat != singleChat && ActivityPanel.Visibility == Visibility.Visible)
        {
            FrameworkElement? revealed = singleChat ? ChatUi : AggregateUi;
            if (revealed is not null) Motion.RevealView(revealed, offsetY: 4, durationMs: 145);
        }
        if (ActivityUi.ActivityPeriodBox is not null)
            ActivityUi.ActivityPeriodBox.Visibility = singleChat ? Visibility.Collapsed : Visibility.Visible;
        if (ActivityUi.ResetActivityFiltersBtn is not null)
        {
            ActivityUi.ResetActivityFiltersBtn.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
            ActivityUi.ResetActivityFiltersBtn.Margin = !singleChat ? new Thickness(8, 0, 0, 0) : new Thickness(0);
        }
    }

    private void SelectChatBlockGranularity(object sender, RoutedEventArgs e)
    {
        var minutes = int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        if (minutes == chatBlocksGranularity) return;
        chatBlocksGranularity = minutes;
        Current.SelectedChatBlock = null;
        Current.ChatTimelineViewportStart = -1;
        Current.ChatTimelineFollowSelection = true;
        Current.PromptsPager.Reset();
        RenderInteractions();
    }

    private void ClearChatBlockFilter(object sender, RoutedEventArgs e)
    {
        if (Current.SelectedChatBlock is null) return;
        Current.SelectedChatBlock = null;
        Current.PromptsPager.Reset();
        RenderInteractions();
    }

    private void StoreInteractionIndex(ProviderState state, JsonElement details, long revision)
    {
        if (state.SessionSelectionId != details.Text("selectionId")) return;
        state.PendingSession = null;
        state.ChatRevision = revision;
        state.TurnDetailError = null;
        state.CurrentInteractions = details;
        state.AvailableSessions = details.Rows("sessions").Select(session =>
        {
            var fallback = session.Date("startedAt") is { } started ? $"Chat · {LocalTime(started)}" : "Chat local";
            var title = session.Text("title");
            var label = !string.IsNullOrEmpty(title) ? title : fallback;
            return new SessionOption(session.Text("reference") ?? "", label, session.Date("updatedAt") ?? session.Date("startedAt"),
                session.Get("partial").ValueKind == JsonValueKind.True,
                session.Text("projectReference") ?? "");
        }).OrderByDescending(session => session.UpdatedAt).ThenBy(session => session.Label, TextOrder).ToArray();
        if (state.Kind == activeProvider) RenderInteractionIndex(state);
    }

    private void RenderInteractionIndex(ProviderState state, bool renderContent = true)
    {
        var details = state.CurrentInteractions;
        if (details.ValueKind != JsonValueKind.Object) return;
        var actual = details.Text("selectedSession");
        var preferredProject = state.SelectedProject;

        var countsByProject = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in state.AvailableSessions)
            countsByProject[s.ProjectReference] = countsByProject.GetValueOrDefault(s.ProjectReference) + 1;

        var projects = new List<ProjectOption> { new("*", $"Todos los proyectos ({state.AvailableSessions.Length})", null) };
        foreach (var project in details.Rows("projects"))
        {
            if (project.Text("reference") is not { } key || project.Text("name") is not { } name) continue;
            var local = project.Get("local").ValueKind == JsonValueKind.True ? " · local" : "";
            projects.Add(new ProjectOption(key, $"{name}{local} ({countsByProject.GetValueOrDefault(key)})", name));
        }
        var ungrouped = countsByProject.GetValueOrDefault("");
        var staleCatalog = details.Get("projectCatalogStale").ValueKind == JsonValueKind.True;
        ActivityUi.ProjectPicker.ToolTip = staleCatalog
            ? details.Date("projectCatalogAt") is { } catalogAt
                ? $"Catálogo sin actualizar · última lectura {LocalTime(catalogAt)}"
                : "Esperando catálogo de proyectos de Codex"
            : null;
        if (ungrouped > 0)
            projects.Add(new ProjectOption("", staleCatalog ? $"Proyecto pendiente ({ungrouped})" : $"Sin proyecto ({ungrouped})", "Sin proyecto"));

        updatingSessionPicker = true;
        try
        {
            var previous = ActivityUi.ProjectPicker.ItemsSource as ProjectOption[];
            if (previous is null || !previous.SequenceEqual(projects)) ActivityUi.ProjectPicker.ItemsSource = projects.ToArray();
            var items = (ProjectOption[])ActivityUi.ProjectPicker.ItemsSource;
            ActivityUi.ProjectPicker.SelectedItem = items.FirstOrDefault(p => p.Reference == preferredProject) ?? items[0];
            UpdateSessionPicker(state);
        }
        finally { updatingSessionPicker = false; }

        SyncActivityScopeVisibility();
        if (ActivityUi.SessionPicker.SelectedItem is SessionOption session && session.Reference != "*" && session.Reference != actual &&
            state.WatchProcess && state.Active is not null && !state.Stopping && !closing)
            _ = RequestSession(state, session);
        else if (renderContent && IsSingleChatSelected())
            RenderInteractions();
    }

    private void UpdateSessionPicker(ProviderState state)
    {
        var projItem = ActivityUi.ProjectPicker.SelectedItem as ProjectOption;
        var project = projItem?.Reference ?? "*";
        state.SelectedProject = project;
        var scoped = project == "*" ? state.AvailableSessions :
            state.AvailableSessions.Where(s => s.ProjectReference == project).ToArray();
        var allLabel = project == "*"
            ? $"Todos los chats ({scoped.Length})"
            : $"Todos los chats de «{projItem?.RawName ?? "este proyecto"}» ({scoped.Length})";
        var options = new SessionOption[scoped.Length + 1];
        options[0] = new SessionOption("*", allLabel, null, false, project);
        Array.Copy(scoped, 0, options, 1, scoped.Length);

        var previous = ActivityUi.SessionPicker.ItemsSource as SessionOption[];
        if (previous is null || !previous.SequenceEqual(options)) ActivityUi.SessionPicker.ItemsSource = options;
        var visible = (SessionOption[])ActivityUi.SessionPicker.ItemsSource;
        var preferred = state.SelectedChatFilter;
        ActivityUi.SessionPicker.SelectedItem = visible.FirstOrDefault(s => s.Reference == preferred) ?? visible[0];
        state.SelectedChatFilter = (ActivityUi.SessionPicker.SelectedItem as SessionOption)?.Reference ?? "*";
    }

    private async void SelectProject(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            if (updatingSessionPicker || ActivityUi.SessionPicker is null) return;
            var state = Current;
            state.ModelEffortPager.Reset();
            hierarchySelections[activeProvider].ResetAll();

            updatingSessionPicker = true;
            try { UpdateSessionPicker(state); }
            finally { updatingSessionPicker = false; }

            if (ActivityUi.SessionPicker.SelectedItem is not SessionOption session || session.Reference == "*")
            {
                state.PendingSession = null;
                ShowAggregateSelection(AggregateUi.IsVisible);
                return;
            }

            SyncActivityScopeVisibility();
            if (NeedsSession(state, session))
                await RequestSession(state, session);
            else
            {
                state.PendingSession = null;
                RenderInteractions();
            }
        }
        catch (Exception error)
        {
            App.LogCrash("SelectProject", error);
            NotifyRecoverableError(error);
        }
    }

    private async void SelectSession(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            var state = Current;
            if (updatingSessionPicker || ActivityUi.SessionPicker.SelectedItem is not SessionOption session) return;
            state.SelectedChatFilter = session.Reference;
            state.PromptsPager.Reset();
            state.ToolsPager.Reset();
            state.RequestsPager.Reset();
            state.SessionCompPager.Reset();
            state.PromptDetailOpen = false;
            if (session.Reference == "*")
            {
                state.PendingSession = null;
                SetChatStatus(null);
                ShowAggregateSelection(AggregateUi.IsVisible);
                return;
            }

            SyncActivityScopeVisibility();
            if (NeedsSession(state, session))
                await RequestSession(state, session);
            else
                RenderInteractions();
        }
        catch (Exception error)
        {
            App.LogCrash("SelectSession", error);
            NotifyRecoverableError(error);
        }
    }

    private static bool NeedsSession(ProviderState state, SessionOption session) =>
        state.PendingSession is { } pending ? pending != session.Reference
            : state.CurrentInteractions.Text("selectedSession") != session.Reference;

    private async Task RequestSession(ProviderState state, SessionOption session)
    {
        if (!state.WatchProcess || state.Stopping || state.Active is not { } process) return;
        var previousSelectionId = state.SessionSelectionId;
        var selectionId = (++sessionSelectionSequence).ToString(CultureInfo.InvariantCulture);
        state.SessionSelectionId = selectionId;
        state.PendingSession = session.Reference;
        state.TurnDetail = default;
        state.TurnDetailRequest = null;
        state.TurnDetailError = null;
        SetChatStatus("Cargando chat…");
        ChatUi.InteractionCoverage.Text = "";
        ChatUi.InteractionsGrid.ItemsSource = null;
        ChatUi.SessionQuotaCard.Visibility = Visibility.Collapsed;
        RenderSessionComparison();
        try
        {
            await SendMonitorCommandAsync(state, process, $"session {session.Reference} {selectionId}");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            if (state.SessionSelectionId != selectionId) return;
            state.SessionSelectionId = previousSelectionId;
            state.PendingSession = null;
            RenderInteractions();
            SetChatStatus("No se pudo abrir el chat. Volvé a seleccionarlo.");
            SetProviderStatus(state, "Error al abrir chat", ProviderStatusLevel.Warning);
        }
    }

    private void SetChatStatus(string? message)
    {
        ActivityUi.ChatState.Text = message ?? "";
        ActivityUi.ChatState.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private string? SelectedChatQuotaPool()
    {
        if (Current.Kind == ProviderKind.Codex) return null;
        if (Current.Kind == ProviderKind.ClaudeCode) return "claude";
        var selected = ChatUi.ChatQuotaPoolPicker.SelectedIndex == 1 ? "claude_gpt" : "gemini";
        return Current.QuotaFor(selected).Any ? selected : Current.PrimaryQuotaPool;
    }

    private void ChangeChatQuotaPool(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSessionPicker || ChatUi.InteractionsGrid is null || Current.PendingSession is not null) return;
        Current.SelectedChatBlock = null;
        Current.PromptDetailOpen = false;
        FilterInteractions(sender, e);
    }

    private static IEnumerable<string> ChatTurnPools(JsonElement turn)
    {
        var measured = turn.Rows("quota").Select(q => q.Text("pool")).OfType<string>().Distinct().ToArray();
        if (measured.Length > 0) return measured;
        return turn.Rows("configuredModels").Where(m => m.ValueKind == JsonValueKind.String)
            .Select(m => m.GetString()!).Select(model =>
                model.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ? "gemini" :
                model.Contains("Claude", StringComparison.OrdinalIgnoreCase) ||
                model.Contains("GPT", StringComparison.OrdinalIgnoreCase) ? "claude_gpt" : null)
            .OfType<string>().Distinct();
    }
}

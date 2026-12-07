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
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private string? projectBeforeSingleChat;
    private double scrollOffsetBeforeSingleChat;
    private bool explorerPaneCollapsed;
    private Dictionary<string, Action<bool>> explorerChatHighlighters = new(StringComparer.Ordinal);

    private void ToggleExplorerPane(object sender, RoutedEventArgs e)
    {
        explorerPaneCollapsed = !explorerPaneCollapsed;
        ActivityUi.ExplorerPane.Visibility = VisibleWhen(!explorerPaneCollapsed);
        ActivityUi.ExplorerColumn.Width = explorerPaneCollapsed ? new GridLength(0) : new GridLength(262);
        ActivityUi.ExpandExplorerBtn.Visibility = VisibleWhen(explorerPaneCollapsed);
        _ = Dispatcher.InvokeAsync(RedrawActiveCharts, DispatcherPriority.Loaded);
    }

    private void SearchExplorer(object sender, TextChangedEventArgs e)
    {
        Current.ExplorerSearch = ActivityUi.ExplorerSearchBox.Text ?? "";
        RenderActivityScopeTree(Current);
    }

    private void RenderActivityScopeTree(ProviderState state)
    {
        if (ActivityUi?.ExplorerTreePanel is null || state.Kind != activeProvider) return;
        explorerChatHighlighters = ActivityScopeTreeRenderer.Render(
            ActivityUi.ExplorerTreePanel,
            state.AvailableProjects,
            state.AvailableSessions,
            state.SelectedProject,
            state.SelectedChatFilter,
            state.ExpandedProjects,
            state.ExplorerSearch,
            onSelectProject: SelectProjectFromExplorer,
            onToggleProjectExpand: projRef =>
            {
                if (!state.ExpandedProjects.Add(projRef))
                    state.ExpandedProjects.Remove(projRef);
                RenderActivityScopeTree(state);
            },
            onSelectChat: OpenChatFromExplorer);
    }

    private void HighlightExplorerChat(string? sessionRef, bool on)
    {
        if (sessionRef is not null && explorerChatHighlighters.TryGetValue(sessionRef, out var setHighlight))
            setHighlight(on);
    }

    private ProjectOption? ActiveProjectOption(ProviderState? state = null)
    {
        var s = state ?? Current;
        return s.AvailableProjects.FirstOrDefault(p => p.Reference == s.SelectedProject);
    }

    private SessionOption? ActiveSessionOption(ProviderState? state = null)
    {
        var s = state ?? Current;
        if (string.IsNullOrEmpty(s.SelectedChatFilter) || s.SelectedChatFilter == "*") return null;
        return s.AvailableSessions.FirstOrDefault(item => item.Reference == s.SelectedChatFilter);
    }

    private string? SelectedProjectFilter()
    {
        var state = Current;
        if (string.IsNullOrEmpty(state.SelectedProject) || state.SelectedProject == "*") return null;
        if (state.SelectedProject == "") return "Sin proyecto";
        var proj = ActiveProjectOption(state);
        return proj?.RawName ?? proj?.Label ?? state.SelectedProject;
    }

    private bool IsSingleChatSelected() => ActiveSessionOption(Current) is not null;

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
        CloseInteractionDetail(this, new RoutedEventArgs());
        ChatUi.SessionQuotaCard.Visibility = Visibility.Collapsed;
        ChatUi.SessionComparisonCard.Visibility = Visibility.Collapsed;
        ChatUi.SessionComparisonEmpty.Visibility = Visibility.Collapsed;
        RenderActivityScopeTree(Current);
        SetChatStatus("Buscando chats…");
    }

    private void ClearProjectScope(object sender, RoutedEventArgs e) => SelectProjectFromExplorer("*");

    private void SelectProjectFromExplorer(string projectRef)
    {
        var state = Current;
        var normalized = string.IsNullOrEmpty(projectRef) ? "" : projectRef;
        if (state.SelectedProject == normalized && state.SelectedChatFilter == "*") return;
        CloseInteractionDetail(this, new RoutedEventArgs());
        state.SelectedProject = normalized;
        state.SelectedChatFilter = "*";
        state.SelectedChatBlock = null;
        state.PendingSession = null;
        state.ModelEffortPager.Reset();
        if (normalized != "*")
            state.ExpandedProjects.Add(normalized);
        var sel = hierarchySelections[activeProvider];
        sel.PromptPager.Reset();
        SetChatStatus(null);
        RenderActivityScopeTree(state);
        ShowAggregateSelection(AggregateUi.IsVisible);
        ActivityUi.ActivityScroll.ScrollToTop();
    }

    private void BackToAllChats(object sender, RoutedEventArgs e)
    {
        CloseInteractionDetail(sender, e);
        var state = Current;
        var restoreProject = projectBeforeSingleChat ?? state.SelectedProject;
        var restoreScroll = scrollOffsetBeforeSingleChat;
        projectBeforeSingleChat = null;
        scrollOffsetBeforeSingleChat = 0;

        state.SelectedProject = restoreProject;
        state.SelectedChatFilter = "*";
        state.SelectedChatBlock = null;
        state.PendingSession = null;
        state.PromptsPager.Reset();
        state.ToolsPager.Reset();
        state.RequestsPager.Reset();
        state.SessionCompPager.Reset();

        SetChatStatus(null);
        RenderActivityScopeTree(state);
        ShowAggregateSelection(AggregateUi.IsVisible);
        if (restoreScroll > 0)
            _ = Dispatcher.InvokeAsync(() => ActivityUi.ActivityScroll.ScrollToVerticalOffset(restoreScroll), DispatcherPriority.Loaded);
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
            CloseInteractionDetail(this, new RoutedEventArgs());
            var state = Current;
            var target = state.AvailableSessions.FirstOrDefault(s => s.Reference == sessionRef);
            if (target is null) return;
            if (!IsSingleChatSelected())
            {
                projectBeforeSingleChat = state.SelectedProject;
                scrollOffsetBeforeSingleChat = ActivityUi.ActivityScroll.VerticalOffset;
            }
            state.SelectedChatFilter = sessionRef;
            if (!string.IsNullOrEmpty(target.ProjectReference) && state.AvailableProjects.Any(p => p.Reference == target.ProjectReference))
            {
                state.SelectedProject = target.ProjectReference;
                state.ExpandedProjects.Add(target.ProjectReference);
            }
            state.SelectedChatBlock = null;
            state.PromptsPager.Reset();
            state.ToolsPager.Reset();
            state.RequestsPager.Reset();
            state.PromptDetailOpen = false;

            SyncActivityScopeVisibility();
            RenderActivityScopeTree(state);
            ActivityUi.ActivityScroll.ScrollToTop();
            if (NeedsSession(state, target))
                await RequestSession(state, target);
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
        var projLabel = SelectedProjectFilter();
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
        if (AggregateUi?.ProjectScopeBreadcrumb is not null)
        {
            var hasProj = !string.IsNullOrWhiteSpace(projLabel);
            AggregateUi.GeneralScopeHeader.Visibility = VisibleWhen(!hasProj);
            AggregateUi.ProjectScopeBreadcrumb.Visibility = VisibleWhen(hasProj);
            AggregateUi.ActiveProjectScopeLabel.Text = projLabel ?? "";
        }
        if (singleChat && ChatUi?.ChatBreadcrumbTitle is not null && ActiveSessionOption(Current) is { } activeSession)
        {
            ChatUi.ChatBreadcrumbTitle.Text = activeSession.Label;
            var hasProj = !string.IsNullOrWhiteSpace(projLabel);
            ChatUi.ChatBreadcrumbProject.Text = projLabel ?? "";
            ChatUi.ChatBreadcrumbProjectBtn.Visibility = VisibleWhen(hasProj);
            ChatUi.ChatBreadcrumbSep.Visibility = VisibleWhen(hasProj);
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
        if (ungrouped > 0)
            projects.Add(new ProjectOption("", staleCatalog ? $"Proyecto pendiente ({ungrouped})" : $"Sin proyecto ({ungrouped})", "Sin proyecto"));

        state.AvailableProjects = projects.ToArray();
        if (!state.AvailableProjects.Any(p => p.Reference == state.SelectedProject))
            state.SelectedProject = "*";
        if (state.SelectedChatFilter != "*" && !state.AvailableSessions.Any(s => s.Reference == state.SelectedChatFilter))
            state.SelectedChatFilter = "*";

        SyncActivityScopeVisibility();
        if (state.Kind == activeProvider)
        {
            if (ActivityUi.ExplorerSearchBox is not null && ActivityUi.ExplorerSearchBox.Text != state.ExplorerSearch)
                ActivityUi.ExplorerSearchBox.Text = state.ExplorerSearch;
            RenderActivityScopeTree(state);
        }
        if (ActiveSessionOption(state) is { } session && session.Reference != actual &&
            state.WatchProcess && state.Active is not null && !state.Stopping && !closing)
            _ = RequestSession(state, session);
        else if (renderContent && IsSingleChatSelected())
            RenderInteractions();
        else if (renderContent && ActivityPanel.IsVisible && AggregateUi.IsVisible && state.CurrentAnalytics.ValueKind == JsonValueKind.Object)
            RenderUsageRanking();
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

    private void OpenChatParentProject(object sender, RoutedEventArgs e)
    {
        var projRef = Current.SelectedProject;
        projectBeforeSingleChat = null;
        scrollOffsetBeforeSingleChat = 0;
        SelectProjectFromExplorer(string.IsNullOrEmpty(projRef) ? "" : projRef);
    }

    private string? SelectedChatQuotaPool()
    {
        if (Current.Kind == ProviderKind.Codex) return null;
        if (Current.Kind == ProviderKind.ClaudeCode) return "claude";
        var selected = ChatUi.ChatQuotaPoolBox.SelectedIndex == 1 ? "claude_gpt" : "gemini";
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

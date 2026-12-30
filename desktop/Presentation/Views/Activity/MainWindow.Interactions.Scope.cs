using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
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
        return state.SelectedProject == "*" ? null : state.SelectedProject;
    }

    private string? SelectedProjectLabel() =>
        SelectedProjectFilter() is null ? null : ActiveProjectOption()?.DisplayName ?? "Sin proyecto";

    private bool IsSingleChatSelected() => ActiveSessionOption(Current) is not null;

    private void UpdateActivityChrome()
    {
        AgentNavigation.Select(activeProvider.Tag());
        SyncActivityScopeVisibility();
    }

    private void SyncWindowMode(ProviderState state)
    {
        if (state.Kind != activeProvider) return;
        var quota = HasCurrentSession ? ChatQuota() : ActivityWindowsFor(AggregatePool);

        if (!quota.Any) activityWindowScale = "api";
        else if (activityWindowScale == "5h" && !quota.HasFiveHours) activityWindowScale = "week";
        else if (activityWindowScale == "week" && !quota.HasWeekly) activityWindowScale = "5h";
        else if (activityWindowScale == "api" || !pickedActivityWindow)
            activityWindowScale = quota.HasFiveHours && state.AccountBalance?.FromClaudeDesktop != true ? "5h" : "week";

        SyncAggregatePool();
        UpdateActivityHeadings();
    }

    private void ClearProviderView()
    {
        ChatUi.InteractionsGrid.ItemsSource = null;
        CloseInteractionDetail(this, new RoutedEventArgs());
        ChatUi.ChatContent.Visibility = Visibility.Collapsed;
        ClearChatSummary();
        RenderActivityScopeTree(Current);
        SetChatStatus("Buscando chats…");
    }

    private void SelectProjectFromExplorer(string projectRef)
    {
        var state = Current;
        var normalized = string.IsNullOrEmpty(projectRef) ? "" : projectRef;
        if (state.SelectedProject == normalized && state.SelectedChatFilter == "*")
        {
            if (hierarchySelections[activeProvider].Timeline) ToggleChatTimeline();
            return;
        }
        RememberLocation();
        CloseInteractionDetail(this, new RoutedEventArgs());
        var source = state.SelectedChatBlock;
        state.SelectedProject = normalized;
        state.SelectedChatFilter = "*";
        state.SelectedChatBlock = null;
        state.PendingSession = null;
        if (normalized != "*")
            state.ExpandedProjects.Add(normalized);
        var sel = hierarchySelections[activeProvider];
        if (source is not null)
        {
            SetWindowKey(sel, source);
            sel.FollowCurrent = source.IsCurrent;
        }
        SetChatStatus(null);
        RenderActivityScopeTree(state);
        RenderActivityContent();
        ActivityUi.ActivityScroll.ScrollToTop();
    }

    private async void OpenChatFromExplorer(string sessionRef, string? requestedPool = null, string? promptKey = null,
        bool selectLatest = false)
    {
        try
        {
            var state = Current;
            var target = state.AvailableSessions.FirstOrDefault(s => s.Reference == sessionRef);
            if (target is null)
            {
                SetChatStatus("Este chat no figura en el historial local. Consultá el uso para actualizar la lista.");
                return;
            }
            if (state.SelectedChatFilter == sessionRef && HasCurrentSession && promptKey is null &&
                (!selectLatest || state.SelectLatestChatWindow)) return;
            CloseInteractionDetail(this, new RoutedEventArgs());
            var fromTimeline = hierarchySelections[activeProvider].Timeline;
            // Tree and search results identify only a chat. Rows and prompt links belong to a specific period.
            var source = selectLatest ? null : CurrentActivityWindow();
            RememberLocation();
            var previousPool = AggregatePool;
            var wasUpdating = updatingSessionPicker;
            updatingSessionPicker = true;
            try
            {
                interactionSortColumn = nameof(InteractionRow.At);
                interactionSortDirection = System.ComponentModel.ListSortDirection.Descending;
                ChatUi.CloseSearch();
                searchDebounce.Stop();
                if (state.Kind == ProviderKind.Antigravity && requestedPool is not null)
                    SelectAggregatePool(requestedPool);
            }
            finally { updatingSessionPicker = wasUpdating; }
            state.SelectedChatFilter = sessionRef;
            if (state.AvailableProjects.Any(p => p.Reference == target.ProjectReference))
            {
                state.SelectedProject = target.ProjectReference;
                state.ExpandedProjects.Add(target.ProjectReference);
            }
            state.SelectedChatBlock = previousPool == AggregatePool ? source : null;
            state.SelectLatestChatWindow = state.SelectedChatBlock is null;
            state.PromptsPager.Reset();
            state.ToolsPager.Reset();
            state.RequestsPager.Reset();
            state.PromptDetailOpen = false;
            // The timeline and direct prompt links cover the whole window even if
            // the user left a skill filter in the directory.
            if (fromTimeline || promptKey is not null)
                hierarchySelections[activeProvider].Directory.SetSkill(null);
            if (promptKey is not null)
                Journey.OpenPrompt = new(state.AccountScope, sessionRef, AggregatePool, state.SelectedChatBlock?.Key, promptKey);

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
            NotifyRecoverableError();
        }
    }

    private void SyncActivityScopeVisibility()
    {
        UpdateActivityPath();
        var singleChat = IsSingleChatSelected();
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
    }

    private void ToggleChatHistory(object sender, RoutedEventArgs e)
    {
        var selection = hierarchySelections[activeProvider];
        if (Current.SelectedChatBlock is { } period)
        {
            selection.HistoryOrigin = period;
            Current.SelectedChatBlock = null;
            Current.SelectLatestChatWindow = false;
        }
        else
        {
            Current.SelectedChatBlock = selection.HistoryOrigin;
            Current.SelectLatestChatWindow = selection.HistoryOrigin is null;
        }
        Current.PromptsPager.Reset();
        selection.Directory.Reset();
        RenderInteractions();
        ActivityUi.ActivityScroll.ScrollToTop();
    }

    private void StoreInteractionIndex(ProviderState state, JsonElement details, long revision, DateTimeOffset? through)
    {
        if (state.SessionSelectionId != details.Text("selectionId")) return;
        state.PendingSession = null;
        state.ChatRevision = revision;
        state.TurnDetailError = null;
        state.InteractionsThrough = through;
        if (!state.CurrentInteractions.Equals(details))
        {
            state.CurrentInteractions = details;
            UpdateActivityCatalog(state, details);
        }
        if (state.Kind == activeProvider) RenderInteractionIndex(state);
    }

    // The overview can read all providers, including the ones not on screen.
    private static void UpdateActivityCatalog(ProviderState state, JsonElement details)
    {
        var catalog = details.Rows("projects").Select(p => new
        {
            Id = p.Text("reference") ?? "", Name = p.Text("name") ?? "",
            Local = p.Get("local").ValueKind == JsonValueKind.True,
            Missing = p.Get("folderMissing").ValueKind == JsonValueKind.True
        }).Where(p => p.Id.Length > 0 && p.Name.Length > 0).DistinctBy(p => p.Id).ToArray();
        var projectIds = details.Get("projects").ValueKind == JsonValueKind.Array
            ? catalog.Select(p => p.Id).ToHashSet(StringComparer.Ordinal) : null;
        state.AvailableSessions = details.Rows("sessions").Select(session =>
        {
            var fallback = session.Date("startedAt") is { } started ? $"Chat · {LocalTime(started)}" : "Chat local";
            var title = session.Text("title");
            var label = !string.IsNullOrEmpty(title) ? title : fallback;
            var project = session.Text("projectReference") ?? "";
            if (projectIds is not null && !projectIds.Contains(project)) project = "";
            return new SessionOption(session.Text("reference") ?? "", label, session.Date("updatedAt") ?? session.Date("startedAt"),
                session.Get("partial").ValueKind == JsonValueKind.True,
                project, session.Get("recentlyActive").ValueKind == JsonValueKind.True);
        }).OrderByDescending(session => session.UpdatedAt).ThenBy(session => session.Label, TextOrder).ToArray();

        var countsByProject = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in state.AvailableSessions)
            countsByProject[s.ProjectReference] = countsByProject.GetValueOrDefault(s.ProjectReference) + 1;

        var projects = new List<ProjectOption> { new("*", $"Todos los proyectos ({state.AvailableSessions.Length})", null) };
        var visible = catalog.Where(p => !p.Missing || countsByProject.ContainsKey(p.Id)).ToArray();
        var labels = visible.GroupBy(p => (p.Name.ToUpperInvariant(), p.Missing))
            .Where(g => g.Count() > 1).SelectMany(g => g.OrderBy(p => p.Id, StringComparer.Ordinal)
            .Select((p, index) => (p.Id, Name: $"{p.Name} · {index + 1}")))
            .ToDictionary(p => p.Id, p => p.Name);
        foreach (var project in visible)
        {
            var name = labels.GetValueOrDefault(project.Id, project.Name);
            var local = project.Local ? " · local" : "";
            var count = countsByProject.GetValueOrDefault(project.Id);
            projects.Add(new ProjectOption(project.Id, $"{name}{local} ({count})", name, project.Missing));
        }
        var ungrouped = countsByProject.GetValueOrDefault("");
        var staleCatalog = details.Get("projectCatalogStale").ValueKind == JsonValueKind.True;
        if (projectIds is not null && !staleCatalog && !visible.Any(p => p.Missing))
            state.ExpandedProjects.Remove(ActivityScopeTreeRenderer.HistoryKey);
        if (ungrouped > 0)
            projects.Add(new ProjectOption("", staleCatalog ? $"Proyecto pendiente ({ungrouped})" : $"Sin proyecto ({ungrouped})", "Sin proyecto"));

        state.AvailableProjects = projects.ToArray();
    }

    private void RenderInteractionIndex(ProviderState state, bool renderContent = true)
    {
        var details = state.CurrentInteractions;
        if (details.ValueKind != JsonValueKind.Object) return;
        var actual = details.Text("selectedSession");
        if (!state.AvailableProjects.Any(p => p.Reference == state.SelectedProject))
            state.SelectedProject = "*";
        if (state.SelectedChatFilter != "*" && !state.AvailableSessions.Any(s => s.Reference == state.SelectedChatFilter))
        {
            state.SelectedChatFilter = "*";
            state.SelectedChatBlock = null;
            ForgetActivityContext(state.Kind);
        }
        if (ActiveSessionOption(state) is { } openChat && state.SelectedProject != openChat.ProjectReference &&
            state.AvailableProjects.Any(p => p.Reference == openChat.ProjectReference))
        {
            state.SelectedProject = openChat.ProjectReference;
            state.ExpandedProjects.Add(openChat.ProjectReference);
        }

        SyncActivityScopeVisibility();
        RenderActivityScopeTree(state);
        if (ActiveSessionOption(state) is { } session && session.Reference != actual &&
            state.WatchProcess && state.Active is not null && !state.Stopping && !closing)
            _ = RequestSession(state, session);
        else if (renderContent && IsSingleChatSelected())
            RenderInteractions();
        else if (renderContent && ActivityPanel.IsVisible && AggregateUi.IsVisible && state.CurrentAnalytics.ValueKind == JsonValueKind.Object)
        {
            RenderActivityDirectory();
        }
    }

    private static bool NeedsSession(ProviderState state, SessionOption session) =>
        state.PendingSession is { } pending ? pending != session.Reference
            : state.CurrentInteractions.Text("selectedSession") != session.Reference;

    private async Task RequestSession(ProviderState state, SessionOption session)
    {
        if (!state.WatchProcess || state.Stopping || state.Active is not { } process)
        {
            if (state.Kind == activeProvider)
            {
                Journey.OpenPrompt = null;
                RenderInteractions();
                SetChatStatus("Reanudá el monitor para cargar este chat.");
            }
            return;
        }
        var previousSelectionId = state.SessionSelectionId;
        var selectionId = (++sessionSelectionSequence).ToString(CultureInfo.InvariantCulture);
        state.SessionSelectionId = selectionId;
        state.PendingSession = session.Reference;
        state.TurnDetail = default;
        state.TurnDetailRequest = null;
        state.TurnDetailError = null;
        if (state.Kind == activeProvider) RenderInteractions();
        try
        {
            await SendMonitorCommandAsync(state, process, $"session {session.Reference} {selectionId}");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            if (state.SessionSelectionId != selectionId) return;
            state.SessionSelectionId = previousSelectionId;
            state.PendingSession = null;
            if (state.Kind != activeProvider || state.SelectedChatFilter != session.Reference) return;
            Journey.OpenPrompt = null;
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

    private ChatPoolOptions chatPools;

    private string? SelectedChatQuotaPool() => activeProvider == ProviderKind.Antigravity && HasCurrentSession
        ? chatPools.Resolve(selectedAggregatePool, AggregatePool) : AggregatePool;

    private QuotaAvailability ChatQuota()
    {
        var pool = SelectedChatQuotaPool();
        var live = ActivityWindowsFor(pool);
        return activeProvider == ProviderKind.Antigravity && HasCurrentSession
            ? InteractionAnalyticsService.ChatWindows(Current.CurrentInteractions, pool, live) : live;
    }

}

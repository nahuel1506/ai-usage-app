using System.Text.Json;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Views.Activity;

namespace QuotaLab;

public partial class MainWindow
{
    // History holds only references, filters and UI state. Resolve them against the current account on return.
    private sealed record PromptLocation(string Session, string Search,
        string Sort, ListSortDirection Direction, int Page);
    private sealed record RequestedPrompt(string? Account, string Session, string? Pool, string? Period, string Key);
    private sealed record ActivityLocation(
        string? Account, string Project, string Chat, ChatBlockSelection? Window, bool Latest,
        string? Pool, string Mode, bool PickedMode,
        double Scroll, HierarchySelectionState List, PromptLocation? Prompts);
    private sealed class ActivityJourney
    {
        public List<ActivityLocation> Back { get; } = [];
        public List<ActivityLocation> Forward { get; } = [];
        public PromptLocation? RestorePrompts { get; set; }
        public RequestedPrompt? OpenPrompt { get; set; }
    }

    private readonly Dictionary<ProviderKind, ActivityJourney> activityJourneys = new();
    private readonly Dictionary<ProviderKind, ChatBlockSelection> activityWindows = new();
    private ActivityJourney Journey
    {
        get
        {
            if (!activityJourneys.TryGetValue(activeProvider, out var journey))
                activityJourneys[activeProvider] = journey = new();
            return journey;
        }
    }

    private void ForgetActivityContext(ProviderKind provider)
    {
        activityJourneys.Remove(provider);
        activityWindows.Remove(provider);
    }

    private ActivityLocation CaptureLocation()
    {
        var state = Current;
        var prompts = IsSingleChatSelected() ? Journey.RestorePrompts ?? new PromptLocation(
            state.SelectedChatFilter, ChatUi.SearchBox.Text,
            interactionSortColumn, interactionSortDirection, state.PromptsPager.Page) : null;
        return new(state.AccountScope, state.SelectedProject, state.SelectedChatFilter,
            state.SelectedChatBlock, state.SelectLatestChatWindow, selectedAggregatePool,
            activityWindowScale, pickedActivityWindow,
            ActivityUi.ActivityScroll.VerticalOffset, hierarchySelections[activeProvider], prompts);
    }

    private void RememberLocation()
    {
        var journey = Journey;
        var location = CaptureLocation();
        journey.Back.Add(location);
        if (journey.Back.Count > 32) journey.Back.RemoveAt(0);
        journey.Forward.Clear();
        journey.RestorePrompts = null;
        var list = location.List;
        var next = new HierarchySelectionState
        {
            WeekKey = list.WeekKey, BlockKey = list.BlockKey, FollowCurrent = list.FollowCurrent,
        };
        next.Directory.SetSkill(list.Directory.SelectedSkill);
        hierarchySelections[activeProvider] = next;
    }

    private void NavigateHistory(bool forward)
    {
        var state = Current;
        var journey = Journey;
        var from = forward ? journey.Forward : journey.Back;
        var to = forward ? journey.Back : journey.Forward;
        while (from.Count > 0)
        {
            var place = from[^1];
            from.RemoveAt(from.Count - 1);
            if (place.Account != state.AccountScope) continue;
            var chat = place.Chat == "*" ? null : state.AvailableSessions.FirstOrDefault(c => c.Reference == place.Chat);
            if (place.Chat != "*" && chat is null) continue;
            var project = chat?.ProjectReference ?? place.Project;
            if (project != "*" && !state.AvailableProjects.Any(p => p.Reference == project)) continue;
            CloseInteractionDetail(this, new RoutedEventArgs());
            to.Add(CaptureLocation());
            RestoreLocation(place, project, chat);
            return;
        }
        if (!forward && SelectedProjectFilter() is not null) NavigateUp();
        else UpdateActivityPath();
    }

    private void RestoreLocation(ActivityLocation place, string project, SessionOption? chat)
    {
        var state = Current;
        // Detach the outgoing list before changing the pool, which resets window state.
        hierarchySelections[activeProvider] = place.List;
        if (activeProvider == ProviderKind.Antigravity) selectedAggregatePool = place.Pool;
        Journey.RestorePrompts = place.Prompts;
        state.SelectedProject = project;
        state.SelectedChatFilter = place.Chat;
        state.SelectedChatBlock = place.Window;
        state.SelectLatestChatWindow = place.Latest;
        if (chat is null) state.PendingSession = null;
        activityWindowScale = place.Mode;
        pickedActivityWindow = place.PickedMode;
        if (place.Prompts is { } filters)
        {
            if (filters.Search.Length == 0) ChatUi.CloseSearch();
            else ChatUi.SearchBox.Text = filters.Search;
            interactionSortColumn = filters.Sort;
            interactionSortDirection = filters.Direction;
            searchDebounce.Stop();
        }
        state.ToolsPager.Reset();
        state.RequestsPager.Reset();
        SetChatStatus(null);
        RenderActivityScopeTree(state, reveal: true);
        SyncActivityScopeVisibility();
        if (chat is not null && NeedsSession(state, chat)) _ = RequestSession(state, chat);
        else RenderActivityContent();
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (Current == state && state.SelectedChatFilter == place.Chat && state.SelectedProject == project &&
                activePage == "activity") ActivityUi.ActivityScroll.ScrollToVerticalOffset(place.Scroll);
        }, DispatcherPriority.Loaded);
    }

    private void NavigateUp()
    {
        if (IsSingleChatSelected()) SelectProjectFromExplorer(Current.SelectedProject);
        else if (SelectedProjectFilter() is not null) SelectProjectFromExplorer("*");
    }

    private void UpdateActivityPath()
    {
        var view = ActivityUi;
        var project = SelectedProjectFilter();
        var chat = ActiveSessionOption();
        var canGoUp = chat is not null || project is not null;
        view.NavBack.IsEnabled = Journey.Back.Count > 0 || canGoUp;
        view.NavForward.IsEnabled = Journey.Forward.Count > 0;
        view.NavUp.IsEnabled = canGoUp;
        view.NavUp.Visibility = VisibleWhen(canGoUp);
        view.HistoryControls.Visibility = VisibleWhen(view.NavBack.IsEnabled || view.NavForward.IsEnabled);
        UpdateActivityHeadings();
        view.PathProject.Text = SelectedProjectLabel() ?? "Sin proyecto";
        TitleBarUi.LocationPage.Text = activePage switch { "activity" => "Chats", "benchmarks" => "Benchmarks", _ => "Resumen" };
        TitleBarUi.LocationScope.Text = activePage != "activity" ? ""
            : chat is not null ? $"  /  {view.PathProject.Text}  /  {chat.Label}"
            : "  /  " + (project is null ? "Todos los proyectos" : view.PathProject.Text) +
                (hierarchySelections[activeProvider].Timeline ? "  /  Actividad" : "");
    }

    private void RenderActivityContent()
    {
        SyncActivityScopeVisibility();
        if (IsSingleChatSelected())
        {
            RenderInteractions();
            return;
        }
        chatPeriodIndex = null;
        SyncWindowMode(Current);
        RenderChatDirectoryPage();
    }

    private static void SetWindowKey(HierarchySelectionState selection, ChatBlockSelection window)
    {
        if (window.Minutes == 10080) selection.WeekKey = window.Key;
        else selection.BlockKey = window.Key;
    }

    private ChatBlockSelection? CurrentActivityWindow()
    {
        if (!activityWindows.TryGetValue(activeProvider, out var window) || ActivityWindowMinutes != window.Minutes)
            return null;
        var selection = hierarchySelections[activeProvider];
        return window.Key == (window.Minutes == 300 ? selection.BlockKey : selection.WeekKey) ? window : null;
    }

    private void OpenActivityWindow(ChatBlockSelection source)
    {
        activityWindowScale = source.Minutes == 300 ? "5h" : "week";
        pickedActivityWindow = true;
        var selection = hierarchySelections[activeProvider];
        SetWindowKey(selection, source);
        var skill = selection.Directory.SelectedSkill;
        selection.ChangeWindow(source.IsCurrent);
        if (IsSingleChatSelected())
        {
            Current.SelectedChatBlock = source;
            Current.SelectLatestChatWindow = false;
            Current.PromptsPager.Reset();
        }
        if (IsSingleChatSelected()) RenderInteractions();
        else
        {
            selection.Directory.SetSkill(skill);
            RenderActivityDirectory();
        }
        ActivityUi.ActivityScroll.ScrollToTop();
    }

    private static IEnumerable<JsonElement> ChatWindows(JsonElement history, int minutes, string? pool)
    {
        var windows = minutes == 10080 ? history.Rows("weeks") : history.Rows("blocks").Concat(history.Rows("current"));
        return windows.Where(w => pool is null || w.Text("pool") == pool);
    }

    // A week can contain many 5 h windows. Prefer the one containing the open prompt.
    private ChatBlockSelection? CorrespondingChatPeriod(int minutes, ChatBlockSelection? source)
    {
        if (source is not { Start: { } start, End: { } end }) return null;
        var inspected = Current.PromptDetailOpen ? activeModalPrompt?.Key : null;
        var match = ChatWindows(Current.CurrentInteractions.Get("sessionQuotaHistory"), minutes, SelectedChatQuotaPool())
            .Where(w => w.Date("startsAt") < end && w.Date("endsAt") > start)
            .OrderByDescending(w => inspected is not null && (minutes == 300 ? w.Get("short") : w)
                .Rows("turns").Any(t => t.Text("reference") == inspected))
            .ThenByDescending(w => w.Date("startsAt")).FirstOrDefault();
        return match.ValueKind == JsonValueKind.Object ? HierarchyRenderer.WindowSelection(match, minutes) : null;
    }
}

using System.Text.Json;
using System.Windows;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Views.Activity;

namespace QuotaLab;

public partial class MainWindow
{
    private ActivityTimelineController? chatTimeline;

    private void ToggleChatTimeline()
    {
        if (IsSingleChatSelected() || CurrentActivityWindow() is null) return;
        var selection = hierarchySelections[activeProvider];
        selection.Timeline = !selection.Timeline;
        RenderActivityContent();
        ActivityUi.ActivityScroll.ScrollToTop();
    }

    private void HideChatTimeline()
    {
        AggregateUi.TimelineHost.Visibility = Visibility.Collapsed;
        AggregateUi.TimelineHost.Content = null;
        chatTimeline = null;
    }

    private void ShowChatTimeline(JsonElement window, ChatBlockSelection period, HierarchySelectionState selection,
        string? projectFilter)
    {
        var pool = AggregatePool;
        var sample = Current.AccountBalance;
        var weekly = period.Minutes == 10080;
        var samePlan = window.Text("plan") is not { } plan || sample?.Quota.Text("plan") is not { } latest ||
            string.Equals(plan, latest, StringComparison.OrdinalIgnoreCase);
        var sameGroup = period.Pool is null || period.Pool == (pool ?? activeProvider.DefaultPool());
        var points = !period.CalendarWeek && sameGroup && samePlan && sample?.AccountScope is { Length: > 0 } &&
            period.End is { } end ? Current.Balances.Series(sample, pool, period.Minutes, end) : [];
        var timeline = ChatTimeline.Create(window, weekly, projectFilter, points);
        AggregateUi.LatestReadingNote.Visibility = Visibility.Collapsed;
        if (timeline is null)
        {
            HideChatTimeline();
            AggregateUi.UsageHierarchyEmpty.Text = "Faltan las fechas del período para mostrar la actividad.";
            AggregateUi.UsageHierarchyEmpty.Visibility = Visibility.Visible;
            return;
        }
        if (chatTimeline is null)
        {
            chatTimeline = new();
            AggregateUi.TimelineHost.Content = chatTimeline.View;
        }
        // Refresh the callback with the same scope as the rendered data.
        var state = Current;
        var account = state.AccountScope;
        chatTimeline.View.OpenRequested = (session, prompt) =>
        {
            if (activePage != "activity" || Current != state || state.AccountScope != account || AggregatePool != pool ||
                selection != hierarchySelections[activeProvider] || !selection.Timeline ||
                CurrentActivityWindow()?.Key != period.Key || IsSingleChatSelected()) return;
            OpenChatFromExplorer(session, pool, prompt);
        };
        var reset = period.IsCurrent ? window.Date("resetsAt") : period.End;
        chatTimeline.Show(timeline, selection, state.AvailableSessions,
            period.CalendarWeek ? null : reset, ActivityPeriod.FormatResetRange(window));
        AggregateUi.TimelineHost.Visibility = Visibility.Visible;
    }
}

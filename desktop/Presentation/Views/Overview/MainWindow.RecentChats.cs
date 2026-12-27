using System.Text.Json;
using System.Windows.Automation;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Views.Overview;

namespace QuotaLab;

public partial class MainWindow
{
    // The overview also refreshes on readings from other providers. Reuse the
    // selected account's projection until its report, session index or date changes.
    private sealed record RecentChatSource(ProviderKind Provider, string? Pool, string? Account, QuotaSample? Sample,
        JsonElement Analytics, SessionOption[] Sessions, bool Updated, DateTime Today, bool WeekExpired, bool ShortExpired);
    private RecentChatSource? recentChatSource;

    private void RefreshRecentChats(BalanceRow? row)
    {
        var host = OverviewUi.RecentChatsHost;
        if (row is null)
        {
            host.Content = null;
            recentChatSource = null;
            return;
        }
        var state = providers[row.Provider];
        var now = DateTimeOffset.Now;
        bool Expired(int minutes) => state.AccountBalance?.Window(minutes, row.Pool).Date("resetsAt") <= now;
        var source = new RecentChatSource(row.Provider, row.Pool, state.AccountScope, state.LatestSample,
            state.CurrentAnalytics, state.AvailableSessions, state.AnalyticsRevision == state.QuotaRevision,
            now.Date, Expired(10080), Expired(300));
        host.IsEnabled = !benchmarkSuiteRunning;
        if (source == recentChatSource) return;
        if (host.Content is not RecentChatsView view)
        {
            view = new RecentChatsView();
            view.OpenRequested += OpenRecentChat;
            host.Content = view;
        }
        view.Heading.Text = "Chats recientes de " + row.Name;
        AutomationProperties.SetName(view.AllChats, "Ver todos los chats de " + row.AccountLabel);
        view.DataContext = RecentChats.For(state, row.Pool, now);
        recentChatSource = source;
    }

    private void OpenRecentChat(string? session)
    {
        if (activePage != "overview" || benchmarkSuiteRunning || recentChatSource is not { } source ||
            SelectedOverviewBalance is not { } row || row.Provider != source.Provider || row.Pool != source.Pool ||
            OverviewUi.RecentChatsHost.Content is not RecentChatsView { DataContext: RecentChats chats }) return;
        var state = providers[row.Provider];
        if (!state.Detected || state.AccountScope != source.Account ||
            state.LatestSample is not null && state.AccountBalance is null) return;
        if (session is not null && (!chats.Rows.Any(r => r.Session == session) ||
            !state.AvailableSessions.Any(s => s.Reference == session))) return;
        OpenQuotaWindow(row.Provider, row.Pool, chats.Minutes ?? (row.Week.Measured ? 10080 : 300));
        if (session is not null) OpenChatFromExplorer(session, row.Pool);
    }
}

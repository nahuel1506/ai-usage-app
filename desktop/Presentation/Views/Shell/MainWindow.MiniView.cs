using System.Windows;
using System.Windows.Threading;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Views.Shell;

namespace QuotaLab;

public partial class MainWindow
{
    private MiniViewWindow? miniView;
    private MiniViewTarget? miniPinned;
    private readonly Dictionary<OverviewPool, MiniViewData> miniSnapshots = [];
    private DispatcherTimer? miniExpiry;
    private bool miniRefreshPending;

    private void OpenMiniView()
    {
        if (closing || SettingsOpen || miniView is not null) return;
        var groups = OverviewPools.Where(ShowOverviewGroup).ToArray();
        if (groups.Length == 0) return;
        var preferred = IsPlanVisible ? (planProvider, planPool)
            : activePage == "activity" ? (activeProvider, SelectedChatQuotaPool())
            : (selectedOverviewGroup?.Provider ?? activeProvider, selectedOverviewGroup?.Pool);
        var fallback = groups.FirstOrDefault(g => (g.Provider, g.Pool) == preferred)
            ?? groups.FirstOrDefault(g => g.Provider == preferred.Item1) ?? groups[0];

        var area = SystemParameters.WorkArea;
        var view = new MiniViewWindow { Icon = Icon, Pinned = miniPinned, Fallback = new(fallback.Provider, fallback.Pool) };
        view.Left = Math.Max(area.Left, area.Right - view.Width - 36);
        view.Top = Math.Max(area.Top, area.Bottom - view.Height - 36);
        miniView = view;
        miniExpiry = new DispatcherTimer(DispatcherPriority.Background);
        miniExpiry.Tick += (_, _) => RefreshMiniView();
        view.RestoreRequested += RestoreFromTray;
        view.PromptRequested += OpenMiniPrompt;
        view.Closed += (_, _) =>
        {
            miniPinned = view.Pinned;
            if (miniView != view) return;
            miniView = null;
            if (!closing && !Dispatcher.HasShutdownStarted) RestoreFromTray();
        };
        RefreshMiniView();
        view.Show();
        Hide(); // Preserve the current page, filters, scroll position and any draft.
    }

    private void DismissMiniView()
    {
        miniExpiry?.Stop();
        miniExpiry = null;
        miniSnapshots.Clear();
        var view = miniView;
        miniView = null;
        view?.Close();
    }

    // A single collector reading can change both quota and status. Project it once,
    // after all the updates for this dispatcher turn have been applied.
    private void QueueMiniViewRefresh(ProviderKind? provider = null)
    {
        if (miniView == null) return;
        // Any agent can become active. Only re-read its own chats on each collector message.
        if (provider == null) miniSnapshots.Clear();
        else foreach (var group in OverviewPools.Where(g => g.Provider == provider)) miniSnapshots.Remove(group);
        if (miniRefreshPending) return;
        miniRefreshPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            miniRefreshPending = false;
            RefreshMiniView();
        }, DispatcherPriority.Background);
    }

    private void RefreshMiniView()
    {
        if (miniView is not { } view || miniExpiry is not { } timer) return;
        timer.Stop();
        var now = DateTimeOffset.UtcNow;
        var accounts = OverviewPools.Where(ShowOverviewGroup).Select(group =>
        {
            var state = providers[group.Provider];
            if (!miniSnapshots.TryGetValue(group, out var data) || data.NextChange <= now || data.Account != state.AccountScope)
                miniSnapshots[group] = data = MiniViewData.For(state, group.Pool, group.Label, now);
            return data;
        }).ToArray();
        if (accounts.Length == 0)
        {
            RestoreFromTray();
            return;
        }
        view.Render(accounts, !benchmarkSuiteRunning && !closing);
        if (accounts.Min(data => data.NextChange) is not { } expiry) return;
        // A damaged saved timestamp must not overflow WPF's millisecond timer.
        timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp((expiry - now).TotalMilliseconds + 50, 50, int.MaxValue));
        timer.Start();
    }

    private void OpenMiniPrompt(MiniViewData data)
    {
        var state = providers[data.Provider];
        if (closing || benchmarkSuiteRunning || SettingsOpen || !ReferenceEquals(miniView?.DataContext, data) ||
            !state.Detected || data.Account != state.AccountScope || state.AccountBalance == null ||
            data.NextChange <= DateTimeOffset.UtcNow || state.AnalyticsRevision != state.QuotaRevision ||
            data.Minutes is not { } minutes || data.Prompt is not { CanOpen: true, PromptKey: { Length: > 0 } key } prompt ||
            !state.AvailableSessions.Any(s => s.Reference == prompt.Session))
        {
            RefreshMiniView();
            return;
        }
        RestoreFromTray();
        OpenQuotaWindow(data.Provider, data.Pool, minutes);
        OpenChatFromExplorer(prompt.Session, data.Pool, key);
    }
}

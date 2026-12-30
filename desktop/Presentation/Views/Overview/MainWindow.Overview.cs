using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Shape = System.Windows.Shapes.Shape;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Overview;
using QuotaLab.Presentation.Charts;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private sealed record OverviewPool(ProviderKind Provider, string? Pool, string Label);
    private static readonly OverviewPool[] OverviewPools =
    [
        new(ProviderKind.Codex, null, "Codex"),
        new(ProviderKind.Antigravity, "gemini", "Gemini"),
        new(ProviderKind.Antigravity, "claude_gpt", "Claude / GPT"),
        new(ProviderKind.ClaudeCode, "claude", "Claude Code"),
    ];

    private OverviewPool? selectedOverviewGroup;
    private readonly DispatcherTimer balanceExpiry = new(DispatcherPriority.Background);
    private bool refreshingAccounts;
    private BalanceHistoryController? shortHistoryController;
    private BalanceHistoryController? weekHistoryController;
    internal BalanceRow? SelectedOverviewBalance => (OverviewUi.AccountRows.SelectedItem as ListBoxItem)?.Content as BalanceRow;

    private void WireOverviewInteractions()
    {
        var view = OverviewUi;
        view.OpenQuotaDiagnostic.Click += (_, _) =>
        {
            if (SelectedOverviewBalance is { } row) OpenQuotaDiagnostic(row.Provider, row.Pool);
        };
        balanceExpiry.Tick += (_, _) => RefreshLiveBalances();
        IsVisibleChanged += (_, _) => RefreshLiveBalances();
        foreach (var group in OverviewPools)
            view.AccountRows.Items.Add(new ListBoxItem { Tag = group, Visibility = Visibility.Collapsed });
        view.AccountRows.SelectionChanged += (_, _) =>
        {
            if (refreshingAccounts) return;
            selectedOverviewGroup = (view.AccountRows.SelectedItem as ListBoxItem)?.Tag as OverviewPool;
            RefreshOverviewSelection();
            DrawVisibleCharts();
        };
        BalanceHistoryController Connect(BalanceHistoryView view, int minutes)
        {
            var panel = new BalanceHistoryController(view, minutes);
            panel.OpenPeriodRequested += () =>
            {
                if (selectedOverviewGroup is { } group) OpenQuotaWindow(group.Provider, group.Pool, minutes);
            };
            panel.CanOpenDrop = drop => FindOverviewDropWindow(drop) is not null;
            panel.OpenDropRequested += OpenOverviewDrop;
            return panel;
        }
        shortHistoryController = Connect(view.ShortHistory, 300);
        weekHistoryController = Connect(view.WeeklyHistory, 10080);
    }

    private void RefreshLiveBalances()
    {
        balanceExpiry.Stop();
        RefreshTrayTooltip();
        if (!IsVisible) return;
        if (AgentsOpen) RefreshSourceCards();
        if (activePage != "overview") return;
        if (IsPlanVisible) RenderSimulation();
        else RefreshOverview();
    }

    // One wakeup for the next reset or stale reading, even if the collector goes quiet.
    private void ScheduleBalanceExpiry()
    {
        balanceExpiry.Stop();
        if (!IsVisible || (activePage != "overview" && !AgentsOpen)) return;
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? next = null;
        foreach (var group in OverviewPools)
        {
            if (!AgentsOpen && IsPlanVisible && (group.Provider != planProvider || group.Pool != planPool)) continue;
            if (!ShowOverviewGroup(group)) continue;
            if (providers[group.Provider].NextBalanceExpiry(group.Pool, now) is { } expiry &&
                (next is null || expiry < next)) next = expiry;
        }
        if (next is not { } at) return;
        balanceExpiry.Interval = TimeSpan.FromMilliseconds(Math.Clamp((at - now).TotalMilliseconds + 50, 50, int.MaxValue));
        balanceExpiry.Start();
    }

    private bool ShowOverviewGroup(OverviewPool group)
    {
        var state = providers[group.Provider];
        var sample = state.AccountBalance;
        // A detected agent waiting for its first reading still needs a single entry.
        return state.Detected && (group.Provider != ProviderKind.Antigravity ||
            sample?.AvailableWindows(group.Pool).Any == true ||
            (group.Pool == "gemini" && sample?.AvailableWindows("claude_gpt").Any != true));
    }

    private void RefreshOverviewRows()
    {
        if (miniView is not null) return;
        var view = OverviewUi;
        if (view.AccountRows is null || view.AccountRows.Items.Count == 0 || activePage != "overview") return;
        var now = DateTimeOffset.Now;
        var count = DetectedProviders().Length;
        var date = now.ToString("dddd d 'de' MMMM", Locale);
        view.OverviewDate.Text = char.ToUpper(date[0], Locale) + date[1..];
        view.OverviewDate.ToolTip = now.ToString("d 'de' MMMM 'de' yyyy · 'UTC'zzz", Locale);
        view.BalanceContent.Visibility = VisibleWhen(count > 0);
        view.ProviderDiscoveryCard.Visibility = VisibleWhen(count == 0);
        refreshingAccounts = true;
        try
        {
            foreach (ListBoxItem item in view.AccountRows.Items)
            {
                var group = (OverviewPool)item.Tag;
                var state = providers[group.Provider];
                var sample = state.AccountBalance;
                var show = ShowOverviewGroup(group);
                item.Visibility = VisibleWhen(show);
                if (!show)
                {
                    item.Content = null;
                    continue;
                }
                var source = FormatPlanLabel(sample?.Quota.Text("plan"), false, group.Provider);
                var last = sample?.AvailableWindows(group.Pool).Any == true ? sample.At.ToLocalTime() : (DateTimeOffset?)null;
                var time = last is { } at ? at.ToString(at.Date == now.Date ? "HH:mm" : "dd/MM HH:mm", Locale) : "—";
                var passive = state.HasPassiveReading(now);
                var readingWarning = last is null || state.HasFreshReading(now) || passive ? null
                    : sample is { Saved: true } ? "Lectura guardada" : "Lectura anterior";
                var (badgeText, badgeTip, isWarn) = FormatAccountBadge(group.Provider, sample);
                var notice = source + " · " + state.StatusMessage + (last is { } t ? " · " + LocalTime(t) : "");
                if (!string.IsNullOrEmpty(badgeTip)) notice += Environment.NewLine + badgeTip;
                var row = new BalanceRow(group.Provider, group.Label, source, BalanceCell.From(state, group.Pool, 300, now),
                    BalanceCell.From(state, group.Pool, 10080, now), time, notice, badgeText, badgeTip, isWarn, group.Pool, readingWarning, passive);
                if (!Equals(item.Content, row)) item.Content = row;
            }
            var previous = selectedOverviewGroup;
            var visible = view.AccountRows.Items.Cast<ListBoxItem>().Where(item => item.Visibility == Visibility.Visible);
            var next = visible.FirstOrDefault(item => Equals(item.Tag, previous)) ??
                visible.FirstOrDefault(item => item.Content is BalanceRow row && row.Provider == previous?.Provider) ??
                visible.FirstOrDefault(item => item.Content is BalanceRow { Short.Measured: true, Week.Measured: true }) ??
                visible.FirstOrDefault(item => item.Content is BalanceRow { Week.Measured: true } or BalanceRow { Short.Measured: true }) ??
                visible.FirstOrDefault();
            view.AccountRows.SelectedItem = next;
            selectedOverviewGroup = next?.Tag as OverviewPool;
        }
        finally { refreshingAccounts = false; }
        RefreshOverviewSelection();
    }

    private void RefreshOverviewSelection()
    {
        var view = OverviewUi;
        var row = SelectedOverviewBalance;
        view.OpenQuotaDiagnostic.IsEnabled = row is not null;
        view.OpenPlanValue.Visibility = view.HistoryArea.Visibility = VisibleWhen(row is not null);
        view.LastReading.Text = row?.ReadingLabel ?? "";
        view.LastReading.ToolTip = row?.Notice;
        view.HistoryTitle.Text = row is null ? "" : "Historial de " + row.Name;
        view.HistoryTitle.ToolTip = row?.Source;
        view.OpenProjectUsage.Tag = row?.Provider.Tag();
        view.OpenProjectUsage.CommandParameter = row?.Pool;
        view.OpenProjectUsage.IsEnabled = row is not null && !benchmarkSuiteRunning;
        RefreshRecentChats(row);
    }

    private void DrawVisibleCharts()
    {
        var view = OverviewUi;
        if (activePage != "overview" || IsPlanVisible || selectedOverviewGroup is not { } group ||
            SelectedOverviewBalance is not { } row ||
            shortHistoryController is null || weekHistoryController is null) return;
        var state = providers[group.Provider];
        var latest = state.AccountBalance;
        var now = DateTimeOffset.UtcNow;
        // Preserve a recorded series if one field is absent in a later reading.
        bool Show(BalanceHistoryController panel, int minutes, BalanceCell cell)
        {
            var points = cell.WeeklyOnly ? [] : state.Balances.Series(latest, group.Pool, minutes, now);
            panel.ShowGroup(group.Provider, state.AccountScope, group.Pool, latest?.Quota.Text("plan"), now,
                points, cell.Measured ? null : cell.Text, !benchmarkSuiteRunning);
            return cell.Measured || points.Count > 0;
        }
        var hasShort = Show(shortHistoryController, 300, row.Short);
        var hasWeek = Show(weekHistoryController, 10080, row.Week);
        view.SetHistories(hasShort, hasWeek);
        UpdateOverviewAccountUsageStrip(view, group.Provider, state);
    }

    private static (string Text, string Tooltip, bool Warning) FormatAccountBadge(ProviderKind provider, QuotaSample? sample)
    {
        if (provider != ProviderKind.Codex || sample is null) return ("", "", false);
        var blocked = sample.OrdinaryUsageAllowed == false;
        var credits = sample.ResetCreditsAvailable;
        var creditsTip = sample.ResetCreditsTooltip ?? "";
        if (blocked)
        {
            var reason = sample.RateLimitReachedType switch
            {
                "workspace_owner_credits_depleted" or "workspace_member_credits_depleted" => "Créditos del espacio agotados.",
                "workspace_owner_usage_limit_reached" or "workspace_member_usage_limit_reached" => "Límite de uso del espacio alcanzado.",
                _ => "Codex informó que el cupo incluido está momentáneamente bloqueado.",
            };
            var text = credits > 0
                ? $"Cupo bloqueado · {credits} {(credits == 1 ? "reset" : "resets")}"
                : "Cupo bloqueado";
            var tip = string.IsNullOrEmpty(creditsTip) ? reason : reason + Environment.NewLine + creditsTip;
            return (text, tip, true);
        }
        if (credits > 0)
            return ($"{credits} {(credits == 1 ? "reset" : "resets")}", creditsTip, false);
        return ("", "", false);
    }

    private static void UpdateOverviewAccountUsageStrip(OverviewView view, ProviderKind provider, ProviderState state)
    {
        if (provider != ProviderKind.Codex)
        {
            view.AccountUsageStrip.Visibility = Visibility.Collapsed;
            return;
        }
        var usage = state.CurrentAnalytics.Get("accountUsage");
        if (usage.ValueKind != JsonValueKind.Object)
        {
            view.AccountUsageStrip.Visibility = Visibility.Collapsed;
            return;
        }
        var summary = usage.Get("summary");
        var last7d = usage.Get("last7d");
        var parts = new List<string>();
        var tipLines = new List<string> { "Actividad oficial reportada por Codex (incluye web y otros dispositivos):" };

        if (summary.Count("currentStreakDays") is > 0 and var streak)
        {
            parts.Add($"Racha {streak} d");
            var bestStreak = summary.Count("longestStreakDays");
            tipLines.Add(bestStreak is > 0
                ? $"• Racha actual: {streak} días (máxima: {bestStreak} días)"
                : $"• Racha actual: {streak} días");
        }
        if (summary.Count("peakDailyTokens") is > 0 and var peak)
        {
            parts.Add($"Pico {ShortNumber(peak)} tok/día");
            tipLines.Add($"• Pico diario histórico: {ShortNumber(peak)} tokens");
        }
        if (summary.Count("lifetimeTokens") is > 0 and var lifetime)
        {
            parts.Add($"{ShortNumber(lifetime)} tok totales");
            tipLines.Add($"• Total acumulado de la cuenta: {ShortNumber(lifetime)} tokens");
        }
        if (last7d.Count("remoteTokens") is > 0 and var remote7d &&
            last7d.Number("remoteSharePct") is >= 5 and var remotePct)
        {
            parts.Add($"~{remotePct:0.#} % otros dispositivos (7 d)");
            var server7d = last7d.Count("serverTokens") ?? 0;
            tipLines.Add($"• Últimos 7 días: {ShortNumber(remote7d)} de {ShortNumber(server7d)} tokens (~{remotePct:0.#} %) provienen de Codex Web u otros dispositivos.");
        }

        if (parts.Count == 0)
        {
            view.AccountUsageStrip.Visibility = Visibility.Collapsed;
            return;
        }
        view.AccountUsageStrip.Text = string.Join(" · ", parts);
        view.AccountUsageStrip.ToolTip = string.Join(Environment.NewLine, tipLines);
        view.AccountUsageStrip.Visibility = Visibility.Visible;
    }

    private ChatBlockSelection? FindOverviewDropWindow(QuotaDrop drop)
    {
        var state = providers[drop.Provider];
        if (benchmarkSuiteRunning || !state.Detected || state.AccountScope != drop.Account ||
            state.LatestSample?.AccountScope != drop.Account || state.LatestSample.Left(drop.Minutes, drop.Pool) is null)
            return null;

        var weekly = drop.Minutes == 10080;
        var pool = drop.Pool ?? drop.Provider.DefaultPool();
        var weeks = state.CurrentAnalytics.Get("periods").Get("30d").Rows("quotaHierarchy")
            .Where(week => week.Text("pool") == pool);
        var windows = weekly ? weeks.Where(week => week.Get("hasOfficialWeek").ValueKind == JsonValueKind.True)
            : weeks.SelectMany(week => week.Rows("blocks5h"));
        var matches = windows.Where(window => window.Text("pool") == pool && window.Count("minutes") == drop.Minutes &&
                (window.Text("plan") is not { } plan || state.LatestSample.Quota.Text("plan") is not { } current ||
                    string.Equals(plan, current, StringComparison.OrdinalIgnoreCase)) &&
                window.Date("startsAt") <= drop.BeforeAt && drop.At < window.Date("endsAt") &&
                window.Date("resetsAt") is { } reset && ChatTimeline.SameReset(reset, drop.BeforeReset, weekly) &&
                ChatTimeline.SameReset(reset, drop.Reset, weekly))
            .DistinctBy(window => HierarchyRenderer.WindowKey(window, drop.Minutes))
            .Take(2).ToArray();
        return matches.Length == 1 ? HierarchyRenderer.WindowSelection(matches[0], drop.Minutes) : null;
    }

    private void OpenOverviewDrop(QuotaDrop drop)
    {
        if (activePage == "overview" && FindOverviewDropWindow(drop) is { } period)
            OpenQuotaWindow(drop.Provider, drop.Pool, drop.Minutes, period, drop);
    }

    private void OpenQuotaWindow(ProviderKind provider, string? pool, int minutes, ChatBlockSelection? period = null,
        QuotaDrop? drop = null)
    {
        if (benchmarkSuiteRunning || !providers[provider].Detected) return;
        SelectProvider(provider, refreshView: false);
        ForgetActivityContext(provider);
        Current.SelectedProject = "*";
        Current.SelectedChatFilter = "*";
        Current.SelectedChatBlock = null;
        Current.SelectedChatBlockSession = null;
        Current.PendingSession = null;
        SelectAggregatePool(pool);
        pickedActivityWindow = true;
        activityWindowScale = minutes == 300 ? "5h" : "week";
        var selection = hierarchySelections[provider];
        selection.ResetAll();
        if (period is not null)
        {
            SetWindowKey(selection, period);
            selection.ChangeWindow(current: false);
            if (drop is { } selected)
            {
                selection.Timeline = true;
                selection.SelectedSpan = (selected.BeforeAt, selected.At);
            }
        }
        RenderInteractionIndex(Current, renderContent: false);
        SelectPage("activity");
    }

    private long cachedOverviewHintsRevision = -1;
    private (ProviderKind Provider, string? Account, string? Plan, string? OtherPool)[] hintScopes = [];
    private List<BenchmarkModelHint> cachedOverviewHints = [];

    private void RefreshOverview()
    {
        if (IsPlanVisible || miniView is not null) return;
        RefreshOverviewRows();
        RenderOverviewSuggestion();
        ScheduleBalanceExpiry();
    }

    private void RenderOverviewSuggestion()
    {
        if (OverviewUi.Suggestion is null || OverviewPanel.Visibility != Visibility.Visible) return;
        var now = DateTimeOffset.UtcNow;
        var pools = new List<LivePoolSnapshot>();
        foreach (var group in OverviewPools)
        {
            var state = providers[group.Provider];
            if (!state.Detected || state.AccountBalance is not { } sample) continue;
            var shortLeft = sample.Left(300, group.Pool, now);
            var weekLeft = sample.Left(10080, group.Pool, now);
            if (shortLeft is null && weekLeft is null) continue;
            var stale = !state.HasFreshReading(now);
            pools.Add(new(state.Kind, group.Pool ?? state.Kind.DefaultPool(),
                group.Label, shortLeft, weekLeft, stale));
        }

        try
        {
            var (runs, rev) = BenchmarkStore.ReadSnapshot();
            var scopes = providers.Values.Select(p => (p.Kind, p.AccountScope,
                CurrentBenchmarkPlan(p.Kind, p.Kind.DefaultPool()),
                p.Kind == ProviderKind.Antigravity ? CurrentBenchmarkPlan(p.Kind, "claude_gpt") : null)).ToArray();
            if (rev != cachedOverviewHintsRevision || !hintScopes.SequenceEqual(scopes))
            {
                var computed = new List<BenchmarkModelHint>();
                var entries = BenchmarkLeaderboardEngine.ComputeLeaderboard(runs.Where(IsCurrentBenchmark).ToArray(), "5h", 1);
                foreach (var e in entries.Where(x => x.EvaluatedCount > 0))
                {
                    if (!ProviderKindExtensions.TryParseName(e.Provider, out var provider)) continue;
                    var pool = e.Runs.FirstOrDefault()?.Attempt.Pool ?? provider.DefaultPool();
                    computed.Add(new BenchmarkModelHint(provider, pool, e.Model, e.Effort, e.ScorePct, e.EvaluatedCount));
                }
                cachedOverviewHints = computed;
                cachedOverviewHintsRevision = rev;
                hintScopes = scopes;
            }
        }
        catch { cachedOverviewHints = []; cachedOverviewHintsRevision = -1; }

        var recommendation = BestAvailableAdvisor.Evaluate(pools, cachedOverviewHints);
        OverviewUi.Suggestion.Visibility = VisibleWhen(recommendation is not null);
        if (recommendation is not null)
        {
            var hint = recommendation.ModelHint;
            OverviewUi.BestModel.Visibility = VisibleWhen(hint is not null);
            OverviewUi.BestModel.Model = hint?.Model;
            OverviewUi.BestModel.Effort = hint?.Effort;
            OverviewUi.BestModelHeadline.Text = (hint is null ? "" : "en ") + recommendation.ProviderLabel;
            OverviewUi.BestModelDetail.Text = recommendation.Detail;
            OverviewUi.BestModelDot.SetResourceReference(Shape.FillProperty, recommendation.SeverityKey);
            OverviewUi.BestModelOpenBtn.Tag = recommendation.TargetProvider.Tag();
            OverviewUi.BestModelOpenBtn.CommandParameter = recommendation.TargetPool;
        }
    }

    private static string AntigravityQuotaLabel(QuotaSample sample) =>
        sample.AvailableWindows() switch
        {
            { Both: true } => "5 h y semanal",
            { HasFiveHours: true } => "Solo 5 h",
            { HasWeekly: true } => "Solo semanal",
            _ => "Cuota",
        };
}

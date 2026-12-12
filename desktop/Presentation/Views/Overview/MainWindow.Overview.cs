using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Shape = System.Windows.Shapes.Shape;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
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
        new(ProviderKind.Antigravity, "gemini", "Gemini"),
        new(ProviderKind.Antigravity, "claude_gpt", "Claude / GPT"),
        new(ProviderKind.Codex, null, "Codex"),
        new(ProviderKind.ClaudeCode, "claude", "Claude Code"),
    ];

    private OverviewPool? selectedOverviewGroup;
    private bool refreshingAccounts;
    private BalanceHistoryController? shortHistoryController;
    private BalanceHistoryController? weekHistoryController;

    private void WireOverviewInteractions()
    {
        var view = OverviewUi;
        foreach (var group in OverviewPools)
            view.AccountRows.Items.Add(new ListBoxItem { Tag = group, Visibility = Visibility.Collapsed });
        view.AccountRows.SelectionChanged += (_, _) =>
        {
            if (refreshingAccounts) return;
            selectedOverviewGroup = (view.AccountRows.SelectedItem as ListBoxItem)?.Tag as OverviewPool;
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

    private void RefreshOverviewRows()
    {
        var view = OverviewUi;
        if (view.AccountRows is null || view.AccountRows.Items.Count == 0 || activePage != "overview") return;
        var now = DateTimeOffset.Now;
        var count = DetectedProviders().Length;
        view.OverviewDate.Text = now.ToString("ddd d MMM yyyy", Locale) + " · UTC" + now.ToString("zzz");
        view.BalanceContent.Visibility = view.HistoryArea.Visibility = VisibleWhen(count > 0);
        view.ProviderDiscoveryCard.Visibility = VisibleWhen(count == 0);
        view.AccountCount.Text = count == 1 ? "1 cuenta" : $"{count} cuentas";
        refreshingAccounts = true;
        try
        {
            foreach (ListBoxItem item in view.AccountRows.Items)
            {
                var group = (OverviewPool)item.Tag;
                var state = providers[group.Provider];
                item.Visibility = VisibleWhen(state.Detected);
                if (!state.Detected) continue;
                var sample = state.AccountBalance;
                var source = FormatPlanLabel(sample?.Quota.Text("plan"), false, group.Provider);
                var last = sample?.AvailableWindows(group.Pool).Any == true ? sample.At.ToLocalTime() : (DateTimeOffset?)null;
                var time = last is { } at ? at.ToString(at.Date == now.Date ? "HH:mm" : "dd/MM HH:mm", Locale) : "—";
                var (badgeText, badgeTip, isWarn) = FormatAccountBadge(group.Provider, sample);
                var notice = state.StatusMessage + (last is { } t ? " · " + LocalTime(t) : "");
                if (!string.IsNullOrEmpty(badgeTip)) notice += Environment.NewLine + badgeTip;
                var row = new BalanceRow(group.Provider, group.Label, source, BalanceCell.From(state, group.Pool, 300, now),
                    BalanceCell.From(state, group.Pool, 10080, now), time, notice, badgeText, badgeTip, isWarn);
                if (!Equals(item.Content, row)) item.Content = row;
            }
            var previous = selectedOverviewGroup;
            var visible = view.AccountRows.Items.Cast<ListBoxItem>().Where(item => item.Visibility == Visibility.Visible);
            var next = visible.FirstOrDefault(item => Equals(item.Tag, previous)) ??
                visible.FirstOrDefault(item => item.Content is BalanceRow { Short.Measured: true, Week.Measured: true }) ??
                visible.FirstOrDefault(item => item.Content is BalanceRow { Week.Measured: true } or BalanceRow { Short.Measured: true }) ??
                visible.FirstOrDefault();
            view.AccountRows.SelectedItem = next;
            selectedOverviewGroup = next?.Tag as OverviewPool;
        }
        finally { refreshingAccounts = false; }
    }

    private void DrawVisibleCharts()
    {
        var view = OverviewUi;
        if (activePage != "overview" || selectedOverviewGroup is not { } group ||
            view.AccountRows.SelectedItem is not ListBoxItem { Content: BalanceRow row } ||
            shortHistoryController is null || weekHistoryController is null) return;
        var state = providers[group.Provider];
        var latest = state.AccountBalance;
        var now = DateTimeOffset.UtcNow;
        view.HistoryTitle.Text = "Historial de " + group.Label;
        view.HistorySource.Text = row.Source;
        view.SetWeeklyOnly(row.Short.WeeklyOnly);
        void Show(BalanceHistoryController panel, int minutes, BalanceCell cell) =>
            panel.ShowGroup(group.Provider, state.AccountScope, group.Pool, latest?.Quota.Text("plan"), now,
                cell.WeeklyOnly ? [] : state.Balances.Series(latest, group.Pool, minutes, now),
                cell.Measured ? null : cell.Text, !benchmarkSuiteRunning);
        Show(shortHistoryController, 300, row.Short);
        Show(weekHistoryController, 10080, row.Week);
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
        // Allow up to 15 min jitter on weekly windows and 2 min on 5h windows (matches interaction-quota.mjs).
        var resetJitter = weekly ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(2);
        var matches = windows.Where(window => window.Text("pool") == pool && window.Count("minutes") == drop.Minutes &&
                window.Date("startsAt") <= drop.BeforeAt && drop.At < window.Date("endsAt") &&
                window.Date("resetsAt") is { } reset && (reset - drop.BeforeReset).Duration() <= resetJitter &&
                (reset - drop.Reset).Duration() <= resetJitter)
            .DistinctBy(window => HierarchyRenderer.WindowKey(window, drop.Minutes))
            .Take(2).ToArray();
        return matches.Length == 1 ? HierarchyRenderer.WindowSelection(matches[0], drop.Minutes) : null;
    }

    private void OpenOverviewDrop(QuotaDrop drop)
    {
        if (activePage == "overview" && FindOverviewDropWindow(drop) is { } period)
            OpenQuotaWindow(drop.Provider, drop.Pool, drop.Minutes, period);
    }

    private void OpenQuotaWindow(ProviderKind provider, string? pool, int minutes, ChatBlockSelection? period = null)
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
        }
        RenderInteractionIndex(Current, renderContent: false);
        SelectPage("activity");
    }

    private long cachedOverviewHintsRevision = -1;
    private (ProviderKind Provider, string? Account, string? Plan, string? OtherPool)[] hintScopes = [];
    private List<BenchmarkModelHint> cachedOverviewHints = [];

    private void RefreshOverview()
    {
        RefreshOverviewRows();
        RenderOverviewSuggestion();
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
            var shortLeft = sample.Left(300, group.Pool);
            var weekLeft = sample.Left(10080, group.Pool);
            if (shortLeft is null && weekLeft is null) continue;
            var stale = !state.LatestSucceeded || sample.At.AddSeconds(3 * Collector.IntervalSeconds) < now;
            pools.Add(new(state.Kind.Tag(), state.Kind.DisplayName(), group.Pool ?? state.Kind.DefaultPool(),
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
                    var provKey = e.Provider.Equals("Antigravity", StringComparison.OrdinalIgnoreCase) ? "antigravity"
                        : e.Provider.Equals("ClaudeCode", StringComparison.OrdinalIgnoreCase) ? "claude"
                        : "codex";
                    var poolKey = e.Runs.FirstOrDefault()?.Attempt.Pool ?? (provKey == "codex" ? "codex" : provKey == "claude" ? "claude" : "gemini");
                    computed.Add(new BenchmarkModelHint(provKey, poolKey, e.Model, e.Effort, e.ScorePct, e.EvaluatedCount));
                }
                cachedOverviewHints = computed;
                cachedOverviewHintsRevision = rev;
                hintScopes = scopes;
            }
        }
        catch { cachedOverviewHints = []; cachedOverviewHintsRevision = -1; }

        var recommendation = BestAvailableAdvisor.Evaluate(pools, cachedOverviewHints);
        OverviewUi.BestModelHeadline.Text = recommendation?.Headline ?? "";
        OverviewUi.Suggestion.Visibility = VisibleWhen(recommendation is not null);
        if (recommendation is not null)
        {
            OverviewUi.BestModelDetail.Text = recommendation.Detail;
            OverviewUi.BestModelDot.SetResourceReference(Shape.FillProperty, recommendation.SeverityKey);
            OverviewUi.BestModelOpenBtn.Tag = recommendation.TargetProviderTag;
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

    private void UpdateSourcesView(ProviderState state, QuotaSample sample)
    {
        var evidence = state.SourceEvidence;
        var coverage = evidence.Get("historyCoverage");
        var read = coverage.Count("scannedFiles");
        var discovered = coverage.Count("discoveredFiles");
        var tokenRecords = evidence.Get("tokenRecords");
        var requestCount = tokenRecords.Get("sameAccount").Count("observedRequests");
        var unverified = tokenRecords.Get("unverifiedAccount").Count("observedRequests");

        var catalog = state.CurrentAnalytics.Get("catalog");
        if (catalog.ValueKind == JsonValueKind.Object)
        {
            var syncedAt = catalog.Date("syncedAt");
            var extCount = catalog.Count("externalModels") ?? 0;
            SettingsUi.PricingSourceDetail.Text = $"Tarifas base ({catalog.Text("builtInVersion") ?? "2026-11-24"}) para OpenAI, Google Gemini y Anthropic.\n"
                + (syncedAt.HasValue
                    ? $"Sincronización pública: {LocalTime(syncedAt.Value)} ({Number(extCount)} modelos)."
                    : "Sincronización automática cada 24 h.");
        }

        if (state.Kind == ProviderKind.Codex)
        {
            var planLabel = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, ProviderKind.Codex);
            SettingsUi.CodexSourceDetail.Text = $"{planLabel} · Consulta en {Number(sample.Quota.Count("readMs"))} ms.\n"
                + $"Rollouts: {Number(read)}/{Number(discovered)} archivos · {Number(requestCount)} pasos (24 h)"
                + (unverified > 0 ? $" · {Number(unverified)} sin cuenta verificable." : ".");
        }
        else if (state.Kind == ProviderKind.Antigravity)
        {
            SettingsUi.AgSourceDetail.Text = (sample.Quota.Text("source") == "agy-cli"
                    ? $"agy /usage · {Number(sample.Quota.Count("readMs"))} ms · 0 tokens.\n"
                    : "Esperando lectura de agy /usage.\n")
                + (sample.AccountScope is null ? "Cuenta sin verificar.\n" : "")
                + $"SQLite: {Number(read)}/{Number(discovered)} chats · {Number(requestCount)} pasos (24 h).";
        }
        else if (state.Kind == ProviderKind.ClaudeCode)
        {
            var planLabel = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, ProviderKind.ClaudeCode);
            SettingsUi.ClaudeSourceDetail.Text = (sample.Quota.Text("source") is "claude-statusline" or "claude-jsonl"
                    ? $"{planLabel} · Cuota vía {sample.Quota.Text("source")}.\n"
                    : "Chats y costos locales activos · activá el puente statusLine para cuota 5 h/semanal.\n")
                + $"Sesiones JSONL: {Number(read)}/{Number(discovered)} archivos · {Number(requestCount)} pasos (24 h).";
        }
    }
}

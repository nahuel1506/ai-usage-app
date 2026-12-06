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
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private void SelectOverviewChartProvider(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;
        if (tag == "all")
        {
            if (overviewChartProvider is null) return;
            overviewChartProvider = null;
        }
        else
        {
            var next = ProviderKindExtensions.FromTag(tag);
            if (overviewChartProvider == next || !providers[next].Detected) return;
            overviewChartProvider = next;
            providers[next].HistoryDirty = true;
        }
        UpdateOverviewChartButtons();
        DrawVisibleCharts();
    }

    private void SelectOverviewChartWindow(object sender, RoutedEventArgs e)
    {
        var minutes = int.Parse((string)((Button)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
        if (minutes == overviewAllWindowMinutes) return;
        overviewAllWindowMinutes = minutes;
        UpdateOverviewChartButtons();
        DrawVisibleCharts();
    }

    private void SelectOverviewAgPool(object sender, RoutedEventArgs e)
    {
        var pool = (string)((Button)sender).Tag;
        if (pool is not ("gemini" or "claude_gpt") || pool == overviewAgPool) return;
        overviewAgPool = pool;
        UpdateOverviewChartButtons();
        DrawVisibleCharts();
    }

    private void UpdateOverviewChartButtons()
    {
        if (OverviewUi.OvChartCodexBtn is null) return;
        var selectedTag = overviewChartProvider?.Tag() ?? "all";
        Ui.ApplySegmentedSelection(selectedTag,
            OverviewUi.OvChartAllBtn, OverviewUi.OvChartCodexBtn, OverviewUi.OvChartAgBtn, OverviewUi.OvChartClaudeBtn);

        var isAll = overviewChartProvider is null;
        var isAg = overviewChartProvider == ProviderKind.Antigravity;
        OverviewUi.OverviewAllWindowToggle.Visibility = VisibleWhen(isAll);
        OverviewUi.OverviewSingleLegend.Visibility = VisibleWhen(!isAll);
        OverviewUi.OverviewMultiLegend.Visibility = VisibleWhen(isAll);

        if (isAll)
        {
            OverviewUi.OverviewAgPoolToggle.Visibility = Visibility.Collapsed;
            Ui.ApplySegmentedSelection(overviewAllWindowMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture),
                OverviewUi.OvAll5hBtn, OverviewUi.OvAllWeekBtn);
            return;
        }

        var chartState = providers[overviewChartProvider!.Value];
        var showAgPool = isAg && chartState.QuotaFor("gemini").Any && chartState.QuotaFor("claude_gpt").Any;
        OverviewUi.OverviewAgPoolToggle.Visibility = VisibleWhen(showAgPool);
        if (showAgPool)
            Ui.ApplySegmentedSelection(overviewAgPool, OverviewUi.OvAgPoolGeminiBtn, OverviewUi.OvAgPoolAltBtn);

        var pool = isAg
            ? (chartState.QuotaFor(overviewAgPool).Any ? overviewAgPool : chartState.PrimaryQuotaPool)
            : chartState.PrimaryQuotaPool;
        var quota = chartState.QuotaFor(pool);
        var group = isAg && pool is not null ? Ui.PoolLabel(pool) + " · " : "";
        OverviewUi.OverviewLegend1.Text = $"━━  {group}5 h";
        OverviewUi.OverviewLegend2.Text = $"┄┄  {group}Semanal";
        OverviewUi.OverviewLegend1.Visibility = VisibleWhen(quota.HasFiveHours);
        OverviewUi.OverviewLegend2.Visibility = VisibleWhen(quota.HasWeekly);
    }

    private void RenderOverviewProvider(ProviderState state, QuotaSample sample)
    {
        if (OverviewUi.OvCodexShortQuota is null) return;
        var weeklyOnly = sample.IsWeeklyOnly;
        var profiles = state.LatestSucceeded && state.QuotaRevision == state.AnalyticsRevision &&
            (!state.WatchProcess || state.Recording) && sample.AccountScope is not null &&
            sample.At >= DateTimeOffset.UtcNow.AddSeconds(-2 * Collector.IntervalSeconds)
            ? state.CurrentAnalytics.Rows("promptQuota").ToArray() : [];

        var cardMeta = state.StatusLevel == ProviderStatusLevel.Live ? "" : state.StatusMessage;

        if (state.Kind == ProviderKind.Codex)
        {
            OverviewUi.OvCodexQuotaGrid.Visibility = VisibleWhen(state.LatestSample is not null);
            OverviewUi.OvCodexDot.SetResourceReference(Shape.FillProperty, ThemeManager.StatusBrushKey(state.StatusLevel));
            OverviewUi.OvCodexPlanText.Text = FormatPlanLabel(sample.Quota.Text("plan"), weeklyOnly, ProviderKind.Codex);
            OverviewUi.OvCodexMeta.Text = cardMeta;
            OverviewUi.OvCodexMeta.Visibility = VisibleWhen(!string.IsNullOrEmpty(cardMeta));
            var quota = sample.AvailableWindows();
            OverviewUi.OvCodexShortCard.Visibility = VisibleWhen(quota.HasFiveHours);
            OverviewUi.OvCodexWeekCard.Visibility = VisibleWhen(quota.HasWeekly);
            OverviewUi.OvCodexQuotaGrid.Columns = quota.Both ? 2 : 1;

            SetQuota(sample, 300, null, OverviewUi.OvCodexShortQuota, OverviewUi.OvCodexShortBar, OverviewUi.OvCodexShortReset, "AccentPrimary");
            SetQuota(sample, 10080, null, OverviewUi.OvCodexWeekQuota, OverviewUi.OvCodexWeekBar, OverviewUi.OvCodexWeekReset, "AccentSecondary");
            SetWeeklyPace(sample, null, OverviewUi.OvCodexWeekPace, OverviewUi.OvCodexWeekPaceTrack);
            SetAutonomyEstimate(profiles, "codex", 300, sample, OverviewUi.OvCodexShortAutonomy);
            SetAutonomyEstimate(profiles, "codex", 10080, sample, OverviewUi.OvCodexWeekAutonomy);
        }
        else if (state.Kind == ProviderKind.Antigravity)
        {
            OverviewUi.OvAgDot.SetResourceReference(Shape.FillProperty, ThemeManager.StatusBrushKey(state.StatusLevel));
            OverviewUi.OvAgPlanText.Text = AntigravityQuotaLabel(sample);
            OverviewUi.OvAgMeta.Text = cardMeta;
            OverviewUi.OvAgMeta.Visibility = VisibleWhen(!string.IsNullOrEmpty(cardMeta));
            OverviewUi.OvAgQuotaGrid.Visibility = VisibleWhen(state.LatestSample is not null);
            var hasGem5 = sample.Left(300, "gemini").HasValue;
            var hasGemW = sample.Left(10080, "gemini").HasValue;
            var hasAlt5 = sample.Left(300, "claude_gpt").HasValue;
            var hasAltW = sample.Left(10080, "claude_gpt").HasValue;
            var showGem = hasGem5 || hasGemW;
            var showAlt = hasAlt5 || hasAltW;
            OverviewUi.OvAgGemShortCard.Visibility = VisibleWhen(hasGem5);
            OverviewUi.OvAgGemWeekCard.Visibility = VisibleWhen(hasGemW);
            OverviewUi.OvAgGemCardsGrid.Columns = (hasGem5 && hasGemW) ? 2 : 1;
            OverviewUi.OvAgGemGroupBox.Visibility = VisibleWhen(showGem);
            OverviewUi.OvAgGemGroupCol.Width = showGem ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

            OverviewUi.OvAgAltShortCard.Visibility = VisibleWhen(hasAlt5);
            OverviewUi.OvAgAltWeekCard.Visibility = VisibleWhen(hasAltW);
            OverviewUi.OvAgAltCardsGrid.Columns = (hasAlt5 && hasAltW) ? 2 : 1;
            OverviewUi.OvAgAltGroupBox.Visibility = VisibleWhen(showAlt);
            OverviewUi.OvAgAltGroupCol.Width = showAlt ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

            // Strict 2+1 semantic palette: 5h = AccentPrimary, Weekly = AccentSecondary (Amber/Danger reserved for low alerts only)
            SetQuota(sample, 300, "gemini", OverviewUi.OvAgGemShortQuota, OverviewUi.OvAgGemShortBar, OverviewUi.OvAgGemShortReset, "AccentPrimary");
            SetQuota(sample, 10080, "gemini", OverviewUi.OvAgGemWeekQuota, OverviewUi.OvAgGemWeekBar, OverviewUi.OvAgGemWeekReset, "AccentSecondary");
            SetQuota(sample, 300, "claude_gpt", OverviewUi.OvAgAltShortQuota, OverviewUi.OvAgAltShortBar, OverviewUi.OvAgAltShortReset, "AccentPrimary");
            SetQuota(sample, 10080, "claude_gpt", OverviewUi.OvAgAltWeekQuota, OverviewUi.OvAgAltWeekBar, OverviewUi.OvAgAltWeekReset, "AccentSecondary");
            SetWeeklyPace(sample, "gemini", OverviewUi.OvAgGemWeekPace, OverviewUi.OvAgGemWeekPaceTrack);
            SetWeeklyPace(sample, "claude_gpt", OverviewUi.OvAgAltWeekPace, OverviewUi.OvAgAltWeekPaceTrack);
            SetAutonomyEstimate(profiles, "gemini", 300, sample, OverviewUi.OvAgGemShortAutonomy);
            SetAutonomyEstimate(profiles, "gemini", 10080, sample, OverviewUi.OvAgGemWeekAutonomy);
            SetAutonomyEstimate(profiles, "claude_gpt", 300, sample, OverviewUi.OvAgAltShortAutonomy);
            SetAutonomyEstimate(profiles, "claude_gpt", 10080, sample, OverviewUi.OvAgAltWeekAutonomy);
        }
        else if (state.Kind == ProviderKind.ClaudeCode)
        {
            OverviewUi.OvClaudeQuotaGrid.Visibility = VisibleWhen(state.LatestSample is not null);
            OverviewUi.OvClaudeDot.SetResourceReference(Shape.FillProperty, ThemeManager.StatusBrushKey(state.StatusLevel));
            OverviewUi.OvClaudePlanText.Text = FormatPlanLabel(sample.Quota.Text("plan"), weeklyOnly, ProviderKind.ClaudeCode);
            OverviewUi.OvClaudeMeta.Text = cardMeta;
            OverviewUi.OvClaudeMeta.Visibility = VisibleWhen(!string.IsNullOrEmpty(cardMeta));
            var quota = sample.AvailableWindows("claude");
            OverviewUi.OvClaudeShortCard.Visibility = VisibleWhen(quota.HasFiveHours);
            OverviewUi.OvClaudeWeekCard.Visibility = VisibleWhen(quota.HasWeekly);
            OverviewUi.OvClaudeQuotaGrid.Columns = quota.Both ? 2 : 1;

            SetQuota(sample, 300, "claude", OverviewUi.OvClaudeShortQuota, OverviewUi.OvClaudeShortBar, OverviewUi.OvClaudeShortReset, "AccentPrimary");
            SetQuota(sample, 10080, "claude", OverviewUi.OvClaudeWeekQuota, OverviewUi.OvClaudeWeekBar, OverviewUi.OvClaudeWeekReset, "AccentSecondary");
            SetWeeklyPace(sample, "claude", OverviewUi.OvClaudeWeekPace, OverviewUi.OvClaudeWeekPaceTrack);
            SetAutonomyEstimate(profiles, "claude", 300, sample, OverviewUi.OvClaudeShortAutonomy);
            SetAutonomyEstimate(profiles, "claude", 10080, sample, OverviewUi.OvClaudeWeekAutonomy);
        }

        if (overviewChartProvider is null || state.Kind == overviewChartProvider)
            UpdateOverviewChartButtons();
        RenderUnifiedOverviewRollup();
    }

    private void RenderUnifiedOverviewRollup()
    {
        if (OverviewUi.UnifiedRollupCard is null) return;
        var now = DateTimeOffset.UtcNow;
        var pools = new List<LivePoolSnapshot>();
        long totalChats30d = 0;
        long totalPrompts30d = 0;
        double totalApi30d = 0;
        var anyApi30d = false;

        foreach (var state in DetectedProviders())
        {
            var p30 = state.CurrentAnalytics.Get("periods").Get("30d");
            if (p30.ValueKind == JsonValueKind.Object)
            {
                totalChats30d += p30.Count("observedSessions") ?? 0;
                totalPrompts30d += p30.Count("observedQuestions") ?? 0;
                if (p30.Get("apiCost").Number("usd") is { } u)
                {
                    totalApi30d += u;
                    anyApi30d = true;
                }
            }

            if (state.LatestSample is not { } sample) continue;
            var stale = !state.LatestSucceeded || sample.At.AddSeconds(3 * Collector.IntervalSeconds) < now;

            if (state.Kind == ProviderKind.Codex)
            {
                pools.Add(new LivePoolSnapshot("codex", "Codex", "codex", "Codex",
                    sample.Left(300, null), sample.Left(10080, null), stale));
            }
            else if (state.Kind == ProviderKind.Antigravity)
            {
                if (sample.Left(300, "gemini").HasValue || sample.Left(10080, "gemini").HasValue)
                    pools.Add(new LivePoolSnapshot("antigravity", "Antigravity", "gemini", "Gemini",
                        sample.Left(300, "gemini"), sample.Left(10080, "gemini"), stale));
                if (sample.Left(300, "claude_gpt").HasValue || sample.Left(10080, "claude_gpt").HasValue)
                    pools.Add(new LivePoolSnapshot("antigravity", "Antigravity", "claude_gpt", "Claude/GPT",
                        sample.Left(300, "claude_gpt"), sample.Left(10080, "claude_gpt"), stale));
            }
            else if (state.Kind == ProviderKind.ClaudeCode)
            {
                pools.Add(new LivePoolSnapshot("claude", "Claude Code", "claude", "Claude Code",
                    sample.Left(300, "claude"), sample.Left(10080, "claude"), stale));
            }
        }

        var hints = new List<BenchmarkModelHint>();
        try
        {
            var runs = BenchmarkStore.Read();
            var entries = BenchmarkLeaderboardEngine.ComputeLeaderboard(runs, "5h", 1);
            foreach (var e in entries.Where(x => x.EvaluatedCount > 0))
            {
                var provKey = e.Provider.Equals("Antigravity", StringComparison.OrdinalIgnoreCase) ? "antigravity"
                    : e.Provider.Equals("ClaudeCode", StringComparison.OrdinalIgnoreCase) ? "claude"
                    : "codex";
                var poolKey = e.Runs.FirstOrDefault()?.Attempt.Pool ?? (provKey == "codex" ? "codex" : provKey == "claude" ? "claude" : "gemini");
                hints.Add(new BenchmarkModelHint(provKey, poolKey, e.Model, e.Effort, e.ScorePct, e.EvaluatedCount));
            }
        }
        catch { /* Benchmarks optional */ }

        var recommendation = BestAvailableAdvisor.Evaluate(pools, hints);
        OverviewUi.UnifiedRollupCard.Visibility = VisibleWhen(recommendation is not null);
        if (recommendation is null) return;

        OverviewUi.BestModelHeadline.Text = recommendation.Headline;
        OverviewUi.BestModelDetail.Text = recommendation.Detail;
        OverviewUi.BestModelDot.SetResourceReference(Shape.FillProperty, recommendation.SeverityKey);
        OverviewUi.BestModelOpenBtn.Tag = recommendation.TargetProviderTag;

        var activityParts = new List<string>();
        if (totalChats30d > 0 || totalPrompts30d > 0)
            activityParts.Add($"{Number(totalChats30d)} chats · {Number(totalPrompts30d)} pr.");
        if (anyApi30d)
            activityParts.Add($"{Money(totalApi30d)} API");
        OverviewUi.UnifiedRollupActivityValue.Text = activityParts.Count > 0 ? string.Join(" · ", activityParts) : "—";
    }

    private static void SetWeeklyPace(QuotaSample sample, string? pool, TextBlock? paceText, Grid? paceTrack)
    {
        var left = sample.Left(10080, pool);
        var resetsAt = sample.Window(10080, pool).Date("resetsAt");
        var now = DateTimeOffset.UtcNow;

        if (paceTrack is not null)
        {
            if (left.HasValue && resetsAt is { } reset && reset > now)
            {
                var remainingHours = (reset - now).TotalHours;
                if (remainingHours is > 0.5 and < 167.5)
                {
                    var idealRemainingPct = Math.Clamp(remainingHours / 168.0 * 100.0, 2.0, 98.0);
                    paceTrack.ColumnDefinitions[0].Width = new GridLength(idealRemainingPct, GridUnitType.Star);
                    paceTrack.ColumnDefinitions[1].Width = new GridLength(100.0 - idealRemainingPct, GridUnitType.Star);
                    paceTrack.ToolTip = $"Ritmo ideal a esta altura de la semana: {Percent(idealRemainingPct)} disponible";
                    paceTrack.Visibility = Visibility.Visible;
                }
                else
                {
                    paceTrack.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                paceTrack.Visibility = Visibility.Collapsed;
            }
        }

        if (paceText is null) return;
        var pace = QuotaPaceService.AssessWeeklyPace(left, resetsAt, now);
        if (pace is null)
        {
            paceText.Visibility = Visibility.Collapsed;
            paceText.Text = "";
            paceText.ToolTip = null;
            return;
        }

        var brushKey = pace.Severity switch
        {
            PaceSeverity.Critical => "AccentDanger",
            PaceSeverity.Elevated => "AccentAmber",
            _ => "AccentSuccess",
        };
        paceText.Text = pace.SummaryText;
        paceText.ToolTip = pace.DetailTooltip;
        paceText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        paceText.Visibility = Visibility.Visible;
    }

    private static string AntigravityQuotaLabel(QuotaSample sample) =>
        sample.AvailableWindows() switch
        {
            { Both: true } => "5 h y semanal",
            { HasFiveHours: true } => "Solo 5 h",
            { HasWeekly: true } => "Solo semanal",
            _ => "Cuota",
        };

    private static void SetAutonomyEstimate(JsonElement[] profiles, string pool, int minutes, QuotaSample sample, TextBlock text)
    {
        var profile = profiles.FirstOrDefault(row => row.Text("pool") == pool && row.Count("minutes") == minutes);
        var count = profile.Count("count") ?? 0;
        var left = sample.Left(minutes, pool == "codex" ? null : pool);
        var low = profile.Number("low");
        var high = profile.Number("high");
        if (!left.HasValue || profiles.Length == 0 || count < 8 || high is not > 0 || low is not > 0)
        {
            text.Visibility = Visibility.Collapsed;
            text.Text = "";
            text.ToolTip = null;
            return;
        }
        var validation = profile.Get("validation");
        var checkedCount = validation.Count("checked") ?? 0;
        var within = validation.Count("inside") ?? 0;
        var validationText = checkedCount > 0
            ? $"\nVerificación histórica: acertó en {Number(within)} de {Number(checkedCount)} casos posteriores."
            : "";
        var fewer = (long)Math.Floor(left.Value / high.Value);
        var more = (long)Math.Floor(left.Value / low.Value);
        text.Visibility = Visibility.Visible;
        text.Text = fewer == more ? $"≈ {Number(fewer)} prompts restantes" : $"≈ {Number(fewer)}–{Number(more)} prompts restantes";
        text.ToolTip = $"Baja típica: {Percent(profile.Number("typical"))} por prompt (basado en {Number(count)} prompts aislados de los últimos 30 d)." + validationText;
    }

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
            SettingsUi.CodexSourceDetail.Text = $"Plan: {planLabel} · Lectura {LocalTime(sample.At)} ({Number(sample.Quota.Count("readMs"))} ms).\n"
                + $"Rollouts: {Number(read)}/{Number(discovered)} archivos · {Number(requestCount)} pasos (24 h)"
                + (unverified > 0 ? $" · {Number(unverified)} sin cuenta verificable." : ".");
        }
        else if (state.Kind == ProviderKind.Antigravity)
        {
            SettingsUi.AgSourceDetail.Text = (sample.Quota.Text("source") == "agy-cli"
                    ? $"agy /usage: {LocalTime(sample.At)} ({Number(sample.Quota.Count("readMs"))} ms · 0 tokens).\n"
                    : "Esperando lectura de agy /usage.\n")
                + (sample.AccountScope is null ? "Cuenta sin verificar.\n" : "")
                + $"SQLite: {Number(read)}/{Number(discovered)} chats · {Number(requestCount)} pasos (24 h).";
        }
        else if (state.Kind == ProviderKind.ClaudeCode)
        {
            var planLabel = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, ProviderKind.ClaudeCode);
            SettingsUi.ClaudeSourceDetail.Text = (sample.Quota.Text("source") is "claude-statusline" or "claude-jsonl"
                    ? $"Plan: {planLabel} · Cuota vía {sample.Quota.Text("source")} ({LocalTime(sample.At)}).\n"
                    : "Chats y costos locales activos · activá el puente statusLine para cuota 5 h/semanal.\n")
                + $"Sesiones JSONL: {Number(read)}/{Number(discovered)} archivos · {Number(requestCount)} pasos (24 h).";
        }
    }

    private static void SetQuota(QuotaSample sample, int minutes, string? pool, TextBlock text, ProgressBar bar, TextBlock reset, string defaultBrushKey)
    {
        var left = sample.Left(minutes, pool);
        text.Text = Percent(left);
        Motion.AnimateProgress(bar, left ?? 0);
        var brushKey = left is < 15 ? "AccentDanger" : left is < 30 ? "AccentAmber" : defaultBrushKey;
        bar.SetResourceReference(ProgressBar.ForegroundProperty, brushKey);
        text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        if (sample.Window(minutes, pool).Date("resetsAt") is { } time && time.Year >= 2000)
        {
            reset.Text = FormatCountdown(time);
            reset.ToolTip = $"Reinicio exacto: {LocalTime(time)}";
        }
        else
        {
            reset.Text = left is >= 99.9 ? "Sin uso en esta ventana" : "—";
            reset.ToolTip = null;
        }
    }

    private void RefreshHistoryIfVisible() { }
}

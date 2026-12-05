using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Shape = System.Windows.Shapes.Shape;
using AIUsage.Core.Json;
using AIUsage.Core.Models;
using AIUsage.Modules.Collection;
using AIUsage.Presentation.Shared;
using static AIUsage.Core.Formatting.Formatters;

namespace AIUsage;

public partial class MainWindow
{
    private void SelectOverviewChartProvider(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;
        var next = tag == "antigravity" ? ProviderKind.Antigravity : ProviderKind.Codex;
        if (next == overviewChartProvider || !providers[next].Detected) return;
        overviewChartProvider = next;
        providers[next].HistoryDirty = true;
        UpdateOverviewChartButtons();
        RefreshHistoryIfVisible();
        DrawVisibleCharts();
    }

    private void UpdateOverviewChartButtons()
    {
        if (OverviewUi.OvChartCodexBtn is null) return;
        var isCodex = overviewChartProvider == ProviderKind.Codex;
        Ui.ApplySegmentedSelection(isCodex ? "codex" : "antigravity", OverviewUi.OvChartCodexBtn, OverviewUi.OvChartAgBtn);

        var chartState = providers[overviewChartProvider];
        var pool = chartState.PrimaryQuotaPool;
        var quota = chartState.QuotaFor(pool);
        var group = pool is null ? "" : Ui.PoolLabel(pool) + " · ";
        OverviewUi.OverviewLegend1.Text = $"●  {group}5 h";
        OverviewUi.OverviewLegend2.Text = $"●  {group}Semanal";
        OverviewUi.OverviewLegend1.Visibility = VisibleWhen(quota.HasFiveHours);
        OverviewUi.OverviewLegend2.Visibility = VisibleWhen(quota.HasWeekly);
        OverviewUi.HistoryCol1.Header = group + "5 h disponible";
        OverviewUi.HistoryCol2.Header = group + "Semanal disponible";
        OverviewUi.HistoryCol1.Visibility = VisibleWhen(quota.HasFiveHours);
        OverviewUi.HistoryCol2.Visibility = VisibleWhen(quota.HasWeekly);
        if (OverviewUi.HistoryExpander is not null)
            OverviewUi.HistoryExpander.Header = $"Historial de lecturas · {(isCodex ? "Codex" : "Antigravity")}";
    }

    private void RenderOverviewProvider(ProviderState state, QuotaSample sample)
    {
        if (OverviewUi.OvCodexShortQuota is null) return;
        var weeklyOnly = sample.IsWeeklyOnly;
        var profiles = state.LatestSucceeded && state.QuotaRevision == state.AnalyticsRevision &&
            (!state.WatchProcess || state.Recording) && sample.AccountScope is not null &&
            sample.At >= DateTimeOffset.UtcNow.AddSeconds(-2 * Collector.IntervalSeconds)
            ? state.CurrentAnalytics.Rows("promptQuota").ToArray() : [];

        if (state.Kind == ProviderKind.Codex)
        {
            OverviewUi.OvCodexQuotaGrid.Visibility = VisibleWhen(state.LatestSample is not null);
            OverviewUi.OvCodexDot.SetResourceReference(Shape.FillProperty, ThemeManager.StatusBrushKey(state.StatusLevel));
            OverviewUi.OvCodexPlanText.Text = FormatPlanLabel(sample.Quota.Text("plan"), weeklyOnly, ProviderKind.Codex);
            OverviewUi.OvCodexMeta.Text = $"{state.StatusMessage} · {ClockTime(sample.At)}";
            var quota = sample.AvailableWindows();
            OverviewUi.OvCodexShortCard.Visibility = VisibleWhen(quota.HasFiveHours);
            OverviewUi.OvCodexWeekCard.Visibility = VisibleWhen(quota.HasWeekly);
            OverviewUi.OvCodexQuotaGrid.Columns = quota.Both ? 2 : 1;

            SetQuota(sample, 300, null, OverviewUi.OvCodexShortQuota, OverviewUi.OvCodexShortBar, OverviewUi.OvCodexShortReset, "AccentPrimary");
            SetQuota(sample, 10080, null, OverviewUi.OvCodexWeekQuota, OverviewUi.OvCodexWeekBar, OverviewUi.OvCodexWeekReset, "AccentSecondary");
            SetAutonomyEstimate(profiles, "codex", 300, sample, OverviewUi.OvCodexShortAutonomy);
            SetAutonomyEstimate(profiles, "codex", 10080, sample, OverviewUi.OvCodexWeekAutonomy);
        }
        else
        {
            OverviewUi.OvAgDot.SetResourceReference(Shape.FillProperty, ThemeManager.StatusBrushKey(state.StatusLevel));
            OverviewUi.OvAgPlanText.Text = AntigravityQuotaLabel(sample);
            OverviewUi.OvAgMeta.Text = $"{state.StatusMessage} · {ClockTime(sample.At)}";
            OverviewUi.OvAgQuotaGrid.Visibility = VisibleWhen(state.LatestSample is not null);
            OverviewUi.OvAgGemShortCard.Visibility = VisibleWhen(sample.Left(300, "gemini").HasValue);
            OverviewUi.OvAgGemWeekCard.Visibility = VisibleWhen(sample.Left(10080, "gemini").HasValue);
            OverviewUi.OvAgAltShortCard.Visibility = VisibleWhen(sample.Left(300, "claude_gpt").HasValue);
            OverviewUi.OvAgAltWeekCard.Visibility = VisibleWhen(sample.Left(10080, "claude_gpt").HasValue);
            OverviewUi.OvAgQuotaGrid.Columns = Math.Max(1, OverviewUi.OvAgQuotaGrid.Children.Cast<UIElement>()
                .Count(child => child.Visibility == Visibility.Visible));

            SetQuota(sample, 300, "gemini", OverviewUi.OvAgGemShortQuota, OverviewUi.OvAgGemShortBar, OverviewUi.OvAgGemShortReset, "AccentPrimary");
            SetQuota(sample, 10080, "gemini", OverviewUi.OvAgGemWeekQuota, OverviewUi.OvAgGemWeekBar, OverviewUi.OvAgGemWeekReset, "AccentSecondary");
            SetQuota(sample, 300, "claude_gpt", OverviewUi.OvAgAltShortQuota, OverviewUi.OvAgAltShortBar, OverviewUi.OvAgAltShortReset, "AccentPurple");
            SetQuota(sample, 10080, "claude_gpt", OverviewUi.OvAgAltWeekQuota, OverviewUi.OvAgAltWeekBar, OverviewUi.OvAgAltWeekReset, "AccentAmber");
            SetAutonomyEstimate(profiles, "gemini", 300, sample, OverviewUi.OvAgGemShortAutonomy);
            SetAutonomyEstimate(profiles, "gemini", 10080, sample, OverviewUi.OvAgGemWeekAutonomy);
            SetAutonomyEstimate(profiles, "claude_gpt", 300, sample, OverviewUi.OvAgAltShortAutonomy);
            SetAutonomyEstimate(profiles, "claude_gpt", 10080, sample, OverviewUi.OvAgAltWeekAutonomy);
        }

        if (state.Kind == overviewChartProvider)
            UpdateOverviewChartButtons();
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
        var isCodex = state.Kind == ProviderKind.Codex;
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
            OverviewUi.PricingSourceDetail.Text = $"Tarifas base fechadas ({catalog.Text("builtInVersion") ?? "2026-11-24"}) para OpenAI, Google Gemini y Anthropic, con tramos de contexto (>272 k / >200 k).\n"
                + (syncedAt.HasValue
                    ? $"Última sincronización pública: {LocalTime(syncedAt.Value)} ({Number(extCount)} modelos en caché, se renueva cada 24 h)."
                    : "Sincronización automática cada 24 h activa en segundo plano.");
        }

        if (isCodex)
        {
            var planLabel = FormatPlanLabel(sample.Quota.Text("plan"), sample.IsWeeklyOnly, ProviderKind.Codex);
            OverviewUi.CodexSourceDetail.Text = $"Plan detectado: {planLabel} · Última lectura {LocalTime(sample.At)} ({Number(sample.Quota.Count("readMs"))} ms).\n"
                + $"Rollouts: {Number(read)}/{Number(discovered)} archivos · {Number(requestCount)} pasos (24 h)"
                + (unverified > 0 ? $" · {Number(unverified)} excluidos sin cuenta verificable." : ".");
        }
        else
        {
            OverviewUi.AgSourceDetail.Text = (sample.Quota.Text("source") == "agy-cli"
                    ? $"agy /usage: {LocalTime(sample.At)} ({Number(sample.Quota.Count("readMs"))} ms · 0 tokens).\n"
                    : "Esperando lectura de agy /usage.\n")
                + (sample.AccountScope is null ? "Cuenta sin verificar. La cuota disponible corresponde a la lectura indicada.\n" : "")
                + $"SQLite: {Number(read)}/{Number(discovered)} chats · {Number(requestCount)} pasos en las últimas 24 h.";
        }
    }

    private static void SetQuota(QuotaSample sample, int minutes, string? pool, TextBlock text, ProgressBar bar, TextBlock reset, string defaultBrushKey)
    {
        var left = sample.Left(minutes, pool);
        text.Text = Percent(left);
        bar.Value = left ?? 0;
        var brushKey = left is < 15 ? "AccentDanger" : left is < 30 ? "AccentAmber" : defaultBrushKey;
        bar.SetResourceReference(ProgressBar.ForegroundProperty, brushKey);
        if (sample.Window(minutes, pool).Date("resetsAt") is { } time)
        {
            reset.Text = FormatCountdown(time);
            reset.ToolTip = $"Reinicio exacto: {LocalTime(time)}";
        }
        else
        {
            reset.Text = "Sin datos de reinicio";
            reset.ToolTip = null;
        }
    }

    private void RefreshHistoryIfVisible()
    {
        var state = providers[overviewChartProvider];
        if (OverviewPanel.Visibility != Visibility.Visible || !state.HistoryDirty) return;
        state.HistoryDirty = false;
        RefreshHistoryTable();
    }

    private void RefreshHistoryTable()
    {
        if (OverviewUi.HistoryGrid is null) return;
        var state = providers[overviewChartProvider];
        UpdateOverviewChartButtons();
        var isCodex = state.Kind == ProviderKind.Codex;
        var pool = state.PrimaryQuotaPool;
        var minutes = state.QuotaFor(pool).HasFiveHours ? 300 : 10080;

        var reversed = state.Samples.OrderByDescending(s => s.At).ToArray();
        var (pagedSamples, _) = state.HistoryPager.Slice(reversed);
        var pageOffset = state.HistoryPager.FirstItemIndex;

        var rows = new object[pagedSamples.Length];
        for (var i = 0; i < pagedSamples.Length; i++)
        {
            var sample = pagedSamples[i];
            var globalIdx = pageOffset + i;
            var previous = globalIdx + 1 < reversed.Length ? reversed[globalIdx + 1] : null;
            var shortVal = sample.Left(300, pool);
            var weekVal = sample.Left(10080, pool);
            var tracked = sample.Left(minutes, pool);
            var prevTracked = previous?.Left(minutes, pool);
            string deltaStr = "—";
            if (tracked.HasValue && prevTracked.HasValue && previous?.IsComparableTo(sample, minutes, pool ?? "codex") == true)
            {
                var diff = tracked.Value - prevTracked.Value;
                deltaStr = Math.Abs(diff) < 0.005 ? "0 %" : diff.ToString("+0.##;-0.##;0", Locale) + " %";
            }
            rows[i] = new
            {
                Time = LocalTime(sample.At),
                Short = Percent(shortVal),
                Delta = deltaStr,
                Week = Percent(weekVal),
                Storage = isCodex
                    ? (sample.Saved ? "Codex · Grabación local" : "Solo esta sesión")
                    : (sample.Quota.Text("source") == "agy-cli" ? "agy CLI · Grabación local" : "Manual"),
            };
        }

        OverviewUi.HistoryGrid.ItemsSource = rows;
        Paginator.RenderBar(OverviewUi.HistoryPagerBar, OverviewUi.HistoryPager, OverviewUi.HistoryPageInfo,
            reversed.Length, state.HistoryPager, Paginator.TableSizes, RefreshHistoryTable);
    }
}

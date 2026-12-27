using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private List<InteractionRow> promptRows = [];
    // The latest prompt participates in inspector navigation but not in the paged list.
    private int PinnedPromptCount => ChatUi.Latest is not null ? 1 : 0;
    private double? completePeriodCost;

    private Action? refreshPromptList;

    private void ClearChatSummary()
    {
        refreshPromptList = null;
        promptRows = [];
        ChatUi.ClearSkill.Visibility = Visibility.Collapsed;
        ChatUi.ShowSummary(null, null, false);
        ChatUi.SetSummaries(null);
        ChatUi.ClearInterval.Visibility = Visibility.Collapsed;
        ChatUi.ChatFooter.Visibility = Visibility.Collapsed;
    }

    private void FilterBySkill(string? skill)
    {
        var directory = hierarchySelections[activeProvider].Directory;
        directory.SetSkill(directory.SelectedSkill == skill ? null : skill);
        Current.PromptsPager.Reset();
        CloseInteractionDetail(this, new RoutedEventArgs());
        refreshPromptList?.Invoke();
        ChatUi.ChatPromptsHeading.BringIntoView();
    }

    private void SearchInteractions(object sender, TextChangedEventArgs e)
    {
        if (updatingSessionPicker || ChatUi.InteractionsGrid is null || Current.PendingSession is not null) return;
        searchDebounce.Stop();
        searchDebounce.Start();
    }

    private void RenderInteractions()
    {
        var state = Current;
        if (state.PendingSession is not null || ActiveSessionOption(state) is not { } session ||
            session.Reference != state.CurrentInteractions.Text("selectedSession"))
        {
            ChatUi.InteractionsGrid.ItemsSource = null;
            if (ChatUi.ChatContent is null || ActivityUi.ChatState is null) return;
            ChatUi.ChatContent.Visibility = Visibility.Collapsed;
            ClearChatSummary();
            SyncAggregatePool();
            if (activeModalPrompt?.ChatRow is not null)
                CloseInteractionDetail(this, new RoutedEventArgs());
            if (ActiveSessionOption(state) is not null)
                SetChatStatus(state.CurrentInteractions.ValueKind == JsonValueKind.Undefined ? "Buscando chats…" : "Cargando chat…");
            else
                SetChatStatus(null);
            return;
        }
        var request = Journey.OpenPrompt;
        Journey.OpenPrompt = null;
        ChatUi.ChatContent.Visibility = Visibility.Visible;
        SetChatStatus(state.Kind == ProviderKind.Antigravity && state.LatestSample?.AccountScope is null
            ? "Cuenta sin verificar. La cuota disponible se muestra en Resumen."
            : state.CurrentInteractions.Get("projectCatalogStale").ValueKind == JsonValueKind.True
                ? "Catálogo de proyectos pendiente de actualizar." : null);
        var allTurns = state.CurrentInteractions.Rows("turns").ToArray();
        chatPools = state.Kind == ProviderKind.Antigravity ? ChatPoolOptions.FromTurns(allTurns) : default;
        var chatChanged = state.SelectedChatBlockSession != session.Reference;
        if (chatChanged)
        {
            CloseInteractionDetail(this, new RoutedEventArgs());
            ChatUi.ShowTable(false);
            state.SelectedChatBlockSession = session.Reference;
            state.PromptsPager.Reset();
            state.ToolsPager.Reset();
            state.RequestsPager.Reset();
            if (chatPools.Single is { } single && state.QuotaFor(single).Any && single != AggregatePool)
                SelectAggregatePool(single);
        }

        // The incoming chat may use a different quota group and set of available windows.
        SyncWindowMode(state);
        if (chatChanged && state.Kind == ProviderKind.Antigravity) RenderActivityScopeTree(state);

        var pool = SelectedChatQuotaPool();
        var quota = ChatQuota();
        var useWeekly = !quota.HasFiveHours || (quota.HasWeekly && ActivityWindowMinutes == 10080);
        ChatUi.SetQuotaVisibility(quota.Any);
        ActivitySingleChatView.SetHeading(ChatUi.PromptQuotaColumn, useWeekly ? "Semanal" : "Cuota 5 h");
        var block = RenderSessionQuota(state, quota, useWeekly, session);

        var activeBlock = state.SelectedChatBlock;
        var calendar = activeBlock is { CalendarWeek: true } ? CalendarTurnIds(activeBlock, session.Reference) : null;
        var rows = ChatPromptRows.Build(allTurns, pool, useWeekly, block, activeBlock, calendar);
        var directory = hierarchySelections[activeProvider].Directory;
        var withSkills = rows.Count(r => r.Skills.Length != 0);
        ChatUi.SetSkillVisibility(withSkills > 0);
        if ((!quota.Any && interactionSortColumn == nameof(InteractionRow.Quota)) ||
            (withSkills == 0 && interactionSortColumn == nameof(InteractionRow.SkillCount)))
        {
            interactionSortColumn = nameof(InteractionRow.At);
            interactionSortDirection = ListSortDirection.Descending;
        }
        if (Journey.RestorePrompts is { } restore && restore.Session == session.Reference)
        {
            state.PromptsPager.Page = restore.Page;
            Journey.RestorePrompts = null;
        }
        // The chart, inspector denominator and summaries cover the full period.
        // Search, sort and pagination only replace the visible prompt list.
        var period = rows.Length == 0 ? null : ChatUi.ChatPeriods.SelectedPeriod;
        var through = state.CurrentInteractions.Date("through");
        var series = ChatQuotaSeries.Create(period, rows, through);
        var last = period is null ? null : rows.MaxBy(row => row.At);
        var partialQuota = session.Partial || rows.Any(r => !r.Quota.Complete && r.Quota.Estimate is null);
        var exactPool = state.Kind == ProviderKind.Codex ? "codex" : pool;
        var history = new Lazy<Dictionary<(string, string?), ModelQuotaHistory>>(
            () => ModelQuotaHistory.ForChat(allTurns, exactPool, useWeekly, through));
        var skills = SkillHistory.Chat(rows, session, activeBlock);
        if (directory.ChatInterval is { } saved &&
            (saved.Window != period?.Key || saved.Daily != series.Buckets?.Daily || saved.Index >= series.Increments.Length))
            directory.ChatInterval = null;

        void SelectInterval(int? index)
        {
            if (period is null || Current != state || state.SelectedChatBlock?.Key != period.Key) return;
            directory.ChatInterval = index is { } i && directory.ChatInterval?.Index != i && series.Buckets is { } buckets
                ? (period.Key, buckets.Daily, i) : null;
            state.PromptsPager.Reset();
            CloseInteractionDetail(this, new RoutedEventArgs());
            refreshPromptList?.Invoke();
            ChatUi.ChatPromptsHeading.BringIntoView();
        }

        ChatUi.SetChart(series, series.Buckets is null ? null : SelectInterval);
        RenderPromptTotals(rows, session.Partial, quota.Any && partialQuota, period);
        var updateSummaries = true;
        string? summarySkill = null;
        refreshPromptList = () =>
        {
            var selectedSkill = directory.ResolveSkill(skills.Skills);
            if (updateSummaries || summarySkill != selectedSkill)
            {
                updateSummaries = false;
                summarySkill = selectedSkill;
                ChatUi.SetSummaries(rows.Length == 0 ? null : HierarchyRenderer.ChatSummaries(rows, useWeekly, directory,
                    model => history.Value.GetValueOrDefault((model.Model, model.Effort)), skills, FilterBySkill, session.Partial, quota.Any));
            }
            var query = ChatUi.SearchBox.Text.Trim();
            var interval = directory.ChatInterval?.Index;
            var filtering = selectedSkill is not null || query.Length != 0 || interval.HasValue;
            var latest = filtering ? null : last;
            ChatUi.ClearSkill.Visibility = VisibleWhen(selectedSkill is not null);
            ChatUi.SkillFilterName.Text = selectedSkill ?? "";
            ChatUi.ClearInterval.Visibility = VisibleWhen(interval.HasValue);
            if (interval is { } index && period is not null)
                ChatUi.IntervalLabel.Text = series.IntervalLabel(period, index);
            promptRows = OrderInteractions(!filtering ? rows : rows.Where(row =>
                (interval is null || series.Buckets?.Index(row.At) == interval) &&
                (selectedSkill is null || row.Skills.Any(skill => skill.Name.Equals(selectedSkill, StringComparison.OrdinalIgnoreCase))) &&
                (query.Length == 0 || ChatPromptRows.Matches(row, query))), latest);
            ChatUi.ShowSummary(period, latest is null ? null : new PromptPreview(latest), partialQuota, series);
            RenderPromptCount(rows.Length, session.Partial, quota.Any, latest != null);
            RenderPromptPage();
        };
        refreshPromptList();
        // The monitor can answer after a navigation or a reset. Never open the same
        // reference in a different account, chat, group or quota window.
        if (request is null || activePage != "activity" || request.Account != state.AccountScope || request.Session != session.Reference ||
            request.Pool != pool || request.Period is not null && request.Period != activeBlock?.Key) return;
        if (promptRows.Find(r => r.Key == request.Key) is { } requested)
            OpenPromptModalFromChatRow(requested, refreshPage: true);
        else SetChatStatus("Este prompt ya no figura en el período seleccionado.");
    }

    private void InspectPrompt(string key)
    {
        if (promptRows.Find(row => row.Key == key) is { } row) OpenPromptModalFromChatRow(row);
    }

    private void RenderPromptPage()
    {
        var state = Current;
        var selected = state.PromptDetailOpen ? activeModalPrompt?.Key : null;
        var currentIndex = selected is null ? -1 : promptRows.FindIndex(row => row.Key == selected);
        var pinned = PinnedPromptCount;
        if (currentIndex >= 0) state.PromptsPager.Page = Math.Max(0, currentIndex - pinned) / state.PromptsPager.PageSize;
        var count = promptRows.Count - pinned;
        var (pageRows, _) = state.PromptsPager.Slice(promptRows, pinned);

        var grid = ChatUi.InteractionsGrid;
        grid.ItemsSource = pageRows;
        if (currentIndex >= 0)
        {
            var current = promptRows[currentIndex];
            grid.SelectedItem = currentIndex < pinned ? null : current;
        }
        else if (selected is not null)
        {
            CloseInteractionDetail(this, new RoutedEventArgs());
        }
        UpdateSelectedInteractionDetail();
        ShowInteractionSort();

        grid.Visibility = VisibleWhen(count > 0);
        ChatUi.ExpandPrompts.Visibility = VisibleWhen(count > 0 || grid.HeadersVisibility == DataGridHeadersVisibility.Column);
        var pager = ChatUi.PromptsPager;
        pager.Children.Clear();
        HierarchyRenderer.AddPageButtons(pager, "prompts", state.PromptsPager, count, () =>
        {
            CloseInteractionDetail(this, new RoutedEventArgs());
            RenderPromptPage();
        });
        pager.Visibility = VisibleWhen(pager.Children.Count > 0);
        ChatUi.ChatPromptsCount.Visibility = VisibleWhen(pager.Children.Count == 0);
        ChatUi.PromptsPageHint.Visibility = VisibleWhen(count == 0);
        ChatUi.PromptsPageHint.Text = pinned == 1 ? "Este es el único prompt del período."
            : ChatUi.ClearInterval.Visibility == Visibility.Visible ? "No hay prompts que coincidan en este tramo."
            : !string.IsNullOrWhiteSpace(ChatUi.SearchBox.Text) ? "No hay prompts que coincidan con la búsqueda."
            : state.SelectedChatBlock is not null ? "Sin prompts en este período. Elegí otro o consultá todo el historial."
            : "Este chat todavía no tiene prompts.";
    }

    private void RenderPromptCount(int total, bool incomplete, bool hasQuota, bool pinned)
    {
        var rows = promptRows;
        ChatUi.ChatPromptsHeading.Text = !pinned ? "Prompts" : total == 1 ? "1 prompt" : "Prompts anteriores";
        ChatUi.ChatPromptsCount.Text = pinned ? "" : rows.Count == total
            ? CountLabel(total, "prompt") : $"{Number(rows.Count)} de {Number(total)}";
        var hints = new List<string>();
        if (rows.Count > 0 && hasQuota)
        {
            hints.Add($"{Number(rows.Count(r => r.Quota.Complete))} con medición completa");
            var estimated = rows.Count(r => r.Quota.Estimate != null);
            if (estimated > 0) hints.Add($"{Number(estimated)} con estimación");
            var partialRows = rows.Count(r => r.Quota.Partial);
            if (partialRows > 0) hints.Add(CountLabel(partialRows, "medición parcial", "mediciones parciales"));
        }
        if (incomplete) hints.Add("Historial parcial");
        if (rows.Any(row => row.Count.HasValue)) hints.Add($"{CountLabel(rows.Sum(r => r.Count ?? 0), "llamada")} al modelo");
        if (rows.Any(row => row.TotalTokens.HasValue)) hints.Add($"{ShortNumber(rows.Sum(r => r.TotalTokens))} tokens registrados");
        ChatUi.ChatPromptsHeading.ToolTip = hints.Count > 0 ? string.Join(Environment.NewLine, hints) : null;
    }

    private void RenderPromptTotals(InteractionRow[] rows, bool incomplete, bool partialQuota, ActivityPeriod? period)
    {
        var usage = UsageTotals.Sum(rows.Select(UsageTotals.From), incomplete);
        var priced = usage.Cost.HasValue;
        completePeriodCost = usage.PartialCost ? null : usage.Cost;
        var notes = new List<string>();
        if (period?.Estimated > 0) notes.Add("≈ indica que el total incluye estimaciones.");
        else if (rows.Any(r => r.Quota.Estimate != null)) notes.Add("≈ indica una estimación.");
        if (incomplete) notes.Add("Historial parcial.");
        if (partialQuota && period?.DisplayValue is not null) notes.Add("La medición de cuota es parcial.");
        if (usage.PartialCost || usage.PartialTokens) notes.Add(HierarchyRenderer.PartialUsageNote(usage.PartialCost, usage.PartialTokens));
        ChatUi.Legend.Text = string.Join(" ", notes);
        ChatUi.ChatNotes.Visibility = VisibleWhen(notes.Count > 0);
        ChatUi.ApiLegend.Visibility = VisibleWhen(priced);
        ChatUi.ChatFooter.Visibility = VisibleWhen(rows.Length > 0 && (notes.Count > 0 || priced));
    }

    private void SortInteractions(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var column = e.Column.SortMemberPath;
        interactionSortDirection = interactionSortColumn == column
            ? interactionSortDirection == ListSortDirection.Descending ? ListSortDirection.Ascending : ListSortDirection.Descending
            : column is nameof(InteractionRow.At) or nameof(InteractionRow.Quota) or nameof(InteractionRow.DurationMs)
                or nameof(InteractionRow.CostUsd) or nameof(InteractionRow.TotalTokens) or nameof(InteractionRow.SkillCount)
                ? ListSortDirection.Descending : ListSortDirection.Ascending;
        interactionSortColumn = column;
        ReorderPrompts();
    }

    private void ResetInteractionSort(object sender, RoutedEventArgs e)
    {
        interactionSortColumn = nameof(InteractionRow.At);
        interactionSortDirection = ListSortDirection.Descending;
        ReorderPrompts();
    }

    private void ReorderPrompts()
    {
        Current.PromptsPager.Reset();
        promptRows = OrderInteractions(promptRows, ChatUi.Latest?.Row);
        RenderPromptPage();
    }

    private void ShowInteractionSort()
    {
        foreach (var column in ChatUi.InteractionsGrid.Columns)
        {
            var selected = column.SortMemberPath == interactionSortColumn;
            column.SortDirection = selected ? interactionSortDirection : null;
            if (column.Header is string text) ActivitySingleChatView.SetHeading(column, text.TrimEnd(' ', '↑', '↓'));
        }
        var direction = interactionSortDirection == ListSortDirection.Descending;
        var byDate = interactionSortColumn == nameof(InteractionRow.At);
        ChatUi.ResetInteractionSortButton.Visibility = byDate && direction ? Visibility.Collapsed : Visibility.Visible;
        if ((!byDate || !direction) && ChatUi.InteractionsGrid.HeadersVisibility != DataGridHeadersVisibility.Column)
            ChatUi.ShowTable(true);
    }

    private List<InteractionRow> OrderInteractions(IEnumerable<InteractionRow> rows, InteractionRow? latest)
    {
        var ordered = SortInteractionsByColumn(latest is null ? rows : rows.Where(r => !ReferenceEquals(r, latest)));
        if (latest is not null) ordered.Insert(0, latest);
        return ordered;
    }

    private List<InteractionRow> SortInteractionsByColumn(IEnumerable<InteractionRow> rows) => interactionSortColumn switch
    {
        nameof(InteractionRow.Label) => SortRows(rows, row => row.Label, TextOrder),
        nameof(InteractionRow.Quota) => SortRows(rows, row => row.Quota.Attributed),
        nameof(InteractionRow.DurationMs) => SortRows(rows, row => row.DurationMs),
        nameof(InteractionRow.CostUsd) => SortRows(rows, row => row.CostUsd),
        nameof(InteractionRow.SkillCount) => SortRows(rows, row => row.SkillCount),
        nameof(InteractionRow.TotalTokens) => SortRows(rows, row => row.TotalTokens),
        _ => SortRows(rows, row => row.At),
    };

    private List<InteractionRow> SortRows<T>(IEnumerable<InteractionRow> rows, Func<InteractionRow, T> key,
        IComparer<T>? comparer = null)
    {
        var presentFirst = rows.Select(row => (Row: row, Key: key(row))).OrderBy(item => item.Key is null);
        var ranked = interactionSortDirection == ListSortDirection.Descending
            ? presentFirst.ThenByDescending(item => item.Key, comparer)
            : presentFirst.ThenBy(item => item.Key, comparer);
        return ranked.ThenByDescending(item => item.Row.At).Select(item => item.Row).ToList();
    }
}

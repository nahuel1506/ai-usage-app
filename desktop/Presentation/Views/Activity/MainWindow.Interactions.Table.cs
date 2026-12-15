using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private List<InteractionRow> promptRows = [];
    private double? completePeriodCost;

    private void ClearChatSkills()
    {
        ChatUi.ClearSkill.Visibility = Visibility.Collapsed;
        ChatUi.ChatSkills.Children.Clear();
    }

    private void FilterBySkill(string? skill)
    {
        var directory = hierarchySelections[activeProvider].Directory;
        directory.SetSkill(directory.SelectedSkill == skill ? null : skill);
        Current.PromptsPager.Reset();
        ChatUi.CloseInspector();
        RenderInteractions();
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
            promptRows = [];
            ChatUi.CloseInspector();
            ChatUi.InteractionsGrid.ItemsSource = null;
            if (ChatUi.ChatContent is null || ActivityUi.ChatState is null) return;
            ChatUi.ChatContent.Visibility = Visibility.Collapsed;
            ChatUi.ChatModels.Children.Clear();
            ClearChatSkills();
            SyncAggregatePool();
            if (activeModalPrompt?.ChatRow is not null)
                CloseInteractionDetail(this, new RoutedEventArgs());
            if (ActiveSessionOption(state) is not null)
                SetChatStatus(state.CurrentInteractions.ValueKind == JsonValueKind.Undefined ? "Buscando chats…" : "Cargando chat…");
            else
                SetChatStatus(null);
            return;
        }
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
            ChatUi.CloseInspector();
            state.SelectedChatBlockSession = session.Reference;
            state.PromptsPager.Reset();
            state.ToolsPager.Reset();
            state.RequestsPager.Reset();
            state.PromptDetailOpen = false;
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
        var skills = SkillUsage.Rank(rows);
        var selectedSkill = directory.ResolveSkill(skills);
        ChatUi.SetSkillVisibility(skills.Length > 0);
        if ((!quota.Any && interactionSortColumn == nameof(InteractionRow.Quota)) ||
            (skills.Length == 0 && interactionSortColumn == nameof(InteractionRow.SkillCount)))
        {
            interactionSortColumn = nameof(InteractionRow.At);
            interactionSortDirection = ListSortDirection.Descending;
        }
        ChatUi.ClearSkill.Visibility = VisibleWhen(selectedSkill is not null);
        ChatUi.SkillFilterName.Text = selectedSkill ?? "";
        if (Journey.RestorePrompts is { } restore && restore.Session == session.Reference)
        {
            state.PromptsPager.Page = restore.Page;
            Journey.RestorePrompts = null;
        }
        var query = ChatUi.SearchBox.Text.Trim();
        var filtering = selectedSkill is not null || query.Length != 0;
        var allRows = promptRows = OrderInteractions(!filtering ? rows : rows.Where(row =>
            (selectedSkill is null || row.Skills.Any(skill => skill.Name.Equals(selectedSkill, StringComparison.OrdinalIgnoreCase))) &&
            (query.Length == 0 || ChatPromptRows.Matches(row, query))));
        ChatUi.MaximumQuota = rows.Max(r => r.Quota.Attributed) ?? 1;
        RenderChatSummary(allRows, rows, session.Partial, quota.Any);
        RenderPromptPage();

        // Search and paging apply only to the list. The table describes the whole selected period.
        var models = AccountModelUsage.Group(rows);
        var exactPool = state.Kind == ProviderKind.Codex ? "codex" : pool;
        var through = state.CurrentInteractions.Date("through");
        var history = new Lazy<Dictionary<(string, string?), ModelQuotaHistory>>(
            () => ModelQuotaHistory.ForChat(allTurns, exactPool, useWeekly, through));
        var pager = directory.Models;
        var scope = !filtering ? null : activeBlock is null ? "Todo el historial" : "Período completo";
        void RenderModels()
        {
            ChatUi.ChatModels.Children.Clear();
            if (models.Length > 0)
                HierarchyRenderer.AccountModels(ChatUi.ChatModels, models, pager, RenderModels, quota.Any, scope,
                    weekly: useWeekly, history: model => history.Value.GetValueOrDefault((model.Model, model.Effort)));
        }
        RenderModels();
        HierarchyRenderer.ChatSkills(ChatUi.ChatSkills, skills, rows.Count(r => r.Skills.Length > 0),
            rows.Length, directory.Skills, selectedSkill, FilterBySkill);
    }

    private void InspectPrompt(InteractionRow row)
    {
        var index = promptRows.FindIndex(r => r.Key == row.Key);
        if (index < 0) return;
        ChatUi.ShowInspector(new(row, ChatQuota(), index, promptRows.Count, completePeriodCost));
        if (Grid.GetRow(ChatUi.Inspector) == 1)
            ChatUi.Inspector.BringIntoView();
    }

    private void MoveInspector(int delta)
    {
        var current = promptRows.FindIndex(row => row.Key == ChatUi.InspectedKey);
        var next = current + delta;
        if (current < 0 || next < 0 || next >= promptRows.Count) return;
        RenderPromptPage(promptRows[next].Key);
    }

    private void RenderPromptPage(string? target = null)
    {
        var state = Current;
        var selected = target ?? (state.PromptDetailOpen ? activeModalPrompt?.ChatRow?.Key : ChatUi.InspectedKey);
        var currentIndex = selected is null ? -1 : promptRows.FindIndex(row => row.Key == selected);
        if (currentIndex >= 0) state.PromptsPager.Page = currentIndex / state.PromptsPager.PageSize;
        var (pageRows, _) = state.PromptsPager.Slice(promptRows);

        var grid = ChatUi.InteractionsGrid;
        grid.ItemsSource = pageRows;
        if (currentIndex >= 0)
        {
            var current = promptRows[currentIndex];
            grid.SelectedItem = current;
            if (ChatUi.InspectedKey is not null)
                ChatUi.ShowInspector(new(current, ChatQuota(), currentIndex, promptRows.Count, completePeriodCost));
        }
        else if (selected is not null)
        {
            ChatUi.CloseInspector();
            if (state.PromptDetailOpen) CloseInteractionDetail(this, new RoutedEventArgs());
        }
        UpdateSelectedInteractionDetail();
        ShowInteractionSort();

        grid.Visibility = VisibleWhen(promptRows.Count > 0);
        var pager = ChatUi.PromptsPagerBottom;
        pager.Children.Clear();
        HierarchyRenderer.AddPageButtons(pager, "prompts", state.PromptsPager, promptRows.Count, () =>
        {
            ChatUi.CloseInspector();
            RenderPromptPage();
        });
        pager.Visibility = VisibleWhen(pager.Children.Count > 0);
        ChatUi.PromptsPageHint.Visibility = VisibleWhen(promptRows.Count == 0);
        ChatUi.PromptsPageHint.Text = !string.IsNullOrWhiteSpace(ChatUi.SearchBox.Text) ? "No hay prompts que coincidan con la búsqueda."
            : state.SelectedChatBlock is not null ? "Sin prompts en este período. Elegí otro o consultá todo el historial."
            : "Este chat todavía no tiene prompts.";
    }

    private void RenderChatSummary(IReadOnlyList<InteractionRow> rows, InteractionRow[] period, bool incomplete, bool hasQuota)
    {
        var total = period.Length;
        var count = rows.Count == total ? Number(total) : $"{Number(rows.Count)} de {Number(total)}";
        ChatUi.ChatPromptsHeading.Text = $"{count} " + (total == 1 ? "prompt" : "prompts");
        var hints = new List<string>();
        if (rows.Count > 0 && hasQuota)
        {
            hints.Add($"{Number(rows.Count(r => r.Quota.Complete))} con medición completa");
            var estimated = rows.Count(r => r.Quota.Estimate != null);
            if (estimated > 0) hints.Add($"{Number(estimated)} con estimación");
            var partialRows = rows.Count(r => r.Quota.Status == "Parcial");
            if (partialRows > 0) hints.Add(partialRows == 1 ? "1 medición parcial" : $"{Number(partialRows)} mediciones parciales");
        }
        if (incomplete) hints.Add("Historial parcial");
        if (rows.Any(row => row.Count.HasValue)) hints.Add($"{Number(rows.Sum(r => r.Count ?? 0))} llamadas al modelo");
        if (rows.Any(row => row.TokensShort != "—")) hints.Add($"{ShortNumber(rows.Sum(r => r.TotalTokens))} tokens registrados");
        ChatUi.ChatPromptsHeading.ToolTip = hints.Count > 0 ? string.Join(Environment.NewLine, hints) : null;

        // Like the period ribbon, this subtotal is independent of search and pagination.
        var partial = incomplete || period.Any(r => r.CostUsd is null || r.PartialCost);
        double? cost = period.Any(r => r.CostUsd.HasValue) ? period.Sum(r => r.CostUsd) : null;
        completePeriodCost = partial ? null : cost;
        ChatUi.Legend.Text = HierarchyRenderer.QuotaLegend(hasQuota && period.Any(r => r.Quota.Estimate != null),
            period.Any(r => r.PartialCost), cost.HasValue);
        ChatUi.Legend.Visibility = VisibleWhen(ChatUi.Legend.Text.Length > 0);
        ChatUi.ApiTotal.Text = cost is null ? "—" : $"US{Money(cost)}" + (partial ? " · parcial" : "");
        ChatUi.ApiSummary.ToolTip = cost is null ? "No hay precios para este período."
            : partial ? "Subtotal del período. Faltan llamadas o tarifas."
            : "Costo estimado por API de todos los prompts del período. No es un cargo.";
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
        promptRows = OrderInteractions(promptRows);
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
    }

    private List<InteractionRow> OrderInteractions(IEnumerable<InteractionRow> rows) => interactionSortColumn switch
    {
        nameof(InteractionRow.Label) => SortRows(rows, row => row.Label, TextOrder),
        nameof(InteractionRow.Quota) => SortRows(rows, row => row.Quota.Attributed),
        nameof(InteractionRow.DurationMs) => SortRows(rows, row => row.DurationMs),
        nameof(InteractionRow.CostUsd) => SortRows(rows, row => row.CostUsd),
        nameof(InteractionRow.SkillCount) => SortRows(rows, row => row.SkillCount),
        nameof(InteractionRow.TotalTokens) => SortRows(rows, row => row.TokensShort == "—" ? (long?)null : row.TotalTokens),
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

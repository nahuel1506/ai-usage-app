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
            ChatUi.InteractionsGrid.ItemsSource = null;
            if (ChatUi.ChatContent is null || ActivityUi.ChatState is null) return;
            ChatUi.ChatContent.Visibility = Visibility.Collapsed;
            ChatUi.ChatModels.Children.Clear();
            SyncAggregatePool();
            if (activeModalPrompt?.ChatRow is not null)
                CloseInteractionDetail(this, new RoutedEventArgs());
            ChatUi.InteractionCoverage.Text = "";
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
        if (!quota.Any && interactionSortColumn is nameof(InteractionRow.Quota) or "Quota.Status")
        {
            interactionSortColumn = nameof(InteractionRow.At);
            interactionSortDirection = ListSortDirection.Descending;
        }
        var block = RenderSessionQuota(state, quota, useWeekly, session);

        var activeBlock = state.SelectedChatBlock;
        var calendar = activeBlock is { CalendarWeek: true } ? CalendarTurnIds(activeBlock, session.Reference) : null;
        var rows = ChatPromptRows.Build(allTurns, pool, useWeekly, block, activeBlock, calendar);
        if (Journey.RestorePrompts is { } restore && restore.Session == session.Reference)
        {
            state.PromptsPager.Page = restore.Page;
            Journey.RestorePrompts = null;
        }
        var query = ChatUi.SearchBox.Text.Trim();
        var allRows = promptRows = OrderInteractions(query.Length == 0 ? rows : rows.Where(row => ChatPromptRows.Matches(row, query)));
        var date = allRows.FirstOrDefault()?.At?.LocalDateTime.Date;
        var singleDate = date.HasValue && allRows.All(row => row.At?.LocalDateTime.Date == date);
        ChatUi.SetPromptDate(singleDate);
        if (singleDate)
            for (var i = 0; i < allRows.Count; i++)
                allRows[i] = allRows[i] with { Time = allRows[i].At!.Value.LocalDateTime.ToString("HH:mm", Locale) };
        RenderChatSummary(allRows, rows.Length, session.Partial, quota.Any);
        RenderPromptPage();

        // Search and paging apply only to the list. The table describes the whole selected period.
        var models = AccountModelUsage.Group(rows);
        var exactPool = state.Kind == ProviderKind.Codex ? "codex" : pool;
        var through = state.CurrentInteractions.Date("through");
        var history = new Lazy<Dictionary<(string, string?), ModelQuotaHistory>>(
            () => ModelQuotaHistory.ForChat(allTurns, exactPool, useWeekly, through));
        var pager = hierarchySelections[activeProvider].Directory.Models;
        var scope = query.Length == 0 ? null : activeBlock is null ? "Todo el historial" : "Período completo";
        void RenderModels()
        {
            ChatUi.ChatModels.Children.Clear();
            if (models.Length > 0)
                HierarchyRenderer.AccountModels(ChatUi.ChatModels, models, pager, RenderModels, quota.Any, scope,
                    weekly: useWeekly, history: model => history.Value.GetValueOrDefault((model.Model, model.Effort)));
        }
        RenderModels();
    }

    private void RenderPromptPage()
    {
        var state = Current;
        var selected = state.PromptDetailOpen ? activeModalPrompt?.ChatRow?.Key : null;
        if (selected is not null && promptRows.FindIndex(row => row.Key == selected) is >= 0 and var currentIndex)
            state.PromptsPager.Page = currentIndex / state.PromptsPager.PageSize;
        var (pageRows, _) = state.PromptsPager.Slice(promptRows);

        var grid = ChatUi.InteractionsGrid;
        grid.ItemsSource = pageRows;
        if (selected is not null)
        {
            grid.SelectedItem = Array.Find(pageRows, row => row.Key == selected);
            if (grid.SelectedItem is null) CloseInteractionDetail(this, new RoutedEventArgs());
        }
        UpdateSelectedInteractionDetail();
        ShowInteractionSort();

        grid.Visibility = VisibleWhen(promptRows.Count > 0);
        var pager = ChatUi.PromptsPagerBottom;
        pager.Children.Clear();
        HierarchyRenderer.AddPageButtons(pager, "prompts", state.PromptsPager, promptRows.Count, RenderPromptPage);
        pager.Visibility = VisibleWhen(pager.Children.Count > 0);
        ChatUi.PromptsPageHint.Visibility = VisibleWhen(promptRows.Count == 0);
        ChatUi.PromptsPageHint.Text = !string.IsNullOrWhiteSpace(ChatUi.SearchBox.Text) ? "No hay prompts que coincidan con la búsqueda."
            : state.SelectedChatBlock is not null ? "Sin prompts en este período. Elegí otro o consultá todo el historial."
            : "Este chat todavía no tiene prompts.";
    }

    private void RenderChatSummary(IReadOnlyList<InteractionRow> rows, int total, bool incomplete, bool hasQuota)
    {
        var count = rows.Count == total ? Number(total) : $"{Number(rows.Count)} de {Number(total)}";
        ChatUi.ChatPromptsHeading.Text = $"{count} " + (total == 1 ? "prompt" : "prompts");
        var context = new List<string>();
        var hints = new List<string>();
        if (rows.Count > 0 && hasQuota)
        {
            context.Add($"{Number(rows.Count(r => r.Quota.Complete))} con medición completa");
            var partial = rows.Count(r => r.Quota.Status == "Parcial");
            if (partial > 0) hints.Add(partial == 1 ? "1 medición parcial" : $"{Number(partial)} mediciones parciales");
        }
        if (incomplete) context.Add("Historial parcial");
        if (rows.Any(row => row.Count.HasValue)) hints.Add($"{Number(rows.Sum(r => r.Count ?? 0))} llamadas al modelo");
        if (rows.Any(row => row.TokensShort != "—")) hints.Add($"{ShortNumber(rows.Sum(r => r.TotalTokens))} tokens registrados");
        if (rows.Any(row => row.CostUsd.HasValue)) hints.Add($"Equivalente API estimado {Money(rows.Sum(r => r.CostUsd))}");
        ChatUi.InteractionCoverage.Text = string.Join(" · ", context);
        ChatUi.InteractionCoverage.Visibility = VisibleWhen(context.Count > 0);
        ChatUi.ChatPromptsHeading.ToolTip = ChatUi.InteractionCoverage.ToolTip =
            hints.Count > 0 ? string.Join(Environment.NewLine, hints) : null;
    }

    private void SortInteractions(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var column = e.Column.SortMemberPath;
        interactionSortDirection = interactionSortColumn == column
            ? interactionSortDirection == ListSortDirection.Descending ? ListSortDirection.Ascending : ListSortDirection.Descending
            : column is nameof(InteractionRow.At) or nameof(InteractionRow.Quota) or nameof(InteractionRow.DurationMs)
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
        nameof(InteractionRow.Quota) => SortRows(rows, row => row.Quota.Value),
        nameof(InteractionRow.DurationMs) => SortRows(rows, row => row.DurationMs),
        "Quota.Status" => SortRows(rows, row => row.Quota.DisplayStatus, TextOrder),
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

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Presentation.Charts;

namespace QuotaLab.Presentation.Views.Activity;

public partial class ActivitySingleChatView : UserControl
{
    public ActivitySingleChatView()
    {
        InitializeComponent();
        ChatCurve.ReadoutChanged += value => CurveValue.Text = value ?? "";
        ChatDial.Content = Measurement.Dial();
        AutomationProperties.SetName(ChatRing, "Cuota del chat por prompt");
        Measurement.Changed += _ => HighlightPrompts();
        PreviewKeyDown += Measurement.HandleEscape;
        LastPromptButton.MouseEnter += (_, _) => Measurement.Preview(PromptIndex(Latest?.Row));
        LastPromptButton.MouseLeave += (_, _) => Measurement.Preview(null);
        LastPromptButton.IsKeyboardFocusWithinChanged += (_, _) =>
            Measurement.Preview(LastPromptButton.IsKeyboardFocusWithin ? PromptIndex(Latest?.Row) : null);
    }

    internal ActivityRing ChatRing => Measurement.Ring;
    internal TextBlock ChatTotalAmount => Measurement.Amount;
    internal event Action<string>? PromptRequested;
    internal PromptPreview? Latest { get; private set; }
    private ActivityPeriod? summaryPeriod;
    private object? pressedPrompt;

    // Selection alone (arrows, sorting, refresh or page restoration) never opens a modal.
    private object? RowAt(object source) => source is DependencyObject element
        ? (ItemsControl.ContainerFromElement(InteractionsGrid, element) as DataGridRow)?.Item : null;

    private void BeginPromptClick(object sender, MouseButtonEventArgs e)
    {
        pressedPrompt = RowAt(e.OriginalSource);
        if (pressedPrompt is not null) e.Handled = true;
    }

    private void OpenClickedPrompt(object sender, MouseButtonEventArgs e)
    {
        var pressed = pressedPrompt;
        pressedPrompt = null;
        if (pressed is null || !ReferenceEquals(pressed, RowAt(e.OriginalSource))) return;
        e.Handled = true;
        InteractionsGrid.Focus();
        InteractionsGrid.SelectedItem = pressed;
        if (InteractionsGrid.SelectedValue is string key) PromptRequested?.Invoke(key);
    }

    // The grid has no vertical viewport. Let the surrounding page handle the wheel.
    private void ScrollPage(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }

    private void HandlePromptKey(object sender, KeyEventArgs e)
    {
        if (e.KeyboardDevice.Modifiers != ModifierKeys.None || InteractionsGrid.SelectedValue is not string key) return;
        if (e.Key == Key.Escape) InteractionsGrid.UnselectAll();
        else if (e.Key is Key.Enter or Key.Space) PromptRequested?.Invoke(key);
        else return;
        e.Handled = true;
    }

    internal event RoutedEventHandler? HistoryRequested;
    internal event RoutedEventHandler? ResetInteractionSortRequested;
    internal event RoutedEventHandler? UseBenchmarkChatRequested;
    internal event DataGridSortingEventHandler? SortInteractionsRequested;
    internal event TextChangedEventHandler? SearchInteractionsRequested;

    private void ToggleHistory(object sender, RoutedEventArgs e) => HistoryRequested?.Invoke(sender, e);
    private void ResetInteractionSort(object sender, RoutedEventArgs e) => ResetInteractionSortRequested?.Invoke(sender, e);
    private void UseBenchmarkChat(object sender, RoutedEventArgs e) => UseBenchmarkChatRequested?.Invoke(sender, e);
    private void SortInteractions(object sender, DataGridSortingEventArgs e) => SortInteractionsRequested?.Invoke(sender, e);

    internal void SetHistory(bool hasPeriods, bool history, string heading)
    {
        HistoryButton.Visibility = hasPeriods ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(HistoryButton, history ? "Volver al período" : "Todo el historial");
        HistoryButton.ToolTip = history ? "Volver al período seleccionado" : "Ver todo el historial del chat";
        HistoryIcon.Data = (Geometry)FindResource(history ? "IconArrowLeftGeo" : "IconResetGeo");
        HistoryHeading.Text = heading;
        HistoryHeading.Visibility = history || !hasPeriods ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchInteractions(object sender, TextChangedEventArgs e)
    {
        if (SearchBox.Text.Length > 0) PromptSearch.Visibility = Visibility.Visible;
        SearchInteractionsRequested?.Invoke(sender, e);
    }

    private void OpenSearch(object sender, RoutedEventArgs e)
    {
        PromptSearch.Visibility = Visibility.Visible;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        ClearSearchBox(sender, e);
    }

    private void ClearSearchBox(object sender, RoutedEventArgs e)
    {
        CloseSearch();
        FindPrompt.Focus();
    }

    internal void CloseSearch()
    {
        SearchBox.Clear();
        PromptSearch.Visibility = Visibility.Collapsed;
    }

    private void InspectLatest(object sender, RoutedEventArgs e)
    {
        if (Latest is null) return;
        InteractionsGrid.UnselectAll();
        PromptRequested?.Invoke(Latest.Key);
    }

    private void ShowChatTotal(object sender, RoutedEventArgs e)
    {
        if (summaryPeriod is not { } period) return;
        var detail = new ActivityDetail();
        detail.Attribution(period.Value, period.Estimated ?? 0, Measurement.PartialPp);
        detail.Note(period.Hint);
        if (period.DisplayValue > period.Account + .005)
            detail.Note("La cuota atribuida supera la lectura de la cuenta. No se puede separar el resto del consumo.");
        detail.Show(ChatTotalButton, "Cómo se calculó", 306);
    }

    private Action<int?>? selectInterval;

    internal void SetChart(ChatQuotaSeries series, Action<int?>? select)
    {
        selectInterval = select;
        ChatCurve.SetSeries(series.Increments, series.Labels, series.FirstEstimatedIndex,
            select is null ? null : index => select(index), series.PromptCounts);
        ChatCurve.Visibility = series.Increments.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        CurveHint.Visibility = series.Increments.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RemoveInterval(object sender, RoutedEventArgs e) => selectInterval?.Invoke(null);

    internal void ShowSummary(ActivityPeriod? period, PromptPreview? latest, bool incomplete, ChatQuotaSeries? series = null)
    {
        Latest = latest;
        LastPromptButton.Visibility = latest is null ? Visibility.Collapsed : Visibility.Visible;
        ChatSummary.Visibility = period is null ? Visibility.Collapsed : Visibility.Visible;
        ArrangeJournal(Journal.ActualWidth);
        if (!ReferenceEquals(summaryPeriod, period) || !ReferenceEquals(summarySeries, series))
        {
            summaryPeriod = period;
            summarySeries = series;
            Measurement.Set(ChatQuotaSeries.Overview(period, series), series?.Segments ?? [], period?.Account);
        }
        else HighlightPrompts();
        if (period is null)
        {
            ChatCurve.SetSeries([], [], null);
            selectInterval = null;
            return;
        }

        var measured = period.DisplayValue.HasValue;
        ChatPeriodHeading.Text = period.Weekly ? "Cuota semanal" : "Cuota de 5 h";
        ChatRing.Visibility = measured || period.HasBalance ? Visibility.Visible : Visibility.Collapsed;
        CurveHint.Text = measured ? "Faltan datos para distribuir el total en el tiempo."
            : "No hay lecturas que permitan atribuir el consumo a este chat.";
        var explain = period.Estimated > 0 || period.DisplayValue > period.Account + .005 || incomplete && period.Hint.Length > 0;
        ChatTotalButton.Visibility = explain ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(ChatTotalButton, period.Description);
        ShowBalance(period);

        if (latest is null) return;
        var onlyPrompt = !incomplete && series is { Last: not null, Previous: null };
        LastPromptHeading.Text = onlyPrompt ? "Único prompt del período" : period.Current ? "Último prompt" : "Último del período";
        LastPromptAmount.Visibility = onlyPrompt ? Visibility.Collapsed : Visibility.Visible;
        LastPromptAmount.Text = latest.Amount;
        LastPromptAmount.FontSize = latest.Numeric ? 18 : 14;
        LastPromptStamp.Text = latest.Stamp;
        LastPromptDuration.Text = latest.Duration;
        LastDuration.Visibility = latest.Duration is not null ? Visibility.Visible : Visibility.Collapsed;
        LastPromptLabel.Text = latest.Label;
        LastPromptModel.Model = latest.Model;
        LastPromptModel.Effort = latest.Effort;
        LastPromptPrice.Text = latest.Price;
        AutomationProperties.SetHelpText(LastPromptButton, latest.Hint);
    }

    private ChatQuotaSeries? summarySeries;
    private int? PromptIndex(object? row) => summarySeries?.IndexOf(row);

    private void PreviewPromptRow(object sender, RoutedEventArgs e) => Measurement.Preview(PromptIndex(((DataGridRow)sender).Item));
    private void LeavePromptRow(object sender, RoutedEventArgs e) => Measurement.Preview(null);
    private void PreparePromptRow(object sender, DataGridRowEventArgs e) => MarkPrompt(e.Row);

    private void MarkPrompt(DataGridRow row)
    {
        var index = PromptIndex(row.Item);
        row.Tag = Measurement.Marker(index);
        if (index != null && Measurement.Active == index && row.Tag is Brush color) row.Foreground = color;
        else row.ClearValue(ForegroundProperty);
    }

    private void HighlightPrompts()
    {
        var index = PromptIndex(Latest?.Row);
        var color = Measurement.Marker(index);
        LastPromptMark.Fill = color;
        LastPromptMarker.Visibility = color == null ? Visibility.Collapsed : Visibility.Visible;
        LastPromptOutline.Stroke = Measurement.Active == index ? color : null;
        if (color != null && Measurement.Active == index) LastPromptLabel.Foreground = color;
        else LastPromptLabel.ClearValue(TextBlock.ForegroundProperty);
        // Only the current page has realized containers.
        for (int j = 0; j < InteractionsGrid.Items.Count; j++)
            if (InteractionsGrid.ItemContainerGenerator.ContainerFromIndex(j) is DataGridRow row) MarkPrompt(row);
    }

    private void ShowBalance(ActivityPeriod period)
    {
        // The rest of a chat's ring isn't the balance. Only an account reading establishes it.
        var showUse = period.HasBalance && (period.DisplayValue is null || period.Account - period.DisplayValue >= .005);
        AccountKey.Visibility = period.HasBalance ? Visibility.Visible : Visibility.Collapsed;
        ChatUsed.Visibility = showUse ? Visibility.Visible : Visibility.Collapsed;
        ChatUsed.Text = showUse ? $"Cuenta · {period.AccountLabel} {(period.Current ? "en uso" : "usado")}" : "";
        ChatBalance.Text = period.HasBalance ? ActivityPeriod.BalanceLabel(period.Account, period.Current) : "";
    }

    internal void SetSummaries(FrameworkElement? summaries)
    {
        ChatDetails.Content = summaries;
        ChatDetails.Visibility = summaries is null ? Visibility.Collapsed : Visibility.Visible;
        ArrangeSections(ChatLayout.ActualWidth);
    }

    private void ToggleColumns(object sender, RoutedEventArgs e)
    {
        var expanded = !Selector.GetIsSelected(ExpandPrompts);
        ShowTable(expanded);
        if (!expanded && ResetInteractionSortButton.Visibility == Visibility.Visible)
            ResetInteractionSortRequested?.Invoke(this, new RoutedEventArgs());
    }

    internal void ShowTable(bool expanded)
    {
        Selector.SetIsSelected(ExpandPrompts, expanded);
        var label = expanded ? "Volver a la lista compacta" : "Ver columnas y ordenar los prompts";
        ExpandPrompts.ToolTip = label;
        AutomationProperties.SetName(ExpandPrompts, label);
        ExpandPrompts.SetResourceReference(ForegroundProperty, expanded ? "AccentPrimary" : "TextMuted");
        InteractionsGrid.HeadersVisibility = expanded ? DataGridHeadersVisibility.Column : DataGridHeadersVisibility.None;
        var visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        PromptCostColumn.Visibility = visibility;
        PromptTokensColumn.Visibility = visibility;
        PromptDurationColumn.Visibility = visibility;
        PromptQuotaColumn.Width = new DataGridLength(expanded ? 108 : 92);
        SetSkillVisibility(hasSkills);
        ArrangeSections(ChatLayout.ActualWidth);
        ArrangeJournal(Journal.ActualWidth);
    }

    private void FitLayout(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ArrangeSections(e.NewSize.Width);
    }

    private void ArrangeSections(double width)
    {
        var beside = ChatDetails.Content != null && width >= (Selector.GetIsSelected(ExpandPrompts) ? 1220 : 1030);
        DetailsWidth.Width = new GridLength(beside ? Math.Clamp(Math.Round(width / 3), 310, 430) + 63 : 0);
        Grid.SetColumn(SummaryDivider, beside ? 1 : 0);
        Grid.SetRow(SummaryDivider, beside ? 0 : 1);
        SummaryDivider.Margin = beside ? new Thickness(32, 0, 0, 0) : new Thickness(0, 18, 0, 0);
        SummaryDivider.BorderThickness = beside ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
        SummaryDivider.Padding = beside ? new Thickness(30, 0, 0, 0) : new Thickness(0, 18, 0, 0);
        var wrap = width < 560;
        Grid.SetRow(ApiLegend, wrap ? 1 : 0);
        Grid.SetColumn(ApiLegend, wrap ? 0 : 1);
        ApiLegend.Margin = wrap ? new Thickness(0, 5, 0, 0) : new Thickness(0);
    }

    internal static void SetHeading(DataGridColumn column, string title)
    {
        var arrow = column.SortDirection switch
        {
            System.ComponentModel.ListSortDirection.Descending => " ↓",
            System.ComponentModel.ListSortDirection.Ascending => " ↑",
            _ => "",
        };
        if (column.Header as string != title + arrow) column.Header = title + arrow;
    }

    private void FitJournal(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ArrangeJournal(e.NewSize.Width);
    }

    private void ArrangeJournal(double width)
    {
        var expanded = Selector.GetIsSelected(ExpandPrompts);
        var showQuota = ChatSummary.Visibility == Visibility.Visible;
        var beside = showQuota && width >= (expanded ? 1000 : 645);
        Grid.SetColumnSpan(ChatSummary, beside ? 1 : 2);
        ChatSummary.BorderThickness = beside ? new Thickness(0, 0, 1, 0) : new Thickness(0);
        ChatSummary.Padding = beside ? new Thickness(0, 0, 23, 0) : new Thickness(0, 0, 0, 15);
        Grid.SetColumn(PromptList, beside ? 1 : 0);
        Grid.SetColumnSpan(PromptList, beside ? 1 : 2);
        Grid.SetRow(PromptList, beside ? 0 : 1);
        PromptList.Margin = beside ? new Thickness(23, 0, 0, 0) : new Thickness(0);
        PromptQuotaColumn.DisplayIndex = showQuota && !expanded ? 1 : 0;
    }

    private void FitToolbar(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var width = e.NewSize.Width;
        var wrap = width < 445;
        Grid.SetRow(ChatActions, wrap ? 1 : 0);
        Grid.SetColumn(ChatActions, wrap ? 0 : 1);
        Grid.SetColumnSpan(ChatActions, wrap ? 3 : 1);
        Grid.SetColumn(LastPromptModel, wrap ? 0 : 2);
        Grid.SetColumnSpan(LastPromptModel, wrap ? 3 : 1);
        Grid.SetRow(LastPromptModel, wrap ? 1 : 0);
        Grid.SetRow(LastPromptPrice, wrap ? 1 : 0);
        LastPromptModel.Margin = wrap ? new Thickness(0, 5, 0, 0) : new Thickness(0);
        SetHeading(PromptTextColumn, width < 780 ? "Prompt" : "Prompt y modelo");
    }

    private bool hasSkills;

    internal void SetSkillVisibility(bool available)
    {
        hasSkills = available;
        PromptSkillsColumn.Visibility = available && Selector.GetIsSelected(ExpandPrompts) ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetQuotaVisibility(bool available)
    {
        PromptQuotaColumn.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
    }
}

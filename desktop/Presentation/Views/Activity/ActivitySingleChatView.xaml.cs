using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Activity;

public partial class ActivitySingleChatView : UserControl
{
    public ActivitySingleChatView() => InitializeComponent();

    internal event Action? PromptRequested;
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
        InteractionsGrid.SelectedItem = pressed;
        PromptRequested?.Invoke();
    }

    // The grid has no vertical viewport. Let the surrounding page handle the wheel.
    private void ScrollPage(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }

    private void HandlePromptKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || InteractionsGrid.SelectedItem is null) return;
        if (e.Key == Key.Escape) InteractionsGrid.UnselectAll();
        else if (e.Key is Key.Enter or Key.Space) PromptRequested?.Invoke();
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
        HistoryButton.Content = history ? "Volver al período" : "Todo el historial";
        HistoryButton.ToolTip = history ? "Volver al período seleccionado" : "Incluir todos los períodos del chat";
        Ui.SetHeaderIcon(HistoryButton, (Geometry)FindResource(history ? "IconArrowLeftGeo" : "IconResetGeo"));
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

    public static readonly DependencyProperty InlineDurationProperty = DependencyProperty.Register(
        nameof(InlineDuration), typeof(Visibility), typeof(ActivitySingleChatView), new PropertyMetadata(Visibility.Collapsed));

    public Visibility InlineDuration
    {
        get => (Visibility)GetValue(InlineDurationProperty);
        private set => SetValue(InlineDurationProperty, value);
    }

    public static readonly DependencyProperty CompactReadingsProperty = DependencyProperty.Register(
        nameof(CompactReadings), typeof(bool), typeof(ActivitySingleChatView), new PropertyMetadata(false));

    public bool CompactReadings
    {
        get => (bool)GetValue(CompactReadingsProperty);
        private set => SetValue(CompactReadingsProperty, value);
    }

    private bool compactColumns;
    private bool sameDay;

    internal void SetPromptDate(bool singleDate)
    {
        if (sameDay == singleDate) return;
        sameDay = singleDate;
        FitDateColumn();
    }

    private void FitDateColumn()
    {
        SetHeading(PromptDateColumn, sameDay ? "Hora" : "Fecha");
        PromptDateColumn.MinWidth = sameDay ? 68 : 90;
        PromptDateColumn.Width = new DataGridLength(sameDay
            ? compactColumns ? 68 : 72
            : compactColumns ? 92 : 108);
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

    private void FitToolbar(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < 680;
        var dense = e.NewSize.Width < 495;
        if (compactColumns == narrow && CompactReadings == dense) return;
        compactColumns = narrow;
        CompactReadings = dense;
        FitDateColumn();
        SetHeading(PromptTextColumn, narrow ? "Prompt" : "Prompt y modelo");
        SetHeading(PromptMeasurementColumn, dense ? "Estado" : "Medición");
        PromptMeasurementColumn.Width = new DataGridLength(dense ? 66 : narrow ? 114 : 136);
        PromptQuotaColumn.Width = new DataGridLength(narrow ? 78 : 92);
        InlineDuration = narrow ? Visibility.Visible : Visibility.Collapsed;
        PromptDurationColumn.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetQuotaVisibility(bool available)
    {
        PromptQuotaColumn.Visibility = PromptMeasurementColumn.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
    }
}

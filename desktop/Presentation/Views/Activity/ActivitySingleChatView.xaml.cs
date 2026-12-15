using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Activity;

public partial class ActivitySingleChatView : UserControl
{
    public ActivitySingleChatView()
    {
        InitializeComponent();
        Inspector.Close.Click += (_, _) => CloseInspector(restoreFocus: true);
    }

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
        InteractionsGrid.Focus();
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

    public static readonly DependencyProperty MaximumQuotaProperty = DependencyProperty.Register(
        nameof(MaximumQuota), typeof(double), typeof(ActivitySingleChatView), new PropertyMetadata(1d));

    public double MaximumQuota
    {
        get => (double)GetValue(MaximumQuotaProperty);
        internal set => SetValue(MaximumQuotaProperty, value > 0 ? value : 1d);
    }

    internal string? InspectedKey { get; private set; }

    internal void ShowInspector(PromptInspection prompt)
    {
        InspectedKey = prompt.Key;
        Inspector.Render(prompt);
        Inspector.Visibility = Visibility.Visible;
        PlaceInspector();
    }

    internal void CloseInspector(bool restoreFocus = false)
    {
        if (InspectedKey is null) return;
        InspectedKey = null;
        Inspector.Visibility = Visibility.Collapsed;
        Inspector.DataContext = null;
        InteractionsGrid.UnselectAll();
        if (restoreFocus) InteractionsGrid.Focus();
    }

    private void HandleInspectorKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || InspectedKey is null || SearchBox.IsKeyboardFocusWithin) return;
        CloseInspector(restoreFocus: true);
        e.Handled = true;
    }

    private void FitInspector(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && InspectedKey is not null) PlaceInspector();
    }

    private void PlaceInspector()
    {
        var stack = ActualWidth < 805;
        Grid.SetColumn(Inspector, stack ? 0 : 1);
        Grid.SetRow(Inspector, stack ? 1 : 0);
        Inspector.Width = stack ? double.NaN : Math.Clamp(ActualWidth * 0.31, 302, 380);
        Inspector.Margin = stack ? new Thickness(0, 12, 0, 0) : new Thickness(18, 0, 0, 0);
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
        var width = e.NewSize.Width;
        var wrap = width < 610;
        Grid.SetRow(ApiSummary, wrap ? 1 : 0);
        Grid.SetColumn(ApiSummary, wrap ? 0 : 1);
        Grid.SetColumnSpan(ApiSummary, wrap ? 3 : 1);
        FitColumns(width);
    }

    internal void SetSkillVisibility(bool available)
    {
        var visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (PromptSkillsColumn.Visibility == visibility) return;
        PromptSkillsColumn.Visibility = visibility;
        FitColumns(Journal.ActualWidth);
    }

    private void FitColumns(double width)
    {
        var room = width - (PromptSkillsColumn.Visibility == Visibility.Visible ? PromptSkillsColumn.Width.Value : 0);
        var narrow = room < 690;
        SetHeading(PromptTextColumn, narrow ? "Prompt" : "Prompt y modelo");
        PromptQuotaColumn.Width = new DataGridLength(narrow ? 96 : 116);
        PromptCostColumn.Width = new DataGridLength(narrow ? 85 : 100);
        PromptDateColumn.Width = new DataGridLength(narrow ? 72 : 84);
        InlineDuration = narrow ? Visibility.Visible : Visibility.Collapsed;
        PromptDurationColumn.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        PromptTokensColumn.Visibility = room < 840 ? Visibility.Collapsed : Visibility.Visible;
        PromptCostColumn.Visibility = room < 390 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetQuotaVisibility(bool available)
    {
        PromptQuotaColumn.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
    }
}

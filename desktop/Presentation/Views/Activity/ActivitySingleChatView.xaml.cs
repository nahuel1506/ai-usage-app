using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuotaLab.Presentation.Views.Activity;

public partial class ActivitySingleChatView : UserControl
{
    public ActivitySingleChatView() => InitializeComponent();

    internal event RoutedEventHandler? BackToAllChatsRequested;
    internal event RoutedEventHandler? OpenChatParentProjectRequested;
    internal event RoutedEventHandler? ClearChatBlockFilterRequested;
    internal event RoutedEventHandler? ResetInteractionSortRequested;
    internal event RoutedEventHandler? SelectChatBlockGranularityRequested;
    internal event RoutedEventHandler? UseBenchmarkChatRequested;
    internal event RoutedEventHandler? ExpandAnalyticsSectionRequested;
    internal event MouseButtonEventHandler? ClickInteractionRowRequested;
    internal event SelectionChangedEventHandler? ChangeChatQuotaPoolRequested;
    internal event SelectionChangedEventHandler? FilterInteractionsRequested;
    internal event SelectionChangedEventHandler? SelectInteractionRequested;
    internal event SizeChangedEventHandler? ChartSizeChangedRequested;
    internal event DataGridSortingEventHandler? SortInteractionsRequested;
    internal event TextChangedEventHandler? SearchInteractionsRequested;

    private void BackToAllChats(object sender, RoutedEventArgs e) => BackToAllChatsRequested?.Invoke(sender, e);
    private void OpenChatParentProject(object sender, RoutedEventArgs e) => OpenChatParentProjectRequested?.Invoke(sender, e);
    private void ClearChatBlockFilter(object sender, RoutedEventArgs e) => ClearChatBlockFilterRequested?.Invoke(sender, e);
    private void ResetInteractionSort(object sender, RoutedEventArgs e) => ResetInteractionSortRequested?.Invoke(sender, e);
    private void SelectChatBlockGranularity(object sender, RoutedEventArgs e) => SelectChatBlockGranularityRequested?.Invoke(sender, e);
    private void UseBenchmarkChat(object sender, RoutedEventArgs e) => UseBenchmarkChatRequested?.Invoke(sender, e);
    private void ExpandAnalyticsSection(object sender, RoutedEventArgs e) => ExpandAnalyticsSectionRequested?.Invoke(sender, e);
    private void ClickInteractionRow(object sender, MouseButtonEventArgs e) => ClickInteractionRowRequested?.Invoke(sender, e);
    private void ChangeChatQuotaPool(object sender, SelectionChangedEventArgs e) => ChangeChatQuotaPoolRequested?.Invoke(sender, e);
    private void FilterInteractions(object sender, SelectionChangedEventArgs e) => FilterInteractionsRequested?.Invoke(sender, e);
    private void SelectInteraction(object sender, SelectionChangedEventArgs e) => SelectInteractionRequested?.Invoke(sender, e);
    private void ChartSizeChanged(object sender, SizeChangedEventArgs e) => ChartSizeChangedRequested?.Invoke(sender, e);
    private void SortInteractions(object sender, DataGridSortingEventArgs e) => SortInteractionsRequested?.Invoke(sender, e);
    private void SearchInteractions(object sender, TextChangedEventArgs e) => SearchInteractionsRequested?.Invoke(sender, e);

    private void ClearSearchBox(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }
}

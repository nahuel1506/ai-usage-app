using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Settings;

public partial class AgentsView : UserControl
{
    private bool updating;
    internal event Action? SelectedAgentChanged;
    internal AgentSourceRow? Selected => Sources.SelectedItem as AgentSourceRow;

    public AgentsView() => InitializeComponent();

    internal void SetSources(AgentSourceRow[] rows)
    {
        if (Sources.ItemsSource is AgentSourceRow[] previous && previous.SequenceEqual(rows)) return;
        var current = Selected?.Provider;
        var focused = Sources.IsKeyboardFocusWithin;
        updating = true;
        try
        {
            Sources.ItemsSource = rows;
            Sources.SelectedValue = current;
            if (Sources.SelectedIndex < 0)
                Sources.SelectedIndex = Math.Max(0, Array.FindIndex(rows, row => row.Quota.Complete is not null));
        }
        finally { updating = false; }
        if (focused && Sources.ItemContainerGenerator.ContainerFromIndex(Sources.SelectedIndex) is ListBoxItem item)
            item.Focus();
        if (current != Selected?.Provider) RevealConnection();
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (updating || Selected is null) return;
        RevealConnection();
        SelectedAgentChanged?.Invoke();
    }

    private void RevealConnection() => Connection.IsExpanded = Selected?.Quota.Complete != true;

    internal void ShowPricingResult(string text)
    {
        RefreshResult.Text = text;
        RefreshResult.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabConversationView : UserControl
{
    private sealed class Copy(string slot, string caption)
    {
        internal string Slot { get; } = slot;
        public string Caption { get; } = caption;
        public ObservableCollection<LabConversationEntry> Messages { get; } = [];
    }

    private bool blind;
    private bool follow;

    public LabConversationView() => InitializeComponent();

    internal void Clear()
    {
        Copies.Items.Clear();
        Copies.Visibility = Visibility.Collapsed;
        Messages.ItemsSource = null;
        Instructions.Clear();
        PromptSection.IsExpanded = false;
    }

    internal void Begin(string instructions, bool hideUntilVote)
    {
        Clear();
        blind = hideUntilVote;
        Instructions.Text = instructions;
        Empty.Visibility = Visibility.Visible;
        Empty.Text = blind ? "Las conversaciones se mostrarán cuando guardes tu voto."
                           : "Esperando el primer mensaje del modelo…";
    }

    internal void Append(string slot, string caption, LabConversationEntry? message)
    {
        if (blind || slot.Length == 0) return;
        var current = Copies.Items.Count == 0 ? null : (Copy)Copies.Items[^1];
        if (current?.Slot != slot)
        {
            // Follow the active copy unless the reader went back to another one.
            var move = Copies.SelectedItem == current;
            current = new Copy(slot, caption);
            Copies.Items.Add(current);
            Copies.Visibility = Visibility.Visible;
            if (move) Copies.SelectedItem = current;
        }
        if (message is null) return;
        current.Messages.Add(message);
        if (Copies.SelectedItem == current) Empty.Visibility = Visibility.Collapsed;
    }

    private void SelectCopy(object sender, SelectionChangedEventArgs e)
    {
        if (Copies.SelectedItem is not Copy selected) return;
        Messages.ItemsSource = selected.Messages;
        Empty.Visibility = selected.Messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        follow = selected == Copies.Items[^1];
        if (follow) Feed.ScrollToBottom();
        else Feed.ScrollToTop();
    }

    private void FollowLatest(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != Feed) return;
        if (e.ExtentHeightChange == 0) follow = Feed.ScrollableHeight - e.VerticalOffset < 12;
        else if (follow) Feed.ScrollToBottom();
    }

    internal void ShowSaved(string title, string instructions, LabConversationEntry[] messages)
    {
        SavedTitle.Text = title;
        Dismiss.Visibility = Visibility.Visible;
        Instructions.Text = instructions;
        Empty.Visibility = Visibility.Collapsed;
        Messages.ItemsSource = messages;
    }
}

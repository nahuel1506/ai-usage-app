using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabCandidateRow : UserControl
{
    internal const double CompactWidth = 710;
    public event RoutedEventHandler? RemoveRequested;

    public LabCandidateRow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => { SkillSearch.Clear(); Matches.Visibility = Visibility.Collapsed; };
    }

    private void RemoveRow(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(this, e);

    private void FitRow(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var compact = e.NewSize.Width < CompactWidth;
        var stacked = e.NewSize.Width < 470;
        var visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        ModelLabel.Visibility = EffortLabel.Visibility = SkillsLabel.Visibility = visibility;
        EffortWidth.Width = stacked ? new GridLength(0) : new GridLength(1.2, GridUnitType.Star);
        SkillsWidth.Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(EffortField, stacked ? 0 : 1);
        Grid.SetRow(EffortField, stacked ? 1 : 0);
        Grid.SetColumn(SkillsField, compact ? 0 : 2);
        Grid.SetColumnSpan(SkillsField, compact && !stacked ? 2 : 1);
        Grid.SetRow(SkillsField, stacked ? 2 : compact ? 1 : 0);
        EffortField.Margin = new Thickness(0, stacked ? 6 : 0, 12, 0);
        SkillsField.Margin = new Thickness(0, compact ? 6 : 0, 0, 0);
    }

    private void FocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!SkillsField.IsKeyboardFocusWithin) Matches.Visibility = Visibility.Collapsed;
    }

    private void ShowSkills(object sender, RoutedEventArgs e) => RefreshMatches();

    private void FilterSkills(object sender, TextChangedEventArgs e)
    {
        if (SkillSearch.IsKeyboardFocusWithin || SkillSearch.Text.Length > 0) RefreshMatches();
    }

    private void RefreshMatches()
    {
        if (DataContext is not LabParticipant participant) return;
        var matches = participant.FindSkills(SkillSearch.Text.Trim());
        Suggestions.ItemsSource = matches;
        Suggestions.Visibility = matches.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoMatches.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Matches.Visibility = Visibility.Visible;
    }

    private void ChooseSkill(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Suggestions, source) is ListBoxItem { DataContext: SkillOption skill })
            AssignSkill(skill);
    }

    private void AssignSkill(SkillOption skill)
    {
        if (DataContext is not LabParticipant participant) return;
        participant.AddSkill(skill);
        SkillSearch.Clear();
        SkillSearch.Focus();
        Matches.Visibility = Visibility.Collapsed;
    }

    private void RemoveSkill(object sender, RoutedEventArgs e)
    {
        if (DataContext is LabParticipant participant && sender is Button { DataContext: LabAssignedSkill skill })
        {
            participant.RemoveSkill(skill);
            SkillSearch.Focus();
            Matches.Visibility = Visibility.Collapsed;
        }
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (!SkillSearch.IsKeyboardFocusWithin && !Suggestions.IsKeyboardFocusWithin) return;
        if (e.Key == Key.Escape && Matches.Visibility == Visibility.Visible)
        {
            SkillSearch.Focus();
            Matches.Visibility = Visibility.Collapsed;
        }
        else if (e.Key == Key.Down && SkillSearch.IsKeyboardFocusWithin)
        {
            RefreshMatches();
            if (Suggestions.Items.Count > 0)
            {
                Suggestions.SelectedIndex = 0;
                Suggestions.UpdateLayout();
                (Suggestions.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
            }
        }
        else if (e.Key == Key.Enter)
        {
            if (Matches.Visibility != Visibility.Visible) RefreshMatches();
            else if ((Suggestions.SelectedItem ?? Suggestions.Items.Cast<SkillOption>().FirstOrDefault()) is SkillOption skill)
                AssignSkill(skill);
        }
        else return;
        e.Handled = true;
    }
}

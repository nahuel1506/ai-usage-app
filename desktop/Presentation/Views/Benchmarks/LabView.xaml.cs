using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabView : UserControl
{
    public LabView()
    {
        InitializeComponent();
        GuideSource.SwitchRequested += () => CatalogRequested?.Invoke();
        ExitButton.Click += (_, _) => RequestCancel();
    }

    internal event Action? CatalogRequested;
    internal event Action? CancelRequested;
    internal void RequestCancel() => CancelRequested?.Invoke();

    internal int Step { get; private set; }

    internal void ShowStep(int index)
    {
        Step = index;
        GuideSteps.SetStep(index);
        ProjectStep.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        ModelsStep.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        ReviewStep.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExitButton.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = index < 2 ? Visibility.Visible : Visibility.Collapsed;
        StartButton.Visibility = SaveButton.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = index == 0 ? "Elegir modelos" : "Revisar prueba";
        EditorScroll.ScrollToTop();
    }

    // Template items are constructed by WPF and have their own name scopes.
    internal event RoutedEventHandler? RemoveRequested;
    internal event RoutedEventHandler? SkillsToggled;

    private void RemoveCandidate(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(sender, e);
    private void SkillsChanged(object sender, RoutedEventArgs e) => SkillsToggled?.Invoke(sender, e);

    private void FitForm(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var wide = e.NewSize.Width >= 900;
        if (wide == (SummaryWidth.Width.Value > 0)) return;
        Grid.SetColumn(Actions, wide ? 1 : 0);
        Grid.SetRowSpan(EditorScroll, wide ? 2 : 1);
        Actions.SetResourceReference(Border.BackgroundProperty, wide ? "BgSurfaceAlt" : "BgSurface");
        Actions.BorderThickness = wide ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
        foreach (var button in new[] { NextButton, StartButton, SaveButton })
            DockPanel.SetDock(button, wide ? Dock.Top : Dock.Right);
        SaveButton.Margin = wide ? new Thickness(0, 8, 0, 0) : new Thickness(0, 0, 10, 0);
        foreach (var button in new[] { ExitButton, PreviousButton })
            DockPanel.SetDock(button, wide ? Dock.Top : Dock.Left);
        SummaryWidth.Width = new GridLength(wide ? 255 : 0);
        Summary.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        FinalSummary.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
    }
}

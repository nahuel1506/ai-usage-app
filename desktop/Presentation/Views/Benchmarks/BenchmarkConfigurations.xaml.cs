using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkConfigurations : UserControl
{
    internal ObservableCollection<LabModelCard> Cards { get; } = [];
    internal Dictionary<ProviderKind, QuotaSample?> Samples { get; } = [];

    internal event Action<Button, LabModelCard?>? PickModels;
    internal event Action<Button, LabModelCard?>? PickSkills;
    internal event Action<LabModelCard>? RemoveModel;
    internal event Action<LabModelLevel, bool>? ToggleLevel;

    public BenchmarkConfigurations()
    {
        InitializeComponent();
        CandidatesPanel.ItemsSource = Cards;
        CandidatesPanel.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnCardClick));
        CandidatesPanel.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(OnLevelChanged));
        CandidatesPanel.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(OnLevelChanged));
        AddButton.Click += (_, _) => PickModels?.Invoke(AddButton, null);
        SkillsButton.Click += (_, _) => PickSkills?.Invoke(SkillsButton, null);
    }

    internal void SetQuota(QuotaSample? sample, ProviderKind provider)
    {
        if (sample?.Provider != provider) sample = null;
        Samples[provider] = sample;
        foreach (var card in Cards.Where(c => c.Model.Kind == provider)) card.SetQuota(sample);
    }

    internal void RefreshCards(SkillOption[] skills, int remaining, string limitHint, bool compareInOneSlot = false)
    {
        foreach (var card in Cards)
        {
            card.Refresh(skills, remaining, limitHint, compareInOneSlot);
            card.SetQuota(card.Model.Kind is { } provider ? Samples.GetValueOrDefault(provider) : null);
        }
    }

    internal void RefreshActions(LabModelChoice[] catalog, int remaining, int sharedSkills, bool editable)
    {
        CandidatesPanel.IsEnabled = SkillsButton.IsEnabled = editable;
        SkillsButton.Content = sharedSkills == 0 ? "Skills comunes" : $"Skills comunes · {sharedSkills}";
        AddButton.IsEnabled = editable && remaining > 0 && catalog.Any(m => !Cards.Any(c => c.Model == m));
    }

    private void OnLevelChanged(object sender, RoutedEventArgs e)
    {
        // Keyboard automation can change a check box without raising Click. Ignore binding updates.
        if (e.OriginalSource is CheckBox { DataContext: LabModelLevel level, IsEnabled: true } check &&
            level.CanToggle && check.IsChecked is bool selected && selected != level.Selected)
            ToggleLevel?.Invoke(level, selected);
    }

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { DataContext: LabModelCard card, IsEnabled: true } button || !Cards.Contains(card)) return;
        switch (button.Name)
        {
            case nameof(LabCandidateRow.ModelButton): PickModels?.Invoke(button, card); break;
            case nameof(LabCandidateRow.PickSkillsButton): PickSkills?.Invoke(button, card); break;
            case nameof(LabCandidateRow.RemoveButton): RemoveModel?.Invoke(card); break;
        }
    }

    private void FitActions(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < 600;
        Grid.SetRow(ModelActions, narrow ? 1 : 0);
        ModelActions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }
}

// La cantidad de tarjetas y el ancho pueden cambiar sin que cambie la ventana.
internal sealed class LabCardGrid : UniformGrid
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var max = InternalChildren.Count == 4 ? 2 : Math.Clamp(InternalChildren.Count, 1, 3);
        Columns = Math.Clamp((int)(availableSize.Width / 312), 1, max);
        return base.MeasureOverride(availableSize);
    }
}

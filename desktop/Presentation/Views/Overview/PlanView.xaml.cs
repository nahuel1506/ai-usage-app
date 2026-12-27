using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuotaLab.Presentation.Views.Overview;

public partial class PlanView : UserControl
{
    private (string Key, string? Account, string? Pool)? planContext;

    public PlanView()
    {
        InitializeComponent();
        BenchmarkValueMonthly.TextChanged += UpdateThreshold;
        OtherPlanPrice.TextChanged += UpdateThreshold;
        SuccessfulTasks.TextChanged += UpdateThreshold;
        PlanThreshold.Text = ThresholdText();
    }

    internal bool SetPlanContext(string key, string? account, string? pool = null)
    {
        if (planContext == (key, account, pool)) return false;
        var firstOpen = planContext == null;
        planContext = (key, account, pool);
        CloseEditor();
        OtherPlanPrice.Clear();
        SuccessfulTasks.Clear();
        Comparison.Visibility = PriceGaps.Visibility = Visibility.Collapsed;
        ComparePlans.Content = "Comparar con otro plan";
        if (!firstOpen) ValTranslateUsdBox.Text = "2,00";
        return true;
    }

    private void UpdateThreshold(object sender, TextChangedEventArgs args) => PlanThreshold.Text = ThresholdText();

    private string ThresholdText() => PlanPresenter.Format(
        BenchmarkValueMonthly.Text, OtherPlanPrice.Text, SuccessfulTasks.Text);

    private void ToggleDetails(object sender, RoutedEventArgs args)
    {
        if (sender == ComparePlans)
        {
            ComparePlans.Content = Toggle(Comparison) ? "Cerrar comparación" : "Comparar con otro plan";
            if (Comparison.Visibility == Visibility.Visible) OtherPlanPrice.Focus();
        }
        else if (sender == EditPrice)
        {
            if (PriceEditor.Visibility == Visibility.Visible)
            {
                CancelPrice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
            PriceEditor.Visibility = Visibility.Visible;
            BenchmarkValueMonthly.Focus();
            BenchmarkValueMonthly.SelectAll();
        }
        else if (sender == ShowGaps)
        {
            ShowGaps.Content = Toggle(PriceGaps) ? "Ocultar detalle" : ShowGaps.Tag;
        }
        else if (sender == HowEstimate)
        {
            HowEstimate.Content = Toggle(Method) ? "Ocultar explicación" : "Cómo se estima";
        }
        else if (sender == ShowEquivalences)
        {
            EquivalencesLink.Text = Toggle(Equivalences) ? "Ocultar resultados" : "Ver resultados";
        }
        else if (sender == ShowCapacity)
        {
            CapacityLink.Text = Toggle(Capacity) ? "Ocultar cálculo" : "Ver cálculo";
        }
    }

    private static bool Toggle(FrameworkElement section)
    {
        var open = section.Visibility != Visibility.Visible;
        section.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) section.Dispatcher.InvokeAsync(() =>
        {
            if (section.IsVisible) section.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
        return open;
    }

    internal void CloseEditor()
    {
        PriceEditor.Visibility = Visibility.Collapsed;
        PriceMessage.Text = "Este importe se guarda en tu equipo para este plan.";
    }

    private void PriceKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Enter or Key.Escape)) return;
        args.Handled = true;
        (args.Key == Key.Enter ? SavePrice : CancelPrice).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private void ClickTranslatePreset(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string amount })
            ValTranslateUsdBox.Text = amount.Replace('.', ',');
    }

    private void FitPlan(object sender, SizeChangedEventArgs args)
    {
        if (!args.WidthChanged) return;
        var narrow = args.NewSize.Width < 800;
        var gap = narrow ? 14 : 35;
        EquivalentColumn.Padding = new Thickness(gap, 0, 10, 0);
        CoverageColumn.Margin = new Thickness(gap, 0, 0, 0);
        PlanAccount.Margin = new Thickness(narrow ? 10 : 30, 4, 0, 0);
        Grid.SetColumnSpan(Reference, narrow ? 2 : 1);
        Grid.SetColumn(Estimate, narrow ? 0 : 1);
        Grid.SetRow(Estimate, narrow ? 1 : 0);
        Grid.SetColumnSpan(Estimate, narrow ? 2 : 1);
        Estimate.Margin = new Thickness(0, narrow ? 20 : 0, 0, 0);
    }
}

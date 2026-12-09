using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkGuideSteps : UserControl
{
    private readonly (Button Step, Border Circle, TextBlock Index)[] steps;

    public BenchmarkGuideSteps()
    {
        InitializeComponent();
        steps = [(Step0, Circle0, Index0), (Step1, Circle1, Index1), (Step2, Circle2, Index2)];
        Step0.Click += (_, _) => StepRequested?.Invoke(0);
        Step1.Click += (_, _) => StepRequested?.Invoke(1);
        Step2.Click += (_, _) => StepRequested?.Invoke(2);
        SetStep(0);
    }

    public string FirstStep { get => FirstLabel.Text; set => FirstLabel.Text = value; }
    internal event Action<int>? StepRequested;

    internal void SetStep(int index)
    {
        for (var i = 0; i < steps.Length; i++)
        {
            var (step, circle, number) = steps[i];
            var current = index == i;
            number.Text = i < index ? "✓" : (i + 1).ToString();
            step.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
            step.SetResourceReference(ForegroundProperty, current ? "AccentSecondary" : "TextMuted");
            circle.SetResourceReference(Border.BackgroundProperty, current ? "AccentSecondary" : "BgSurfaceAlt");
            circle.SetResourceReference(Border.BorderBrushProperty, current ? "AccentSecondary" : "BorderSubtle");
            number.SetResourceReference(TextBlock.ForegroundProperty, current ? "OnAccent" : "TextMuted");
            AutomationProperties.SetItemStatus(step, current ? "Paso actual" : i < index ? "Paso anterior" : "Paso siguiente");
        }
    }
}

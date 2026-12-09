using System.Windows.Automation;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabScoreRow : UserControl
{
    internal event Action? ScoreChanged;
    internal int Score
    {
        get => string.IsNullOrWhiteSpace(Points.Text) ? -1 :
            int.TryParse(Points.Text, System.Globalization.NumberStyles.None, null, out var number) && number <= 10 ? number : -2;
        set => Points.Text = value < 0 ? "" : Math.Min(10, value).ToString();
    }

    internal LabScoreRow(string proposal, string name, double weight, int selected)
    {
        InitializeComponent();
        Criterion.Text = name;
        Weight.Text = $"{weight:0.##} %";
        Score = selected;
        Increase.Click += (_, _) => Score++;
        Decrease.Click += (_, _) => Score--;
        Points.TextChanged += (_, _) =>
        {
            Points.SetResourceReference(ForegroundProperty, Score == -2 ? "AccentDanger" : "TextPrimary");
            ScoreChanged?.Invoke();
        };
        AutomationProperties.SetName(Decrease, $"Bajar nota de {name}, {proposal}");
        AutomationProperties.SetName(Increase, $"Subir nota de {name}, {proposal}");
        AutomationProperties.SetName(Points, $"{proposal}, {name}, peso {Weight.Text}, nota de 0 a 10");
    }
}

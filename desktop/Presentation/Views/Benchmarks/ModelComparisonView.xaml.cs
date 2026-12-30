using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal partial class ModelComparisonView : UserControl
{
    internal ModelComparisonController Controller { get; }

    internal ModelComparisonView(Func<string, string> taskName, Action back)
    {
        InitializeComponent();
        Back.Click += (_, _) => back();
        Controller = new(this, taskName);
    }
}

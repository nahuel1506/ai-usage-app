using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkSourceSwitch : UserControl
{
    public BenchmarkSourceSwitch()
    {
        InitializeComponent();
        ProjectSelected = false;
    }

    public bool ProjectSelected
    {
        get => Selector.GetIsSelected(ProjectButton);
        set
        {
            Selector.SetIsSelected(LibraryButton, !value);
            Selector.SetIsSelected(ProjectButton, value);
        }
    }
}

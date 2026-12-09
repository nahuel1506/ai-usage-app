using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

// Unlike optional scores, required choices must stay selected on Ctrl+click.
public sealed class LabChoiceList : ListBox
{
    private bool restoring;

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        if (restoring) return;
        if (SelectedIndex < 0 && e.RemovedItems.Count == 1 && Items.Contains(e.RemovedItems[0]))
        {
            // Reapplying the same recipe would overwrite the user’s commands.
            restoring = true;
            try { SetCurrentValue(SelectedItemProperty, e.RemovedItems[0]); }
            finally { restoring = false; }
            return;
        }
        base.OnSelectionChanged(e);
    }
}

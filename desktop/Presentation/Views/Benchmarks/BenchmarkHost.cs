using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

// The editor and its handlers live for the rest of the session once opened.
// Background work can report an error without constructing the workspace.
public sealed class BenchmarkHost : Decorator
{
    private bool pendingRecoveryError;
    internal event Action<BenchmarksView>? Preparing;
    internal BenchmarksView? Mounted => Child as BenchmarksView;
    internal bool RunningTab => Visibility == Visibility.Visible && Mounted?.BmRunTab.IsSelected == true;
    internal bool ValueTab => Visibility == Visibility.Visible && Mounted?.BmValueTab.IsSelected == true;

    internal BenchmarksView Open()
    {
        if (Mounted is { } existing) return existing;
        var view = new BenchmarksView();
        Preparing?.Invoke(view);
        Child = view;
        if (pendingRecoveryError) ReportRecoveryError();
        return view;
    }

    internal void ReportRecoveryError()
    {
        pendingRecoveryError = Mounted is null;
        if (Mounted is not { } view) return;
        view.ResultsTab.BenchmarkStatus.Text = "No se pudo recuperar el historial de benchmarks.";
        view.ResultsTab.BenchmarkStatus.Visibility = Visibility.Visible;
        view.Journal.RecoveryError = view.Journal.ErrorNotice.Text = view.ResultsTab.BenchmarkStatus.Text;
        view.Journal.ErrorNotice.Visibility = Visibility.Visible;
    }
}

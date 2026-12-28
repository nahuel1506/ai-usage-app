using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkQuotaNotice : UserControl
{
    private BenchmarkQuotaSplit? split;
    private bool expanded;
    internal event Action? Changed;
    internal BenchmarkQuotaSplit? Estimates => expanded ? split : null;

    public BenchmarkQuotaNotice() => InitializeComponent();

    internal void Update(BenchmarkQuotaSplit.Entry[] entries)
    {
        split = entries.Length == 0 ? null : new BenchmarkQuotaSplit(entries);
        if (split?.CanEstimate != true) expanded = false;
        Visibility = split?.Shared == true ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    private void ToggleEstimates(object sender, RoutedEventArgs e)
    {
        if (split?.CanEstimate != true) return;
        expanded = !expanded;
        Refresh();
        Changed?.Invoke();
    }

    private void Refresh()
    {
        Toggle.Visibility = split?.CanEstimate == true ? Visibility.Visible : Visibility.Collapsed;
        Toggle.Content = expanded ? "Ocultar estimaciones" : "Estimar reparto";
        if (split?.Shared != true) { Hint.Text = ""; return; }
        var info = expanded
            ? "≈ Reparto orientativo según el precio API estándar de cada ejecución. No afecta el ranking de cuota."
            : "El consumo simultáneo se cuenta una sola vez por cuenta.";
        if (split.HasMissingReadings)
            info += " No se pueden repartir los períodos con otras actividades o sin lecturas comparables.";
        if (split.HasMissingCosts)
            info += " Para repartir cada período se necesita el equivalente API de todas sus ejecuciones.";
        Hint.Text = info;
    }
}

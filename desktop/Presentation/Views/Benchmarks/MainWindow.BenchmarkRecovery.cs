using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AIUsage.Modules.Benchmarks.Domain;
using AIUsage.Modules.Benchmarks.Execution;
using AIUsage.Modules.Benchmarks.Storage;

namespace AIUsage;

public partial class MainWindow
{
    private DispatcherTimer? benchmarkRecoveryTimer;

    private void RecoverBenchmarkAttempts(object? sender = null, EventArgs? args = null)
    {
        try
        {
            var (changed, waiting) = BenchmarkStore.ReconcileAttempts(BenchmarkExecutionService.ReadSavedAttempt);
            if (waiting && benchmarkRecoveryTimer is null)
            {
                benchmarkRecoveryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                benchmarkRecoveryTimer.Tick += RecoverBenchmarkAttempts;
                benchmarkRecoveryTimer.Start();
            }
            else if (!waiting && benchmarkRecoveryTimer is not null)
            {
                benchmarkRecoveryTimer.Stop();
                benchmarkRecoveryTimer = null;
            }

            if (changed && activePage == "benchmarks")
            {
                RenderBenchmarks();
                if (IsVersusVisible) RenderVersus();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            ResultsUi.BenchmarkStatus.Text = "No se pudo recuperar el historial de benchmarks.";
            ResultsUi.BenchmarkStatus.Visibility = Visibility.Visible;
        }
    }

    private Button? BuildAttemptLogButton(BenchmarkRun run)
    {
        if (BenchmarkStore.AttemptFile(run.RunId, ".txt") is not { } path || !File.Exists(path)) return null;
        var button = new Button { Content = "Ver registro", FontSize = 11.5, Padding = new Thickness(8, 4, 8, 4) };
        button.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
            catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
            {
                MessageBox.Show(this, "No se pudo abrir el registro del intento.", "Benchmark");
            }
        };
        return button;
    }
}

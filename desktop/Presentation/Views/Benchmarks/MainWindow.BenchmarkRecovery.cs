using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private DispatcherTimer? benchmarkRecoveryTimer;
    private bool reconcilingBenchmarkAttempts;

    private async void RecoverBenchmarkAttempts(object? sender = null, EventArgs? args = null)
    {
        if (reconcilingBenchmarkAttempts || closing) return;
        reconcilingBenchmarkAttempts = true;
        try
        {
            var (changed, waiting) = await Task.Run(() =>
                BenchmarkStore.ReconcileAttempts(BenchmarkExecutionService.ReadSavedAttempt));
            if (closing) return;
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
                RenderBenchmarkWorkspace();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            BenchmarksPanel.ReportRecoveryError();
        }
        finally
        {
            reconcilingBenchmarkAttempts = false;
        }
    }

    private Button? BuildAttemptLogButton(BenchmarkRun run)
    {
        var logPath = BenchmarkStore.AttemptFile(run.RunId, ".txt");
        var hasLog = logPath is not null && File.Exists(logPath);
        var evalOutPath = run.Evaluation?.ArtifactsDir is { } art && Directory.Exists(art)
            ? Path.Combine(art, "eval-output.txt")
            : null;
        var hasEvalOut = evalOutPath is not null && File.Exists(evalOutPath);
        if (!hasLog && !hasEvalOut) return null;

        var button = new Button
        {
            Content = "Ver log completo",
            FontSize = 11.5,
            Padding = new Thickness(8, 4, 8, 4),
            ToolTip = "Inspeccionar el log completo de pasos del modelo y la salida de los tests ocultos",
        };
        button.Click += (_, _) => ShowAttemptLogDialog(run, hasLog ? logPath : null, hasEvalOut ? evalOutPath : null);
        return button;
    }

    private void ShowAttemptLogDialog(BenchmarkRun run, string? logPath, string? evalOutPath)
    {
        static string SafeRead(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return "";
            try
            {
                var info = new FileInfo(path);
                if (info.Length <= 2 * 1024 * 1024)
                    return File.ReadAllText(path);
                using var fs = File.OpenRead(path);
                fs.Seek(-2 * 1024 * 1024, SeekOrigin.End);
                using var sr = new StreamReader(fs);
                return "[… truncado a los últimos 2 MB …]\n" + sr.ReadToEnd();
            }
            catch { return "No se pudo leer el archivo de registro."; }
        }

        var wa = SystemParameters.WorkArea;
        var dlgW = Math.Min(920, Math.Max(480, wa.Width - 48));
        var dlgH = Math.Min(640, Math.Max(340, wa.Height - 48));
        var dialog = new Window
        {
            Title = $"Log completo · {VersusEngine.ShortTaskName(run.Task)} · {run.Attempt.Model} ({run.Attempt.Effort})",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = dlgW,
            Height = dlgH,
            MinWidth = Math.Min(620, dlgW),
            MinHeight = Math.Min(420, dlgH),
            Background = Ui.Theme("BgCanvas"),
            Foreground = Ui.Theme("TextPrimary"),
            FontFamily = FontFamily,
            FontSize = 13,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };

        var root = new DockPanel { Margin = new Thickness(16) };

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var attempt = run.Attempt;
        header.Children.Add(ModelMetadata.Heading(VersusEngine.ShortTaskName(run.Task), attempt.Model, attempt.Effort, 15, attempt.Provider));
        var summary = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        System.Windows.Documents.TextElement.SetFontSize(summary, 11.5);
        summary.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextMuted");
        summary.Children.Add(new TextBlock { Text = LocalTime(attempt.Sent), VerticalAlignment = VerticalAlignment.Center });
        if (attempt.DurationMs > 0)
            summary.Children.Add(new ModelMetadata { Duration = FormatDuration(attempt.DurationMs), Margin = new Thickness(10, 0, 0, 0) });
        summary.Children.Add(new TextBlock { Text = run.Evaluation?.Detail ?? run.RunStatus ?? "", TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
        header.Children.Add(summary);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        TextBox BuildMonoViewer(string content) => new()
        {
            Text = content,
            IsReadOnly = true,
            TextWrapping = TextWrapping.NoWrap,
            AcceptsReturn = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
            FontSize = 11.5,
            Background = Ui.Theme("LogBg"),
            Foreground = Ui.Theme("LogFg"),
            BorderBrush = Ui.Theme("BorderSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        TextBox? logBox = null;
        TextBox? evalBox = null;
        TabControl? tabs = null;
        UIElement center;

        if (logPath is not null && evalOutPath is not null)
        {
            tabs = new TabControl();
            logBox = BuildMonoViewer("Cargando ejecución del agente…");
            evalBox = BuildMonoViewer("Cargando salida de tests ocultos…");
            tabs.Items.Add(new TabItem { Header = "Ejecución del agente", Content = logBox });
            tabs.Items.Add(new TabItem { Header = "Salida de tests ocultos", Content = evalBox });
            center = tabs;
        }
        else if (logPath is not null)
        {
            logBox = BuildMonoViewer("Cargando ejecución del agente…");
            center = logBox;
        }
        else
        {
            evalBox = BuildMonoViewer("Cargando salida de tests ocultos…");
            center = evalBox;
        }

        string loadedLog = "", loadedEval = "";
        Func<string> getActiveText = () => tabs is not null
            ? (tabs.SelectedIndex == 1 ? loadedEval : loadedLog)
            : (logBox is not null ? loadedLog : loadedEval);

        dialog.Loaded += async (_, _) =>
        {
            var (logText, evalText) = await Task.Run(() => (SafeRead(logPath), SafeRead(evalOutPath)));
            loadedLog = logText;
            loadedEval = evalText;
            if (logBox is not null) logBox.Text = string.IsNullOrEmpty(logText) ? "Registro vacío." : logText;
            if (evalBox is not null) evalBox.Text = string.IsNullOrEmpty(evalText) ? "Sin salida de evaluación." : evalText;
        };

        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var copyBtn = new Button { Content = "Copiar texto", Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 8, 0) };
        copyBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(getActiveText());
                copyBtn.Content = "✓ Copiado";
            }
            catch (ExternalException) { }
        };
        rightBtns.Children.Add(copyBtn);

        if (run.Evaluation?.ArtifactsDir is { } artDir && Directory.Exists(artDir))
        {
            var codeBtn = new Button { Content = "Abrir carpeta de código", Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 8, 0) };
            codeBtn.Click += (_, _) => OpenBenchmarkArtifact(artDir, null);
            rightBtns.Children.Add(codeBtn);
        }
        if (logPath is not null)
        {
            var extBtn = new Button { Content = "Abrir .txt externo", Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 8, 0) };
            extBtn.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true })?.Dispose(); }
                catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException) { }
            };
            rightBtns.Children.Add(extBtn);
        }
        var closeBtn = new Button { Content = "Cerrar", Style = Ui.FindStyle("PrimaryButton"), Padding = new Thickness(13, 5, 13, 5), IsCancel = true };
        closeBtn.Click += (_, _) => dialog.Close();
        rightBtns.Children.Add(closeBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        footer.Children.Add(rightBtns);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(center);

        dialog.Content = root;
        dialog.ShowDialog();
    }
}

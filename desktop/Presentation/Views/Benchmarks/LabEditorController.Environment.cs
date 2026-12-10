using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Execution;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private CancellationTokenSource? checking;
    private string? checkedImage, pendingImage;
    private bool IsEnvironmentReady => !UseDockerMode || (checkedImage is not null && checkedImage == view.DockerImage.Text.Trim());

    // Never send a source path, credentials or a benchmark to this probe.
    private async void CheckEnvironment(bool force = false)
    {
        var hasProject = !string.IsNullOrWhiteSpace(view.SourceBox.Text);
        if (!UseDockerMode)
        {
            checking?.Cancel();
            checking = null;
            checkedImage = pendingImage = null;
            view.DockerPanel.Visibility = Visibility.Collapsed;
            view.StartButton.IsEnabled = CanStart;
            return;
        }
        var image = view.DockerImage.Text.Trim();
        view.DockerPanel.Visibility = hasProject ? Visibility.Visible : Visibility.Collapsed;
        if (!view.Editor.IsVisible || !hasProject)
        {
            checking?.Cancel();
            checking = null;
            checkedImage = pendingImage = null;
            return;
        }
        if (!force && (pendingImage == image || IsEnvironmentReady))
        {
            view.StartButton.IsEnabled = CanStart;
            return;
        }
        checking?.Cancel();
        checking = null;
        checkedImage = pendingImage = null;
        view.StartButton.IsEnabled = false;
        view.DockerStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        if (image.Length == 0 || view.DockerImage.IsKeyboardFocusWithin && !force)
        {
            view.DockerStatus.Text = "Elegí una imagen Linux local con Python 3.";
            return;
        }
        view.DockerStatus.Text = "Comprobando Docker y la imagen local…";
        pendingImage = image;
        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        checking = probe;
        try
        {
            await LabService.CheckImageAsync(image, probe.Token);
            if (checking != probe) return;
            checkedImage = image;
            view.DockerStatus.Text = $"Docker listo · {image}";
            view.StartButton.IsEnabled = CanStart;
        }
        catch (Exception error)
        {
            if (checking != probe) return;
            view.DockerStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentDanger");
            view.DockerStatus.Text = error is OperationCanceledException ? "Docker no respondió. Volvé a comprobar."
                : error is System.ComponentModel.Win32Exception ? "Revisá Python y Docker en Configuración." : error.Message;
        }
        finally
        {
            if (checking == probe) { checking = null; pendingImage = null; }
        }
    }
}

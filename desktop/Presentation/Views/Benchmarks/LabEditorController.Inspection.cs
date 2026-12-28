using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private LabInspection? inspection;
    private CancellationTokenSource? inspecting;
    private string inspectionError = "";

    private bool CanStart => ready && !loading && !IsRunning && Configurations > 0 && RoundsError == null && CandidateError == null &&
        view.RulesPanel.CanApply && TryTimeLimit(out _) &&
        !string.IsNullOrWhiteSpace(view.Prompt.Text) && inspection is { Hash.Length: > 0 };

    // Never read files or run project scripts from the editor. The worker inspects a temporary copy.
    private async void InspectSource(bool force = false)
    {
        if (!force && !view.Editor.IsVisible) return;
        inspecting?.Cancel();
        inspecting = null;
        inspection = null;
        inspectionError = "";
        var source = view.SourceBox.Text.Trim();
        if (source.Length == 0) { DisplayInspection(); return; }
        var spec = new LabSpec { Source = source, Working = view.BasePicker.SelectedIndex == 1,
            ParentId = parentId, ParentSlot = parentSlot };
        using var request = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        inspecting = request;
        DisplayInspection();
        try
        {
            var result = await service.InspectAsync(spec, request.Token);
            if (inspecting != request) return;
            inspection = result;
        }
        catch (Exception ex)
        {
            if (inspecting != request) return;
            inspectionError = ex is OperationCanceledException ? "Se agotó el tiempo de análisis. Volvé a comprobar la copia." : ex.Message;
        }
        finally
        {
            if (inspecting == request)
            {
                inspecting = null;
                DisplayInspection();
            }
        }
    }

    private void DisplayInspection()
    {
        view.StartButton.IsEnabled = CanStart;
        var current = inspection;
        view.InspectionPanel.Visibility = view.SourceBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var status = current?.Files switch
        {
            null => inspecting is null ? "No se pudo leer la base" : "Analizando archivos…",
            0 => "Desde cero",
            1 => "1 archivo listo",
            _ => $"{current.Files:N0} archivos listos"
        };
        var error = inspectionError.Length > 0;
        view.InspectionLine.Text = status;
        view.InspectionLine.SetResourceReference(TextBlock.ForegroundProperty, error ? "AccentDanger" : "TextMuted");
        view.InspectionWarnings.Text = inspectionError;
        view.InspectionWarnings.Visibility = inspectionError.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

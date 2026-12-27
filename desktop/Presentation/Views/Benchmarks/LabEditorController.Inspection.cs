using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private LabInspection? inspection;
    private CancellationTokenSource? inspecting;
    private string inspectionError = "";

    private bool CanStart => ready && !loading && participants.Count > 0 && CandidateError == null &&
        !string.IsNullOrWhiteSpace(view.Prompt.Text) && IsEnvironmentReady && HiddenCommandValid &&
        (ReviewOnly || view.ProjectTests.IsChecked != true || UseDockerMode && !string.IsNullOrWhiteSpace(view.Tests.Text)) && inspection is
        { Hash.Length: > 0, Level: "ready" or "partial" or "review" };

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
        var status = current?.Level switch
        {
            null => inspecting is null ? "No se pudo leer la base" : "Analizando archivos…",
            "ready" or "partial" or "review" => current.Files switch
            {
                0 => "Carpeta vacía · Cada modelo empieza desde cero",
                1 => "1 archivo listo",
                _ => $"{current.Files:N0} archivos listos"
            },
            _ => "Revisá la carpeta"
        };
        var error = inspectionError.Length > 0 || current?.Level == "blocked";
        view.InspectionLine.Text = status;
        view.InspectionLine.SetResourceReference(TextBlock.ForegroundProperty, error ? "AccentDanger" : "TextPrimary");
        view.InspectionWarnings.Text = inspectionError;
        view.InspectionWarnings.Visibility = inspectionError.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var environment = current is null ? [] : current.Technologies.Concat(current.Services).ToArray();
        view.InspectionNotes.Text = string.Join(" · ", environment);
        view.InspectionNotes.Visibility = environment.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        view.ReviewWarnings.Text = current == null ? "" : string.Join("\n", current.Warnings);
        view.ReviewWarnings.Visibility = view.ReviewWarnings.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSuggestion(view.SuggestTests, view.Tests, current?.SuggestedTests);
        ShowSuggestion(view.SuggestPreview, view.Preview, current?.SuggestedPreview);
        ShowSuggestion(view.SuggestImage, view.DockerImage, current?.SuggestedImage);
    }

    private static void ShowSuggestion(Button button, TextBox field, string? suggestion)
    {
        button.Content = $"Usar {suggestion}";
        button.Visibility = !string.IsNullOrWhiteSpace(suggestion) && field.Text.Trim() != suggestion
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ApplySuggestion(TextBox field, string? suggestion)
    {
        if (string.IsNullOrWhiteSpace(suggestion)) return;
        field.Text = suggestion;
    }
}

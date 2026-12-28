using System.Windows;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private string? customName;
    internal string ExperimentName
    {
        get => customName ?? SuggestName();
        set => customName = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private string SuggestName()
    {
        var line = view.Prompt.Text.AsSpan().Trim();
        var end = line.IndexOfAny('\r', '\n');
        if (end >= 0) line = line[..end].TrimEnd();
        if (line.Length > 80)
        {
            var lastSpace = line[..80].LastIndexOfAny(' ', '\t');
            var length = lastSpace > 0 ? lastSpace : char.IsHighSurrogate(line[79]) ? 79 : 80;
            line = line[..length].TrimEnd();
        }
        return line.ToString() + (line.Length < view.Prompt.Text.Trim().Length ? "…" : "");
    }

    private void InitializeForm()
    {
        view.Models.EffortHelp.Text = "Cada nivel de esfuerzo genera su propia copia. Después, abrí y probá cada una.";
        view.ExecutionPicker.Changed += UpdateSummary;
        view.RoundsInput.TextChanged += (_, _) => UpdateSummary();
        view.RoundsDecBtn.Click += (_, _) => StepRounds(-1);
        view.RoundsIncBtn.Click += (_, _) => StepRounds(1);
        view.Prompt.TextChanged += (_, _) => view.StartButton.IsEnabled = CanStart;
        view.TimeoutBox.TextChanged += (_, _) =>
        {
            view.StartButton.IsEnabled = CanStart;
            if (!TryTimeLimit(out _)) ShowMessage(TimeError, true);
            else if (view.Message.Text == TimeError) ShowMessage();
        };
        view.BasePicker.SelectionChanged += (_, _) => { UpdateSummary(); InspectSource(); };
        view.InspectAgain.Click += (_, _) => InspectSource(force: true);
        UpdateSummary();
    }

    private const string TimeError = "Elegí Ilimitado o un tiempo entre 30 y 7200 segundos por ejecución.";

    private int Rounds => BenchmarkRounds.TryParse(view.RoundsInput.Text, out var rounds) ? rounds : 0;
    private string? RoundsError => BenchmarkRounds.ProjectError(Rounds, ExecutionCount);

    private void StepRounds(int delta) => view.RoundsInput.Text = BenchmarkRounds.Step(Rounds, delta).ToString();

    private void UpdateSummary()
    {
        view.StartButton.IsEnabled = CanStart;
        var source = view.SourceBox.Text.Trim();
        view.ProjectButton.Content = source.Length == 0 ? "Elegir carpeta" : "Cambiar carpeta";
        view.ProjectNameLabel.Text = source.Length == 0 ? "Carpeta del proyecto" : ProjectName(source);
        view.SourceBox.Visibility = source.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var error = RoundsError;
        view.RoundsDecBtn.IsEnabled = Rounds > 1;
        view.RoundsIncBtn.IsEnabled = Rounds < int.MaxValue;
        view.RoundsHint.Text = error ?? (Rounds > 1
            ? "La siguiente ronda empieza cuando termina la anterior. Cada ejecución usa una copia nueva de la misma base."
            : "Cada ronda repite todas las configuraciones en copias nuevas de la misma base.");
        view.RoundsHint.SetResourceReference(TextBlock.ForegroundProperty, error == null ? "TextMuted" : "AccentDanger");
        view.SaveButton.IsEnabled = CanEditModels && CandidateError == null && error == null;
        view.CopiesButton.IsEnabled = error == null;
        var count = error == null ? ExecutionCount : 0;
        var models = CountLabel(ModelCount, "modelo");
        var formula = Rounds > 1 ? $"{CountLabel(Configurations, "configuración", "configuraciones")} × {Number(Rounds)} rondas" : models;
        view.SummaryCount.Text = error == null ? $"{formula} · {CopiesLabel(count)}" : models;
        if (error == null && Configurations > 1 && view.ExecutionPicker.Parallelism != 1)
            view.SummaryCount.Text += $" · {BenchmarkExecutionPicker.Summary(view.ExecutionPicker.Parallelism, Configurations)}";
        view.StartButton.Content = BenchmarkGuideSummary.StartLabel(count);
        view.CriteriaLabel.Text = criteria.Length switch
        {
            0 => "Agregar criterios", 1 => "1 criterio", _ => $"{criteria.Length} criterios"
        };
        var issue = CandidateError;
        if (view.CandidateWarning.Text.Length > 0 && view.Message.Text == view.CandidateWarning.Text && view.Message.Text != issue)
            ShowMessage();
        view.CandidateWarning.Text = issue ?? "";
        view.CandidateWarning.Visibility = ready && !loading && issue != null ? Visibility.Visible : Visibility.Collapsed;
        view.PreviewMessageButton.IsEnabled = view.RulesPanel.CanApply;
    }

    private static string CopiesLabel(long count) => count == 1 ? "1 copia aislada" : $"{count} copias aisladas";
}

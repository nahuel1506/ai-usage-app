using System.Text.RegularExpressions;
using System.Windows;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private string suggestedName = "";
    private bool dockerForTests;
    private const string HiddenPathError = "El comando se ejecuta desde /lab. Indicá _hidden_eval o un archivo de esa carpeta para evaluar las pruebas ocultas.";
    [GeneratedRegex("""(?:^|[\s='"])(?:\./|/lab/)?_hidden_eval(?=$|[/\s'"])""")]
    private static partial Regex HiddenPath();

    private bool HiddenCommandValid => !UseDockerMode || ReviewOnly || view.Hidden.IsChecked != true || HiddenPath().IsMatch(view.HiddenCommand.Text);

    private void RefreshHiddenValidation()
    {
        view.StartButton.IsEnabled = CanStart;
        if (!HiddenCommandValid && view.HiddenCommand.Text.Trim().Length > 0) ShowMessage(HiddenPathError, true);
        else if (view.Message.Text == HiddenPathError) ShowMessage();
    }

    private void SuggestName()
    {
        var automatic = string.IsNullOrWhiteSpace(view.ExperimentName.Text) || view.ExperimentName.Text == suggestedName;
        var line = view.Prompt.Text.AsSpan().Trim();
        var end = line.IndexOfAny('\r', '\n');
        if (end >= 0) line = line[..end].TrimEnd();
        if (line.Length > 80)
        {
            var lastSpace = line[..80].LastIndexOfAny(' ', '\t');
            var length = lastSpace > 0 ? lastSpace : char.IsHighSurrogate(line[79]) ? 79 : 80;
            line = line[..length].TrimEnd();
        }
        suggestedName = line.ToString() + (line.Length < view.Prompt.Text.Trim().Length ? "…" : "");
        if (automatic) view.ExperimentName.Text = suggestedName;
        UpdateSummary();
    }

    private void InitializeForm()
    {
        view.Prompt.TextChanged += (_, _) => SuggestName();
        view.BasePicker.SelectionChanged += (_, _) => { UpdateSummary(); InspectSource(); };
        view.InspectAgain.Click += (_, _) => InspectSource(force: true);
        view.Tests.TextChanged += (_, _) =>
        {
            ShowSuggestion(view.SuggestTests, view.Tests, inspection?.SuggestedTests);
            view.StartButton.IsEnabled = CanStart;
        };
        view.Preview.TextChanged += (_, _) => ShowSuggestion(view.SuggestPreview, view.Preview, inspection?.SuggestedPreview);
        view.DockerImage.TextChanged += (_, _) => ShowSuggestion(view.SuggestImage, view.DockerImage, inspection?.SuggestedImage);
        view.SuggestTests.Click += (_, _) => ApplySuggestion(view.Tests, inspection?.SuggestedTests);
        view.SuggestPreview.Click += (_, _) => ApplySuggestion(view.Preview, inspection?.SuggestedPreview);
        view.SuggestImage.Click += (_, _) => ApplySuggestion(view.DockerImage, inspection?.SuggestedImage);
        view.Delivery.SelectionChanged += (_, _) =>
        {
            if (ReviewOnly) view.ManualEvaluation.IsChecked = true;
            UpdateSummary();
            DisplayInspection();
        };
        view.Category.SelectionChanged += (_, _) => UpdateSummary();
        view.Protocol.SelectionChanged += (_, _) => UpdateSummary();
        view.HiddenCommand.TextChanged += (_, _) => RefreshHiddenValidation();
        view.SourceBox.TextChanged += (_, _) => { UpdateSummary(); CheckEnvironment(); };
        view.ProjectTests.Checked += (_, _) =>
        {
            dockerForTests = !UseDockerMode;
            view.UseDocker.IsChecked = true;
            UpdateSummary();
        };
        view.ManualEvaluation.Checked += (_, _) =>
        {
            // Keep an explicitly configured container or other checks in the advanced settings.
            if (dockerForTests && !Session && view.Hidden.IsChecked != true && view.Timed.IsChecked != true &&
                view.Interactive.IsChecked != true && view.Npm.IsChecked != true && string.IsNullOrWhiteSpace(view.Setup.Text))
                view.UseDocker.IsChecked = false;
            dockerForTests = false;
            UpdateSummary();
        };
        foreach (var option in new[] { view.Hidden, view.Timed, view.Blind, view.UseCriteria, view.Interactive })
        {
            option.Checked += (_, _) => UpdateSummary();
            option.Unchecked += (_, _) => UpdateSummary();
        }
        UpdateSummary();
    }

    private bool UseDockerMode => view.UseDocker.IsChecked == true;
    private bool ReviewOnly => view.Delivery.SelectedIndex == 1;
    private bool Session => view.Protocol.SelectedIndex == 1;
    private bool CodexOnly => participants.Count > 0 && participants.All(p => p.Effort?.Provider == QuotaLab.Core.Models.ProviderKind.Codex);

    private LabSpec ReadProject()
    {
        var source = Required(view.SourceBox, "Elegí la carpeta del proyecto.");
        var prompt = Required(view.Prompt, "Escribí qué querés pedirles a los modelos.");
        if (string.IsNullOrWhiteSpace(view.ExperimentName.Text)) SuggestName();
        var useDocker = UseDockerMode;
        var preview = useDocker && !ReviewOnly && view.Interactive.IsChecked == true;
        var port = 3000;
        if (preview && (!int.TryParse(view.Port.Text, out port) || port is < 1 or > 65535))
        {
            Reveal(view.Port);
            throw new InvalidOperationException("Revisá el puerto de la vista previa.");
        }
        if (!HiddenCommandValid)
        {
            Reveal(view.HiddenCommand);
            throw new InvalidOperationException(HiddenPathError);
        }
        var mode = !useDocker ? "native" : Session ? "session" : "controlled";
        var spec = new LabSpec
        {
            Source = source,
            Name = view.ExperimentName.Text.Trim(),
            Working = view.BasePicker.SelectedIndex == 1,
            ParentId = parentId, ParentSlot = parentSlot,
            Category = view.Category.SelectedItem as string ?? Categories[0],
            Prompt = prompt, ReviewOnly = ReviewOnly, Mode = mode,
            Port = port,
            Preview = preview ? Required(view.Preview, "Completá el comando para iniciar la aplicación.") : "",
            Blind = view.Blind.IsChecked == true,
            Tests = useDocker && !ReviewOnly && view.ProjectTests.IsChecked == true ? Required(view.Tests, "Completá el comando de pruebas del proyecto.") : "",
            HiddenDir = useDocker && !ReviewOnly && view.Hidden.IsChecked == true ? Required(view.HiddenFolder, "Elegí una carpeta de pruebas ocultas fuera del proyecto.") : "",
            HiddenTests = useDocker && !ReviewOnly && view.Hidden.IsChecked == true ? Required(view.HiddenCommand, "Indicá cómo ejecutar las pruebas ocultas.") : "",
            Performance = useDocker && !ReviewOnly && view.Timed.IsChecked == true ? Required(view.Performance, "Indicá qué comando querés medir.") : "",
        };
        try { return spec with { Criteria = ReadCriteria() }; }
        catch (InvalidOperationException)
        {
            Reveal(view.CriteriaEditor);
            throw;
        }
    }

    private void UpdateSummary()
    {
        RefreshHiddenValidation();
        var source = view.SourceBox.Text.Trim();
        view.ProjectButton.Content = source.Length == 0 ? "Elegir carpeta" : "Cambiar carpeta";
        view.ProjectNameLabel.Text = source.Length == 0 ? "Proyecto" : ProjectName(source);
        view.SourceBox.Visibility = source.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var count = participants.Count;
        view.SummaryRuns.Text = count switch
        {
            0 when ready && !loading => "Elegí un modelo y un esfuerzo.",
            0 => "",
            1 => "1 corrida",
            _ => $"{count} corridas"
        };
        var delivery = ReviewOnly ? (count == 1 ? "1 informe" : $"{count} informes")
            : count == 1 ? "1 copia" : $"{count} copias";
        view.SummaryCount.Text = count == 0 ? "" : $"{delivery} · Original intacto" + (UseDockerMode ? " · Docker" : "");
        view.EvaluationMode.Visibility = ReviewOnly ? Visibility.Collapsed : Visibility.Visible;
        view.ResetCopiesDir.Visibility = UsesDefaultCopiesDir ? Visibility.Collapsed : Visibility.Visible;
        view.DeliveryHint.Text = ReviewOnly ? "Cada modelo entrega su análisis sin editar archivos."
            : "Cada modelo trabaja en su propia copia. El proyecto original queda intacto.";
        view.DockerState.Text = UseDockerMode ? Session ? "Sesión de Codex" : "Controlado" : "Desactivado";
        view.DockerState.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            UseDockerMode ? "AccentSecondary" : "TextMuted");
        view.ReportHint.Visibility = ReviewOnly ? Visibility.Visible : Visibility.Collapsed;
        var issue = CandidateError;
        if (view.CandidateWarning.Text.Length > 0 && view.Message.Text == view.CandidateWarning.Text && view.Message.Text != issue)
            ShowMessage();
        view.CandidateWarning.Text = issue ?? "";
        view.CandidateWarning.Visibility = ready && !loading && participants.Count > 0 && issue != null ? Visibility.Visible : Visibility.Collapsed;
        view.AutomatedChecks.Visibility = ReviewOnly ? Visibility.Collapsed : Visibility.Visible;
        view.Protocol.Visibility = CodexOnly || Session ? Visibility.Visible : Visibility.Collapsed;
        view.ProtocolHint.Text = Session
            ? CodexOnly ? "Cada propuesta conserva el contexto en una sesión aislada de Codex. Los pasos cuentan operaciones sobre la copia."
                        : "La sesión requiere que todos los modelos sean de Codex. Cambiá de modo o revisá los modelos."
            : (CodexOnly ? "" : "Modo controlado · ") + "Todos usan las mismas herramientas aisladas en Linux. Cada paso solicita una respuesta al modelo.";
        view.EvaluationHint.Text = ReviewOnly ? "Compará los informes y elegí el que te resulte más útil."
            : "Cada propuesta se guarda en su propia carpeta para que las pruebes en tu entorno antes de votar.";
        var evaluation = new List<string> { ReviewOnly ? "Voto entre informes" : "Voto manual en tu entorno" };
        if (view.UseCriteria.IsChecked == true) evaluation.Add("Criterios propios");
        if (UseDockerMode && !ReviewOnly)
        {
            if (view.Interactive.IsChecked == true) evaluation.Add("Vista previa");
            if (view.ProjectTests.IsChecked == true) evaluation.Add("Pruebas del proyecto");
            if (view.Hidden.IsChecked == true) evaluation.Add("Pruebas ocultas");
            if (view.Timed.IsChecked == true) evaluation.Add("Rendimiento");
        }
        var measured = UseDockerMode && !ReviewOnly && view.Timed.IsChecked == true;
        var tests = UseDockerMode && !ReviewOnly && (view.ProjectTests.IsChecked == true || view.Hidden.IsChecked == true);
        view.ReviewEvidence.Text = ReviewOnly ? "Solo lectura. Recibís informes para comparar sin modificar los archivos."
            : (tests, measured) switch
            {
                (true, true) => "Se contrastan los casos configurados y los tiempos con la copia inicial.",
                (true, false) => "Se verifican solo los casos configurados. El rendimiento queda sin medir.",
                (false, true) => "Vas a comparar tiempos sin verificar automáticamente que los resultados coincidan.",
                _ when UseDockerMode && view.Interactive.IsChecked == true => "Se comprobará el arranque en Docker para la vista previa.",
                _ => "Cada propuesta parte de la misma base. Al terminar vas a ver el tiempo, los tokens y la cuota observada."
            };
        view.SummaryEvaluation.Text = string.Join(" · ", evaluation);
    }
}

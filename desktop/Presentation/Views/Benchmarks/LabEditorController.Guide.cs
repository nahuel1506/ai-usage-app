using System.Text.RegularExpressions;
using System.Windows;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private string suggestedName = "";
    private const string HiddenPathError = "El comando se ejecuta desde /lab. Indicá _hidden_eval o un archivo de esa carpeta para evaluar las pruebas ocultas.";
    [GeneratedRegex("""(?:^|[\s='"])(?:\./|/lab/)?_hidden_eval(?=$|[/\s'"])""")]
    private static partial Regex HiddenPath();

    private bool HiddenCommandValid => ReviewOnly || view.Hidden.IsChecked != true || HiddenPath().IsMatch(view.HiddenCommand.Text);

    private void RefreshHiddenValidation()
    {
        view.StartButton.IsEnabled = CanStart;
        if (HiddenCommandValid && view.Message.Text == HiddenPathError) ShowMessage();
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
        UpdatePromptPreview();
    }

    private void UpdatePromptPreview() =>
        view.PromptPreview.Visibility = view.ExperimentName.Text == suggestedName ? Visibility.Collapsed : Visibility.Visible;

    private void InitializeGuide()
    {
        view.GuideSteps.StepRequested += MoveTo;
        view.Prompt.TextChanged += (_, _) => SuggestName();
        view.ExperimentName.TextChanged += (_, _) => UpdatePromptPreview();
        view.NextButton.Click += (_, _) => MoveTo(view.Step + 1);
        view.PreviousButton.Click += (_, _) => MoveTo(view.Step - 1);
        view.BasePicker.SelectionChanged += (_, _) => { UpdateSummary(); InspectSource(); };
        view.InspectAgain.Click += (_, _) => InspectSource(force: true);
        view.Tests.TextChanged += (_, _) => ShowSuggestion(view.SuggestTests, view.Tests, inspection?.SuggestedTests);
        view.Preview.TextChanged += (_, _) => ShowSuggestion(view.SuggestPreview, view.Preview, inspection?.SuggestedPreview);
        view.DockerImage.TextChanged += (_, _) => ShowSuggestion(view.SuggestImage, view.DockerImage, inspection?.SuggestedImage);
        view.SuggestTests.Click += (_, _) => ApplySuggestion(view.Tests, inspection?.SuggestedTests);
        view.SuggestPreview.Click += (_, _) => ApplySuggestion(view.Preview, inspection?.SuggestedPreview);
        view.SuggestImage.Click += (_, _) => ApplySuggestion(view.DockerImage, inspection?.SuggestedImage);
        view.Delivery.SelectionChanged += (_, _) => { UpdateSummary(); DisplayInspection(); };
        view.Category.SelectionChanged += (_, _) => UpdateSummary();
        view.Protocol.SelectionChanged += (_, _) => UpdateSummary();
        view.HiddenCommand.TextChanged += (_, _) => RefreshHiddenValidation();
        view.SourceBox.TextChanged += (_, _) => UpdateSummary();
        foreach (var option in new[] { view.ProjectTests, view.Hidden, view.Timed, view.Blind, view.UseCriteria, view.Interactive })
        {
            option.Checked += (_, _) => UpdateSummary();
            option.Unchecked += (_, _) => UpdateSummary();
        }
        view.ShowStep(0);
        UpdateSummary();
    }

    private void MoveTo(int step)
    {
        if (IsRunning || step is < 0 or > 2 || view.Step == step) return;
        ShowMessage();
        if (step > view.Step)
        {
            if (view.Step == 0)
            {
                try { ReadProject(); }
                catch (InvalidOperationException ex) { ShowMessage(ex.Message, true); return; }
            }
            if (step == 2)
            {
                try { ReadCandidates(); }
                catch (InvalidOperationException ex)
                {
                    view.ShowStep(1);
                    ShowMessage(ex.Message, true);
                    return;
                }
            }
        }
        UpdateSummary();
        view.ShowStep(step);
    }

    private bool ReviewOnly => view.Delivery.SelectedIndex == 1;
    private bool Session => view.Protocol.SelectedIndex == 1;
    private bool CodexOnly => participants.Count > 0 && participants.All(p => p.Effort?.Provider == QuotaLab.Core.Models.ProviderKind.Codex);

    private LabSpec ReadProject()
    {
        var source = Required(view.SourceBox, "Elegí la carpeta del proyecto.");
        var prompt = Required(view.Prompt, "Escribí qué querés pedirles a los modelos.");
        if (string.IsNullOrWhiteSpace(view.ExperimentName.Text)) SuggestName();
        var preview = !ReviewOnly && view.Interactive.IsChecked == true;
        var port = 3000;
        if (preview && (!int.TryParse(view.Port.Text, out port) || port is < 1 or > 65535))
        {
            view.AutomatedChecks.IsExpanded = true;
            throw new InvalidOperationException("Revisá el puerto de la vista previa.");
        }
        if (!HiddenCommandValid)
        {
            view.AutomatedChecks.IsExpanded = true;
            view.HiddenCommand.BringIntoView();
            view.HiddenCommand.Focus();
            throw new InvalidOperationException(HiddenPathError);
        }
        var spec = new LabSpec
        {
            Source = source,
            Name = view.ExperimentName.Text.Trim(),
            Working = view.BasePicker.SelectedIndex == 1,
            ParentId = parentId, ParentSlot = parentSlot,
            Category = view.Category.SelectedItem as string ?? Categories[0],
            Prompt = prompt, ReviewOnly = ReviewOnly, Mode = Session ? "session" : "controlled",
            Port = port,
            Preview = preview ? Required(view.Preview, "Completá el comando para iniciar la aplicación.") : "",
            Blind = view.Blind.IsChecked == true,
            Tests = !ReviewOnly && view.ProjectTests.IsChecked == true ? Required(view.Tests, "Completá el comando de pruebas del proyecto.") : "",
            HiddenDir = !ReviewOnly && view.Hidden.IsChecked == true ? Required(view.HiddenFolder, "Elegí una carpeta de pruebas ocultas fuera del proyecto.") : "",
            HiddenTests = !ReviewOnly && view.Hidden.IsChecked == true ? Required(view.HiddenCommand, "Indicá cómo ejecutar las pruebas ocultas.") : "",
            Performance = !ReviewOnly && view.Timed.IsChecked == true ? Required(view.Performance, "Indicá qué comando querés medir.") : "",
        };
        try { return spec with { Criteria = ReadCriteria() }; }
        catch (InvalidOperationException)
        {
            view.CriteriaEditor.BringIntoView();
            throw;
        }
    }

    private void UpdateSummary()
    {
        RefreshHiddenValidation();
        var source = view.SourceBox.Text;
        view.SummarySource.Text = string.IsNullOrWhiteSpace(source) ? "Sin elegir" : ProjectName(source);
        view.SummarySource.ToolTip = source;
        view.SummaryBase.Text = parentId.Length > 0 ? $"Desde la propuesta {parentSlot}"
            : view.BasePicker.SelectedIndex == 1 ? "Archivos actuales" : "Último commit";
        view.SummaryCount.Text = CountProposals switch
        {
            0 => "Sin modelos",
            1 => "1 propuesta",
            var count => $"{count} propuestas"
        };
        view.SummaryModels.Text = string.Join("\n", participants.Select(p =>
        {
            var mode = p.SkillMode switch { 2 => " · con y sin skills", 1 => " · con skills", _ => "" };
            return p.Effort == null ? "Falta elegir modelo" : $"{p.Effort.Model} · {p.Effort.EffortLabel}{mode}";
        }));
        view.AutomatedChecks.Visibility = ReviewOnly ? Visibility.Collapsed : Visibility.Visible;
        view.Protocol.Visibility = CodexOnly || Session ? Visibility.Visible : Visibility.Collapsed;
        view.ProtocolHint.Text = Session
            ? CodexOnly ? "Cada propuesta conserva el contexto en una sesión aislada de Codex. Los pasos cuentan operaciones sobre la copia."
                        : "La sesión requiere que todos los modelos sean de Codex. Cambiá de modo o revisá los modelos."
            : (CodexOnly ? "" : "Modo controlado · ") + "Todos usan las mismas herramientas aisladas. Cada paso solicita una respuesta al modelo.";
        view.EvaluationHint.Text = ReviewOnly ? "Compará los informes y elegí el que te resulte más útil."
            : "Guardá una carpeta por propuesta y probalas en tu entorno. Podés ejecutar tus propios tests antes de votar.";
        var evaluation = new List<string> { ReviewOnly ? "Voto entre informes" : "Voto manual en tu entorno" };
        if (view.UseCriteria.IsChecked == true) evaluation.Add("Criterios propios");
        if (!ReviewOnly)
        {
            if (view.Interactive.IsChecked == true) evaluation.Add("Vista previa");
            if (view.ProjectTests.IsChecked == true) evaluation.Add("Pruebas del proyecto");
            if (view.Hidden.IsChecked == true) evaluation.Add("Pruebas ocultas");
            if (view.Timed.IsChecked == true) evaluation.Add("Rendimiento");
        }
        var measured = !ReviewOnly && view.Timed.IsChecked == true;
        var tests = !ReviewOnly && (view.ProjectTests.IsChecked == true || view.Hidden.IsChecked == true);
        view.ReviewEvidence.Text = ReviewOnly ? "Solo lectura. Recibís informes para comparar sin modificar los archivos."
            : (tests, measured) switch
            {
                (true, true) => "Se contrastan los casos configurados y los tiempos con la copia inicial.",
                (true, false) => "Se verifican solo los casos configurados. El rendimiento queda sin medir.",
                (false, true) => "Vas a comparar tiempos sin verificar automáticamente que los resultados coincidan.",
                _ when view.Interactive.IsChecked == true => "Se comprobará el arranque en Docker para la vista previa.",
                _ => "Cada propuesta parte de la misma base. Al terminar vas a ver el tiempo, los tokens y la cuota observada."
            };
        view.SummaryEvaluation.Text = string.Join(" · ", evaluation);
        view.SummaryBlind.Text = (view.Blind.IsChecked == true ? "A ciegas" : "Modelos visibles") +
            (Session ? " · Sesión de Codex" : " · Controlado");
        view.FinalSummary.Text = $"{view.SummarySource.Text} · {view.SummaryBase.Text} · {view.SummaryCount.Text} · {view.SummaryBlind.Text}\n" +
            $"{view.SummaryModels.Text}\n{view.SummaryEvaluation.Text}";
    }
}

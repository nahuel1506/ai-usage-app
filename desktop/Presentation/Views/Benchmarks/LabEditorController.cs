using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QuotaLab.Core.Config;
using QuotaLab.Core.Formatting;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private static readonly string[] Categories =
        ["Funcionalidad", "Diseño y UX", "Arquitectura", "Optimización", "Errores", "Refactorización", "Otra"];
    private static readonly LabCriterion[] Defaults =
        [new("Funcionalidad", 30), new("Experiencia de uso", 25), new("Diseño visual", 15),
         new("Calidad del código", 15), new("Rendimiento", 10), new("Accesibilidad", 5)];

    private readonly LabView view;
    private readonly LabService service;
    private readonly LabResultsController results;
    private CancellationTokenSource? cancellation;
    private string parentId = "", parentSlot = "";
    private readonly List<(TextBox Name, TextBox Weight)> criteria = [];
    private bool ready;
    private LabCandidate[]? pendingCandidates;

    internal Func<bool, string?, Task<(VersusOption[] Options, SkillOption[] Skills, string Notice)>> LoadCatalog { get; set; } = null!;
    internal Func<string?, Task<SkillOption[]>>? DiscoverProjectSkills { get; set; }
    internal Func<string?> GetBlocker { get; set; } = null!;
    internal event Action<bool>? RunningChanged;
    internal bool IsRunning => cancellation is not null;

    internal LabEditorController(LabView view, LabService service, LabResultsView output)
    {
        this.view = view;
        this.service = service;
        results = new LabResultsController(output);
        results.ReviewSaved += InvalidateJournal;
        output.IsVisibleChanged += (_, _) => { if (!output.IsVisible) results.StopPreviews(); };
        view.Editor.IsVisibleChanged += OnEditorVisibilityChanged;
        view.LoadButton.Click += LoadTemplate;
        view.ProjectButton.Click += ChooseProject;
        view.CopiesDirButton.Click += ChooseCopiesDirectory;
        view.ResetCopiesDir.Click += (_, _) => SetCopiesDirectory(service.DefaultCopiesBaseDir);
        view.AddButton.Click += AddCandidate;
        view.Configurations.PickSkills = PickComparisonSkills;
        view.Configurations.Changed += ApplyConfigurations;
        view.ModelsHeading.RefreshButton.Click += Reload;
        view.RemoveRequested += RemoveCandidate;
        view.DuplicateRequested += DuplicateCandidate;
        view.CopyFromFirstRequested += CopySkillsFromFirst;
        view.ApplySkillsToAllRequested += ApplySkillsToAll;
        view.HiddenButton.Click += ChooseHidden;
        view.CriterionButton.Click += AddCriterion;
        view.RubricTools.Expanded += (_, _) => RefreshRubrics();
        view.ApplyRubric.Click += ApplyRubric;
        view.SaveRubric.Click += SaveRubric;
        view.RubricName.TextChanged += (_, _) => RefreshRubricButton();
        view.Recipe.SelectionChanged += RecipeChanged;
        view.TimeoutBox.TextChanged += (_, _) => ShowTimeLimit();
        ShowTimeLimit();
        void CheckDocker(object sender, RoutedEventArgs args) { InspectSource(); CheckEnvironment(force: true); }
        view.CheckDocker.Click += CheckDocker;
        view.CheckImage.Click += CheckDocker;
        view.DockerImage.TextChanged += (_, _) => CheckEnvironment();
        view.DockerImage.LostKeyboardFocus += (_, _) => CheckEnvironment();
        view.UseDocker.Checked += (_, _) => { UpdateSummary(); CheckEnvironment(); };
        view.UseDocker.Unchecked += (_, _) =>
        {
            view.ManualEvaluation.IsChecked = true;
            UpdateSummary();
            CheckEnvironment();
        };
        view.StartButton.Click += Start;
        view.SaveButton.Click += SaveTemplate;
        view.CancelButton.Click += Stop;

        view.Category.ItemsSource = Categories;
        view.Category.SelectedIndex = 0;
        view.Recipe.SelectedIndex = 0;
        var savedCopiesDir = AppSettings.Load().Benchmarks.LastLabCopiesDir;
        view.CopiesDirBox.Text = !string.IsNullOrWhiteSpace(savedCopiesDir) ? savedCopiesDir : service.DefaultCopiesBaseDir;
        SetCriteria([]);
        InitializeForm();
    }

    internal void InvalidateCatalog()
    {
        catalogRevision++;
        ready = false;
        if (view.Editor.IsVisible && LoadCatalog is not null) _ = RefreshCatalog(false);
    }

    private async void OnEditorVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        CheckEnvironment();
        if (!view.Editor.IsVisible)
        {
            inspecting?.Cancel();
            inspecting = null;
            inspection = null;
            view.StartButton.IsEnabled = false;
            return;
        }
        InspectSource();
        if (ready || IsRunning || LoadCatalog is null) return;
        RefreshTemplates();
        await RefreshCatalog(false);
    }

    private void ShowMessage(string message = "", bool error = false)
    {
        view.SettingsDialog.ShowMessage(message, error);
        view.Message.Text = message;
        view.Message.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        view.Message.SetResourceReference(TextBlock.ForegroundProperty, error ? "AccentDanger" : "TextMuted");
    }

    private string? SelectFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(Window.GetWindow(view)) == true ? dialog.FolderName : null;
    }

    private void ChooseProject(object sender, RoutedEventArgs e)
    {
        if (SelectFolder("Elegí el proyecto que querés comparar") is not { } source) return;
        var changed = !string.Equals(source, view.SourceBox.Text, StringComparison.OrdinalIgnoreCase);
        if (changed)
        {
            // Commands, private suites and downloads belong to the project that the user authorized.
            view.Npm.IsChecked = view.Hidden.IsChecked = view.Timed.IsChecked = view.Interactive.IsChecked = false;
            foreach (var box in new[] { view.Tests, view.HiddenFolder, view.HiddenCommand, view.Performance, view.Setup, view.Preview })
                box.Clear();
            view.Port.Text = "3000";
            view.Recipe.SelectedIndex = 0;
            view.ManualEvaluation.IsChecked = true;
            view.AutomatedChecks.IsExpanded = false;
            view.DockerImage.Text = "node:22-bookworm";
        }
        ShowMessage();
        SetSource(source, "", "");
    }

    private void ChooseCopiesDirectory(object sender, RoutedEventArgs e)
    {
        if (SelectFolder("Elegí la carpeta donde guardar las copias de cada modelo") is not { } folder) return;
        SetCopiesDirectory(folder);
    }

    private void SetCopiesDirectory(string folder)
    {
        view.CopiesDirBox.Text = folder;
        AppSettings.Update(s => s.Benchmarks.LastLabCopiesDir = UsesDefaultCopiesDir ? null : folder);
        ShowMessage();
        UpdateSummary();
    }

    private void SetSource(string source, string id, string slot, bool? working = null)
    {
        parentId = id;
        parentSlot = slot;
        view.SourceBox.Text = source;
        UpdateSummary();
        var git = Path.Combine(source, ".git");
        var hasGit = source.Length > 0 && (Directory.Exists(git) || File.Exists(git));
        var useWorking = working ?? !hasGit;
        // Keep the picker available to correct a saved commit choice if Git is gone.
        view.BasePicker.Visibility = id.Length == 0 && source.Length > 0 && (hasGit || !useWorking)
            ? Visibility.Visible : Visibility.Collapsed;
        view.BaseHint.Visibility = id.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        view.BaseHint.Text = id.Length > 0 ? $"Continuás desde la propuesta {slot}." : "";
        _ = RefreshProjectSkillsAsync(source);
        var index = useWorking ? 1 : 0;
        if (view.BasePicker.SelectedIndex == index) InspectSource();
        else view.BasePicker.SelectedIndex = index;
    }

    private void ChooseHidden(object sender, RoutedEventArgs e)
    {
        if (SelectFolder("Elegí una carpeta de tests fuera del proyecto") is { } folder)
            view.HiddenFolder.Text = folder;
    }

    private static (string Tests, string Hidden, string Preview) CommandsFor(int profile) => profile switch
    {
        1 => ("", "", "python3 -m http.server 3000"),
        2 => ("node --test", "node --test _hidden_eval/*.test.mjs", "npm start"),
        3 => ("python3 -m unittest discover -v", "python3 -m unittest discover -v -s _hidden_eval", "python3 -m http.server 3000"),
        _ => ("", "", "")
    };

    private void RecipeChanged(object sender, SelectionChangedEventArgs e)
    {
        var profile = view.Recipe.SelectedIndex;
        view.Npm.Visibility = profile is 1 or 3 ? Visibility.Collapsed : Visibility.Visible;
        if (view.Npm.Visibility != Visibility.Visible) view.Npm.IsChecked = false;
        var previous = e.RemovedItems.Count > 0 ? view.Recipe.Items.IndexOf(e.RemovedItems[0]) : 0;
        static string ImageFor(int index) => index is 1 or 3 ? "python:3.12" : "node:22-bookworm";
        if (profile > 0 && (string.IsNullOrWhiteSpace(view.DockerImage.Text) || view.DockerImage.Text == ImageFor(previous)))
            view.DockerImage.Text = ImageFor(profile);

        // Only replace an empty command or the previous profile's default.
        var before = CommandsFor(previous);
        var after = CommandsFor(profile);
        static void Update(TextBox field, string previous, string next)
        {
            if (string.IsNullOrWhiteSpace(field.Text) || field.Text == previous) field.Text = next;
        }
        Update(view.Tests, before.Tests, after.Tests);
        Update(view.HiddenCommand, before.Hidden, after.Hidden);
        Update(view.Preview, before.Preview, after.Preview);
    }

    private void SetCriteria(LabCriterion[] values)
    {
        view.CriteriaRows.Children.Clear();
        criteria.Clear();
        view.UseCriteria.IsChecked = values.Length > 0;
        if (values.Length == 0) AddRow(new("", 1));
        else foreach (var value in values) AddRow(value);
    }

    private void AddCriterion(object sender, RoutedEventArgs e) => AddRow(new("", 1));

    private void AddRow(LabCriterion item)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var name = new TextBox { Text = item.Name, MaxLength = 80 };
        var weight = new TextBox { Text = item.Weight.ToString(CultureInfo.CurrentCulture), Width = 58, Margin = new Thickness(8, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(name, "Nombre del criterio");
        System.Windows.Automation.AutomationProperties.SetName(weight, "Peso relativo");
        var remove = new Button { Content = "×", Width = 28, Padding = new Thickness(2), Margin = new Thickness(6, 0, 0, 0),
            ToolTip = "Quitar criterio" };
        System.Windows.Automation.AutomationProperties.SetName(remove, "Quitar criterio");
        remove.Click += (_, _) =>
        {
            criteria.Remove((name, weight));
            view.CriteriaRows.Children.Remove(dock);
            RefreshWeights();
        };
        DockPanel.SetDock(remove, Dock.Right);
        dock.Children.Add(remove);
        DockPanel.SetDock(weight, Dock.Right);
        dock.Children.Add(weight);
        dock.Children.Add(name);
        view.CriteriaRows.Children.Add(dock);
        criteria.Add((name, weight));
        weight.TextChanged += (_, _) => RefreshWeights();
        RefreshWeights();
    }

    private static bool TryWeight(TextBox weight, out double number) =>
        double.TryParse(weight.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number)
            && double.IsFinite(number) && number is >= 0 and <= 10000;

    private void RefreshWeights()
    {
        var total = 0d;
        foreach (var (_, weight) in criteria)
        {
            if (!TryWeight(weight, out var n)) { view.CriteriaTotal.Text = "Revisá los pesos"; return; }
            total += n;
        }
        view.CriteriaTotal.Text = total == 100 ? "Peso total 100 %" : $"Peso total {total:0.##} · se ajusta a 100 %";
    }

    private LabCriterion[] ReadCriteria(bool normalize = true)
    {
        if (view.UseCriteria.IsChecked != true) return [];
        var chosen = new List<LabCriterion>();
        foreach (var (name, weight) in criteria)
        {
            if (!TryWeight(weight, out var number))
                throw new InvalidOperationException("Revisá los pesos de los criterios. Usá valores entre 0 y 10.000.");
            if (number == 0) continue;
            var title = Required(name, "Escribí el nombre del criterio o elegí peso 0.");
            if (chosen.Any(c => c.Name.Equals(title, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Cada criterio necesita un nombre distinto.");
            chosen.Add(new(title, number));
        }
        if (chosen.Count == 0) throw new InvalidOperationException("Elegí algún peso mayor que cero o desactivá la puntuación.");
        if (!normalize) return chosen.ToArray();
        var total = chosen.Sum(c => c.Weight);
        return chosen.Select(c => c with { Weight = c.Weight / total * 100 }).ToArray();
    }

    private void Reveal(FrameworkElement field)
    {
        for (DependencyObject? parent = field; parent != null; parent = LogicalTreeHelper.GetParent(parent))
        {
            if (parent is Expander expander) expander.IsExpanded = true;
            if (parent == view.SettingsDialog && view.IsVisible)
            {
                view.SettingsDialog.Open(view.SettingsToggle, field);
                return;
            }
        }
        field.BringIntoView();
        field.Focus();
    }

    private string Required(TextBox field, string reason)
    {
        if (!string.IsNullOrWhiteSpace(field.Text)) return field.Text.Trim();
        Reveal(field);
        throw new InvalidOperationException(reason);
    }

    private bool UsesDefaultCopiesDir => string.Equals(view.CopiesDirBox.Text.Trim(), service.DefaultCopiesBaseDir,
        StringComparison.OrdinalIgnoreCase);

    private bool TryTimeLimit(out int seconds) =>
        int.TryParse(view.TimeoutBox.Text, out seconds) && seconds is >= 30 and <= 7200;

    private void ShowTimeLimit() => view.SettingsToggle.Content = TryTimeLimit(out var seconds)
        ? $"Ajustes · {Formatters.PromptDuration(seconds * 1000L)}" : "Ajustes · Revisá el tiempo";

    private LabSpec ReadSpec()
    {
        var useDocker = UseDockerMode;
        var steps = 60;
        if (useDocker && (!int.TryParse(view.MaxStepsBox.Text, out steps) || steps is < 1 or > 240))
        {
            Reveal(view.MaxStepsBox);
            throw new InvalidOperationException("Elegí entre 1 y 240 pasos por propuesta.");
        }
        if (!TryTimeLimit(out var timeout))
        {
            Reveal(view.TimeoutBox);
            throw new InvalidOperationException("Usá un tiempo límite entre 30 y 7200 segundos por modelo.");
        }
        var effectiveCopiesDir = UsesDefaultCopiesDir ? "" : view.CopiesDirBox.Text.Trim();
        return ReadProject() with
        {
            CopiesDir = effectiveCopiesDir,
            Candidates = ReadCandidates(),
            Image = useDocker ? Required(view.DockerImage, "Indicá una imagen Linux instalada en Docker.") : "",
            Npm = useDocker && !ReviewOnly && view.Npm.IsChecked == true,
            Setup = useDocker && !ReviewOnly ? view.Setup.Text.Trim() : "",
            InspectedHash = inspection?.Hash ?? "",
            Timeout = timeout, MaxSteps = steps,
        };
    }

    private void Edit(LabSpec spec)
    {
        BeginEditor();
        suggestedName = "";
        view.ExperimentName.Text = spec.Name;
        var isDockerSpec = !string.Equals(spec.Mode, "native", StringComparison.OrdinalIgnoreCase);
        dockerForTests = false;
        view.UseDocker.IsChecked = isDockerSpec;
        view.DockerSection.IsExpanded = isDockerSpec;
        view.CopiesDirBox.Text = !string.IsNullOrWhiteSpace(spec.CopiesDir)
            ? spec.CopiesDir
            : AppSettings.Load().Benchmarks.LastLabCopiesDir ?? service.DefaultCopiesBaseDir;
        SetSource(spec.Source, spec.ParentId, spec.ParentSlot, spec.Working);
        view.Delivery.SelectedIndex = spec.ReviewOnly ? 1 : 0;
        view.Protocol.SelectedIndex = spec.Mode == "session" ? 1 : 0;
        view.MaxStepsBox.Text = spec.MaxSteps.ToString();
        view.Category.SelectedIndex = Math.Max(0, Array.IndexOf(Categories, spec.Category));
        view.Prompt.Text = spec.Prompt;
        view.Recipe.SelectedIndex = 0;
        view.Blind.IsChecked = spec.Blind;
        view.Npm.IsChecked = spec.Npm;
        view.DockerImage.Text = string.IsNullOrWhiteSpace(spec.Image) ? "node:22-bookworm" : spec.Image;
        view.Setup.Text = spec.Setup;
        view.Tests.Text = spec.Tests;
        if (isDockerSpec && !spec.ReviewOnly && spec.Tests.Length > 0) view.ProjectTests.IsChecked = true;
        else view.ManualEvaluation.IsChecked = true;
        view.HiddenFolder.Text = spec.HiddenDir;
        view.HiddenCommand.Text = spec.HiddenTests;
        view.Hidden.IsChecked = spec.HiddenTests.Length > 0 || spec.HiddenDir.Length > 0;
        view.Performance.Text = spec.Performance;
        view.Timed.IsChecked = spec.Performance.Length > 0;
        view.Preview.Text = spec.Preview;
        view.Interactive.IsChecked = spec.Preview.Length > 0;
        view.Port.Text = spec.Port.ToString();
        view.AutomatedChecks.IsExpanded = isDockerSpec && !spec.ReviewOnly && (spec.Npm || spec.Setup.Length > 0 ||
            view.ProjectTests.IsChecked == true || view.Hidden.IsChecked == true ||
            view.Timed.IsChecked == true || view.Interactive.IsChecked == true);
        view.TimeoutBox.Text = spec.Timeout.ToString();
        SetCriteria(spec.Criteria);
        view.RubricName.Clear();
        view.RubricTools.IsExpanded = false;
        pendingCandidates = null;
        if (spec.Candidates.Length > 0)
        {
            if (loading || !ready) pendingCandidates = spec.Candidates;
            else RestoreCandidates(spec.Candidates);
        }
        UpdateSummary();
        CheckEnvironment();
        view.EditorScroll.ScrollToTop();
    }

    internal void ImportProject(LabSpec spec)
    {
        if (!IsRunning) Edit(spec);
    }

    private void RefreshTemplates(string? name = null)
    {
        try
        {
            var templates = service.Templates();
            view.TemplatePicker.ItemsSource = templates;
            view.TemplatePicker.SelectedItem = templates.FirstOrDefault(t => t.Name == name) ?? templates.FirstOrDefault();
            view.TemplatePicker.Visibility = templates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (view.RubricTools.IsExpanded) RefreshRubrics();
        }
        catch (Exception ex) { ShowMessage($"No se pudieron leer las plantillas. {ex.Message}", true); }
    }

    private void SaveTemplate(object sender, RoutedEventArgs e)
    {
        try
        {
            var spec = ReadSpec();
            service.SaveTemplate(spec);
            RefreshTemplates(spec.Name);
            ShowMessage("Borrador guardado en este equipo.");
        }
        catch (Exception ex) { ShowMessage(ex.Message, true); }
    }

    private void LoadTemplate(object sender, RoutedEventArgs e)
    {
        if (view.TemplatePicker.SelectedItem is LabSpec spec) Edit(spec);
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        if (IsRunning || !CanStart) return;
        if (GetBlocker() is { } blocker) { ShowMessage(blocker, true); return; }
        LabSpec spec;
        try { spec = ReadSpec(); }
        catch (Exception ex) { ShowMessage(ex.Message, true); return; }

        using var cts = new CancellationTokenSource();
        LabExperiment? completed = null;
        cancellation = cts;
        try
        {
            runningItem = LabJournalItem.From(new LabExperiment
            {
                Id = "preparing", Spec = spec, Created = DateTimeOffset.Now, Status = "En curso"
            });
            RunningChanged?.Invoke(true);
            InvalidateJournal();
            view.RunningName.Text = spec.Name;
            view.RunLog.Clear();
            view.SettingsDialog.Close();
            view.Phase.Text = string.Equals(spec.Mode, "native", StringComparison.OrdinalIgnoreCase)
                ? "Preparando las copias aisladas del proyecto…"
                : "Verificando el aislamiento y preparando la copia…";
            view.CancelButton.IsEnabled = true;
            view.Editor.Visibility = Visibility.Collapsed;
            view.Running.Visibility = Visibility.Visible;
            var progress = new Progress<string>(message =>
            {
                if (cancellation != cts) return;
                view.Phase.Text = message.Length > 220 ? message[..220] + "…" : message;
                if (view.RunLog.Text.Length > 60_000) view.RunLog.Text = view.RunLog.Text[^40_000..];
                view.RunLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
                view.RunLog.ScrollToEnd();
            });
            completed = await service.RunAsync(spec, progress, cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ShowEditor();
            ShowMessage("Prueba cancelada. Las entregas guardadas aparecen en Resultados.");
        }
        catch (Exception ex)
        {
            ShowEditor();
            ShowMessage(ex.Message, true);
        }
        finally
        {
            view.Running.Visibility = Visibility.Collapsed;
            cancellation = null;
            runningItem = null;
            RunningChanged?.Invoke(false);
            InvalidateJournal();
        }
        if (completed is not null) Completed?.Invoke(completed.Id);
    }

    private void Stop(object sender, RoutedEventArgs e) => Cancel();

    internal void Cancel()
    {
        view.CancelButton.IsEnabled = false;
        view.Phase.Text = "Cancelando y cerrando los entornos aislados…";
        cancellation?.Cancel();
    }
}

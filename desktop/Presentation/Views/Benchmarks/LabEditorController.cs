using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabEditorController
{
    private readonly LabView view;
    private readonly LabService service;
    private readonly LabResultsController results;
    private CancellationTokenSource? cancellation;
    private string parentId = "", parentSlot = "";
    private LabCriterion[] criteria = [];
    private string copiesDirectory;
    private string category = "";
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
        copiesDirectory = DefaultDestination;
        results = new LabResultsController(output);
        results.ReviewSaved += InvalidateJournal;
        output.IsVisibleChanged += (_, _) => { if (!output.IsVisible) results.StopPreviews(); };
        view.Editor.IsVisibleChanged += OnEditorVisibilityChanged;
        InitializeCandidates();
        view.LoadButton.Click += (_, _) => TryEdit(OpenDrafts);
        view.ProjectButton.Click += (_, _) => TryEdit(() => ChooseProject());
        view.PreviewMessageButton.Click += (_, _) => PreviewMessage();
        view.CopiesButton.Click += (_, _) => ShowCopies();
        view.CriteriaButton.Click += (_, _) => OpenCriteria();
        view.RulesPanel.CopiesDestination = () => copiesDirectory;
        view.RulesPanel.ChangeCopiesDestination = () => ChooseCopiesDirectory();
        view.RulesPanel.Initialize(service);
        view.RulesPanel.RulesChanged += UpdateSummary;
        view.StartButton.Click += Start;
        view.SaveButton.Click += (_, _) => TryEdit(SaveDraft);
        view.CancelButton.Click += Stop;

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
        if (!view.Editor.IsVisible)
        {
            inspecting?.Cancel();
            inspecting = null;
            inspection = null;
            view.StartButton.IsEnabled = false;
            return;
        }
        CheckDrafts();
        InspectSource();
        if (ready || IsRunning || LoadCatalog is null) return;
        await RefreshCatalog(false);
    }

    private void TryEdit(Action action)
    {
        try { action(); }
        catch (Exception ex) when (LabRulesPanel.IsStorageError(ex)) { ShowMessage(ex.Message, true); }
    }

    internal void ShowMessage(string message = "", bool error = false)
    {
        view.Message.Text = message;
        view.Message.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        view.Message.SetResourceReference(TextBlock.ForegroundProperty, error ? "AccentDanger" : "TextMuted");
    }

    private string? SelectFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(Window.GetWindow(view)) == true ? dialog.FolderName : null;
    }

    internal void ChangeProject(string source)
    {
        if (IsRunning) return;
        source = LabRules.FolderKey(source);
        if (!source.Equals(LabRules.FolderKey(view.SourceBox.Text), StringComparison.OrdinalIgnoreCase))
        {
            view.LegacyNotice.Visibility = Visibility.Collapsed;
            SetDraft(null);
            category = "";
            ExperimentName = "";
        }
        ShowMessage();
        SetSource(source, "", "", working: true);
    }

    private void SetSource(string source, string id, string slot, bool working, LabSpec? replay = null)
    {
        parentId = id;
        parentSlot = slot;
        if (source.Length > 0)
        {
            recentFolders.RemoveAll(path => path.Equals(source, StringComparison.OrdinalIgnoreCase));
            recentFolders.Insert(0, source);
            if (recentFolders.Count > 12) recentFolders.RemoveAt(12);
        }
        view.SourceBox.Text = source;
        if (replay != null) view.RulesPanel.RestoreRules(replay);
        else view.RulesPanel.SetSource(source);
        var git = Path.Combine(source, ".git");
        var hasGit = source.Length > 0 && (Directory.Exists(git) || File.Exists(git));
        // Keep a saved commit choice recoverable if Git disappeared.
        view.BasePicker.Visibility = id.Length == 0 && source.Length > 0 && (hasGit || !working)
            ? Visibility.Visible : Visibility.Collapsed;
        view.BaseHint.Visibility = id.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        view.BaseHint.Text = id.Length > 0 ? $"Continuás desde la propuesta {slot}." : "";
        _ = RefreshProjectSkillsAsync(source);
        var index = working ? 1 : 0;
        if (view.BasePicker.SelectedIndex == index) InspectSource();
        else view.BasePicker.SelectedIndex = index;
        UpdateSummary();
    }

    private void Reveal(FrameworkElement field)
    {
        if (view.IsVisible) view.Editor.UpdateLayout();
        field.BringIntoView();
        field.Focus();
    }

    private string Required(TextBox field, string reason)
    {
        if (!string.IsNullOrWhiteSpace(field.Text)) return field.Text.Trim();
        Reveal(field);
        throw new InvalidOperationException(reason);
    }

    private bool TryTimeLimit(out int seconds) =>
        int.TryParse(view.ExecutionPicker.TimeoutBox.Text, out seconds) && seconds is 0 or >= 30 and <= 7200;

    private LabSpec ReadSpec()
    {
        if (RoundsError is { } error)
        {
            Reveal(view.ExecutionPicker.RoundsInput);
            throw new InvalidOperationException(error);
        }
        if (!TryTimeLimit(out var timeout))
        {
            Reveal(view.ExecutionPicker.TimeoutBox);
            throw new InvalidOperationException(TimeError);
        }
        var source = Required(view.SourceBox, "Elegí la carpeta del proyecto.");
        var prompt = Required(view.Prompt, "Escribí qué querés pedirles a los modelos.");
        if (!view.RulesPanel.CanApply) throw new InvalidOperationException("Revisá las reglas antes de iniciar.");

        // Build from the visible fields only. Older drafts may contain commands or private test paths.
        return view.RulesPanel.ApplyTo(new LabSpec
        {
            Mode = "native", Image = "",
            Source = source,
            Working = view.BasePicker.SelectedIndex == 1,
            ParentId = parentId, ParentSlot = parentSlot,
            CopiesDir = UsesDefaultCopiesDir ? "" : copiesDirectory,
            InspectedHash = inspection?.Hash ?? "",
            Name = ExperimentName, Category = category,
            Prompt = prompt, Candidates = ReadCandidates(), Rounds = Rounds, Parallelism = view.ExecutionPicker.Parallelism,
            Blind = view.Blind.IsChecked == true,
            Criteria = criteria, Timeout = timeout
        });
    }

    private void ShowLegacyNotice(LabSpec spec)
    {
        var container = !string.Equals(spec.Mode, "native", StringComparison.OrdinalIgnoreCase);
        var commands = spec.HasLegacyCommands;
        var notice = spec.ReviewOnly ? "Antes pediste solo un informe. Cada modelo podrá editar su copia local."
                   : container || commands ? "Cada modelo trabajará en su propia copia local." : "";
        if (container) notice += " Esta prueba ya no usa Docker.";
        if (commands) notice += " QuotaLab omitirá los comandos guardados.";
        view.LegacyNotice.Text = notice;
        view.LegacyNotice.Visibility = notice.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Edit(LabSpec spec, bool fromDraft)
    {
        BeginEditor();
        SetDraft(fromDraft ? spec.Name : null);
        ExperimentName = spec.Name;
        category = spec.Category;
        copiesDirectory = !string.IsNullOrWhiteSpace(spec.CopiesDir) ? spec.CopiesDir : DefaultDestination;
        view.Prompt.Text = spec.Prompt;
        view.Blind.IsChecked = spec.Blind;
        view.ExecutionPicker.Parallelism = spec.Parallelism;
        view.ExecutionPicker.RoundsInput.Text = spec.Rounds.ToString();
        criteria = spec.Criteria;
        ShowLegacyNotice(spec);
        view.ExecutionPicker.TimeoutBox.Text = spec.Timeout.ToString();
        SetSource(spec.Source, spec.ParentId, spec.ParentSlot, spec.Working, fromDraft ? null : spec);
        pendingCandidates = null;
        if (spec.Candidates.Length > 0)
        {
            if (loading || !ready) pendingCandidates = spec.Candidates;
            else RestoreCandidates(spec.Candidates);
        }
        UpdateSummary();
        view.EditorScroll.ScrollToTop();
    }

    internal void ImportProject(LabSpec spec)
    {
        if (!IsRunning) Edit(spec, fromDraft: false);
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        if (PrepareRun() is { } spec) await RunPreparedAsync(spec);
    }

    internal LabSpec? PrepareRun()
    {
        if (IsRunning || !CanStart) return null;
        if (GetBlocker() is { } blocker) { ShowMessage(blocker, true); return null; }
        try
        {
            var spec = ReadSpec();
            service.ValidateRun(spec);
            return spec;
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message, true);
            view.Message.BringIntoView();
            return null;
        }
    }

    internal async Task RunPreparedAsync(LabSpec spec)
    {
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
            var tracker = new LabRunTracker(view, spec);
            view.CancelButton.IsEnabled = true;
            view.Editor.Visibility = Visibility.Collapsed;
            view.Running.Visibility = Visibility.Visible;
            var progress = new Progress<LabRunUpdate>(update =>
            {
                if (cancellation != cts || cts.IsCancellationRequested) return;
                tracker.Track(update);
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
            view.Conversation.Clear();
            cancellation = null;
            runningItem = null;
            RunningChanged?.Invoke(false);
            InvalidateJournal();
        }
        if (completed is not null)
        {
            Completed?.Invoke(completed.Id);
            ShowEditor();
        }
    }

    private void Stop(object sender, RoutedEventArgs e) => Cancel();

    internal void Cancel()
    {
        view.CancelButton.IsEnabled = false;
        view.Phase.Text = "Deteniendo la ejecución…";
        cancellation?.Cancel();
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabResultsController
{
    private sealed record CheckRow(string Name, string Status, bool? Passed, string Log, string Detail = "")
    {
        public bool HasLog => !string.IsNullOrWhiteSpace(Log);
        public bool HasDetail => Detail.Length > 0;
    }
    private sealed record CheckPair(string Name, CheckRow Left, CheckRow Right);
    private sealed record FileRow(string Status, string Path, string Patch)
    {
        public IReadOnlyList<LabDiffLine> Lines => LabDiffLine.Parse(Patch);
    }
    private sealed record FileComparison(string DiffTitle, bool HasFiles, IEnumerable<FileRow> Changes, bool Aligned)
    {
        public bool CanShowPatch => Aligned && HasFiles;
    }

    private sealed class Proposal(LabResult result, LabResult? original, bool blind, LabSpec spec,
        bool openCopies, bool voting, ProposalMetric[] metrics) : INotifyPropertyChanged
    {
        private readonly bool reviewOnly = spec.ReviewOnly;
        public string Slot => result.Slot;
        public bool Original => Slot == "Original";
        public bool Failed => !string.IsNullOrWhiteSpace(result.Error);
        public bool CanVote => !Original && !Failed;
        public bool MayChoose => voting && CanVote;
        public bool ShowUsage => !blind;
        public bool ShowShort { get; set; }
        public bool CanCompare => !reviewOnly && CanVote && original is not null && string.IsNullOrWhiteSpace(original.Error);
        public bool CanShare => !reviewOnly && CanVote && !blind;
        public string Report => string.IsNullOrWhiteSpace(result.Report)
            ? (reviewOnly && !Failed ? "Sin informe disponible." : "") : result.Report;
        public string ReportCaption => $"Informe de {Label.ToLowerInvariant()}";
        public bool HasReport => !string.IsNullOrWhiteSpace(Report) && !Failed;
        public string ChooseCaption => reviewOnly ? "Elegir informe" : "Elegir copia";
        public string TryCaption => Failed ? "Ver error" : reviewOnly ? "Leer" : "Detalle";
        public LabConversationEntry[] Conversation { get; } = blind ? [] : result.Conversation.Select(LabConversationEntry.From).ToArray();
        public bool HasConversation => Conversation.Length > 0;
        public bool HasWarnings => Conversation.Any(m => m.Kind == "warning");
        public string TryLabel => $"{TryCaption} · {Name}";
        private BenchmarkQuotaSplit? estimates;
        public string Short => blind ? "" : estimates?.Get(Slot, false) is { } h ? "≈ " + Percent(h)
            : UsageLabel(result.ShortReading, result.ShortQuota);
        public string Week => blind ? "" : estimates?.Get(Slot, true) is { } w ? "≈ " + Percent(w)
            : UsageLabel(result.WeekReading, result.WeekQuota);
        public string Time => blind ? "" : result.DurationMs > 0 ? PromptDuration(result.DurationMs) : "—";
        public string UsageValue { get; private set; } = blind ? "" : TokenSummary(result);
        public event PropertyChangedEventHandler? PropertyChanged;

        public void ShowEstimates(BenchmarkQuotaSplit? split)
        {
            estimates = split;
            Metrics = Metrics.Select(m => m.Label switch
            {
                ShortUsage => m with { Value = Short },
                WeekUsage => m with { Value = Week },
                _ => m
            }).ToArray();
            PropertyChanged?.Invoke(this, new(nameof(Short)));
            PropertyChanged?.Invoke(this, new(nameof(Week)));
            PropertyChanged?.Invoke(this, new(nameof(Metrics)));
        }

        public void ShowPrice(BenchmarkApiCost? cost, System.Windows.Media.Geometry icon)
        {
            if (blind || Original) return;
            UsageValue = cost?.FormatCompact() ?? "—";
            if (!Failed) Metrics = [.. Metrics, new(ApiLabel, UsageValue, icon)];
            PropertyChanged?.Invoke(this, new(nameof(UsageValue)));
            PropertyChanged?.Invoke(this, new(nameof(Metrics)));
        }
        public string SelectionLabel { get; } = result.Slot == "Original" ? "Base" :
            BenchmarkSlot.RoundLabel(result.Slot, result.Round, spec.Rounds);
        public bool HasFiles => result.Files.Length > 0;
        public bool CanOpenFolder => openCopies && CanVote;
        public string FolderCaption => $"Abrir carpeta de la copia {SelectionLabel}";
        public string? Page => CanOpenFolder && result.Files is [var file] && FileStatus(file) != "Eliminado" &&
            file.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? file.Path : null;
        public bool HasPage => Page is not null;
        public string PageCaption => $"Ver página {Slot}";
        public string Label => Original ? "Original" : $"Propuesta {SelectionLabel}";
        public string Name => reviewOnly ? $"Informe {SelectionLabel}" : CanOpenFolder ? $"Copia {SelectionLabel}" : Label;
        public string ModelCaption => string.IsNullOrEmpty(Model) ? Name : $"{Name} · {ModelLabel(Model, Effort)}";
        public string RowLabel => string.IsNullOrEmpty(Model) ? Name : $"{Name} · {Summary}";
        public string FileSummary => HasFiles ? string.Join(Environment.NewLine, result.Files.Take(5)
            .Select(f => $"{FileStatus(f)} · {f.Path}").Concat(result.Files.Length > 5 ? [$"y {result.Files.Length - 5} más"] : [])) : "";
        public bool HasChecks => result.Checks.Length > 0;
        public string? SkillsHint => !blind && result.Candidate?.Skills is { Length: > 0 } skills
            ? string.Join(", ", skills.Select(LabJournalItem.SkillLabel)) : null;
        public bool HasSummary => !blind && result.Candidate is not null;
        public string? Model => HasSummary ? result.Candidate?.Model : null;
        public string? Effort => HasSummary ? result.Candidate?.Effort : null;
        public string Summary => !HasSummary ? "" : result.Candidate?.Skills is { Length: > 0 } skills
            ? CountLabel(skills.Length, "skill") : "Sin skills";
        public ProposalMetric[] Metrics { get; set; } = metrics;
        public bool HasMetrics => Metrics.Length > 0;
        public bool Chosen { get; set; }
        public bool ShowsFiles => !reviewOnly && CanVote && HasFiles;
        public bool ShowsNoFiles => !reviewOnly && CanVote && !HasFiles;
        public string ChangesCaption => result.Files.Length == 1 ? "1 archivo · Ver cambios" : $"{result.Files.Length} archivos · Ver cambios";
        public string Error => blind ? "La ejecución falló. El detalle estará disponible después de votar." : result.Error;
        public string ChecksTitle => VerificationSummary(result, heading: true);
        public IEnumerable<CheckRow> Tests => result.Checks.Select(check => DescribeCheck(check,
            Original ? null : original?.Checks.FirstOrDefault(c => c.Name == check.Name), blind));
        public string DiffTitle => Original ? "Versión de referencia para todos los cambios."
            : Failed ? "Propuesta no disponible." : !HasFiles ? "Sin cambios frente al original."
            : result.Files.Length == 1 ? "1 archivo con cambios frente al original"
            : $"{result.Files.Length} archivos con cambios frente al original";
        public FileComparison Diff(bool aligned) => new(aligned ? $"{Label}   ·   {DiffTitle}" : DiffTitle,
            HasFiles, result.Files.Select(DescribeFile), aligned);

        private static FileRow DescribeFile(LabFile file) => new(FileStatus(file), file.Path,
            string.IsNullOrEmpty(file.Patch) ? "Sin diferencias de texto disponibles." : file.Patch);

        private static string FileStatus(LabFile file) => file.Status.ToLowerInvariant() switch
        {
            "added" or "a" => "Nuevo",
            "deleted" or "d" or "removed" => "Eliminado",
            "modified" or "m" => "Modificado",
            _ => file.Status
        };
    }

    private static string VerificationSummary(LabResult result, bool heading = false)
    {
        if (!string.IsNullOrWhiteSpace(result.Error)) return "Falló la ejecución";
        var checks = result.Checks.Where(c => c.Name != "Rendimiento").ToArray();
        if (checks.Length == 0) return heading ? "Sin pruebas de corrección" : "—";
        if (checks.Any(c => c.Status == "error" || c.Name == "Evaluación incompleta"))
            return "Error de ejecución · verificación incompleta";
        if (checks.All(c => c.Total.HasValue && c.Completed.HasValue))
        {
            long total = checks.Sum(c => (long)c.Total!.Value);
            long passed = checks.Sum(c => (long)c.Completed!.Value);
            if (total == 0) return "Sin verificar · sin pruebas";
            var counts = (total, passed) switch
            {
                (1, 1) => "1 test aprobado",
                (1, _) => checks.Any(c => c.Skipped == 1) ? "1 test omitido" : "1 test fallido",
                _ => $"{passed}/{total} tests aprobados"
            };
            if (checks.Any(c => Outcome(c) is null)) return counts + " · verificación incompleta";
            return passed == total && checks.Any(c => !c.Passed) ? counts + " · verificación fallida" : counts;
        }
        return checks.Length == 1 ? "Sin verificar · sin conteo" : "Verificación incompleta · faltan resultados";
    }

    private string Scope()
    {
        if (current.Spec.ReviewOnly) return "Solo lectura · Los hallazgos requieren confirmación independiente.";
        var checks = current.Results.SelectMany(r => r.Checks).ToArray();
        bool timing = checks.Any(c => c.Name == "Rendimiento");
        bool tests = checks.Any(c => c.Name != "Rendimiento");
        return (tests, timing) switch
        {
            (false, false) => "Evaluación manual",
            (false, true) => "Solo se midió el comando de rendimiento. La corrección de los resultados queda sin verificar.",
            (true, false) => "Las verificaciones se limitan a los casos ejecutados. No se midió el rendimiento.",
            _ => "Se informan por separado los casos probados y el tiempo del comando de rendimiento."
        };
    }

    private LabService service = null!;
    private LabExperiment current = new();
    private Action<LabSpec> continueWith = null!;
    private Action refreshHistory = null!;
    private bool swapping;
    private bool exporting;
    private bool HasProposals => current.Results.Any(r => r.Slot != "Original" && string.IsNullOrWhiteSpace(r.Error));
    private bool Blind => current.Spec.Blind && current.Review is null && HasProposals;
    private bool Running => current.Status == "En curso";
    private bool CanSaveCopies => !Running && !current.Spec.ReviewOnly && HasProposals;
    private bool ManualEvaluation => !current.Spec.ReviewOnly &&
        string.IsNullOrWhiteSpace(current.Spec.Preview) && current.Results.All(r => r.Checks.Length == 0);
    private readonly LabResultsView view;
    internal string CurrentId => current.Id;
    internal event Action? ReviewSaved;

    internal LabResultsController(LabResultsView view)
    {
        this.view = view;
        view.QuotaNotice.Changed += () =>
        {
            foreach (var proposal in view.Proposals.Items.OfType<Proposal>())
                proposal.ShowEstimates(view.QuotaNotice.Estimates);
        };
        view.ContinueRequested += ContinueFrom;
        view.ChooseRequested += (sender, _) => PrepareVote((sender as Button)?.DataContext);
        view.ExportRequested += Export;
        view.SaveCopiesButton.Click += SaveCopies;
        view.OpenCopiesButton.Click += SaveCopies;
        view.SaveCopiesRequested += SaveCopies;
        view.PageRequested += OpenPage;
        view.FolderRequested += OpenFolder;
        view.TerminalRequested += OpenTerminal;
        view.ChangesRequested += OpenChanges;
        view.DiscardButton.Click += Discard;
        view.Save.Click += SaveReview;
        view.Vote.SelectionChanged += (_, _) => ReviewButtonState();
        view.RepeatButton.Click += (_, _) =>
        {
            if (!Running && !Blind) continueWith(current.Spec);
        };
        view.LeftPicker.SelectionChanged += SelectSide;
        view.RightPicker.SelectionChanged += SelectSide;
        view.FileProposalPicker.SelectionChanged += (_, _) => SelectFiles();
        view.TechnicalDetails.Collapsed += (_, _) => StopPreviews();
        view.Unloaded += LeaveView;
        view.OpenPair.Click += StartPreview;
        view.CapturePair.Click += StartPreview;
        view.Captures.PairReady += () => view.DetailTabs.SelectedItem = view.PreviewTab;
        view.Viewport.SelectionChanged += (_, _) => StopPreviews();
        view.OpenLeft.Click += StartPreview;
        view.OpenRight.Click += StartPreview;
        view.Stop.Click += StopClicked;
        view.DetailTabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, view.DetailTabs)) return;
            if (!view.PreviewTab.IsSelected) StopPreviews();
            UpdateTechnicalPanel();
        };
    }

    internal void ShowExperiment(LabService service, LabExperiment experiment, Action<LabSpec> continueWith, Action refreshHistory)
    {
        StopPreviews();
        this.service = service;
        this.continueWith = continueWith;
        this.refreshHistory = refreshHistory;
        current = experiment;
        projectCosts = null;
        view.CloseCopies();
        view.Scroller.ScrollToTop();
        view.Notice.Visibility = Visibility.Collapsed;
        var project = Path.GetFileName(Path.TrimEndingDirectorySeparator(current.Spec.Source));
        var title = current.Spec.Name;
        view.Title.Text = string.IsNullOrWhiteSpace(title) ? project : title;
        if (string.IsNullOrWhiteSpace(view.Title.Text)) view.Title.Text = "Prueba de proyecto";
        view.ProjectName = string.IsNullOrWhiteSpace(project) ? view.Title.Text : project;
        var mode = current.Spec.Mode switch
        {
            "session" => "Sesión de Codex",
            "native" => "Copias locales",
            _ => "Modo controlado"
        };
        view.Revision.Text = current.Hash is { Length: > 0 } hash
            ? $"{mode} · Huella de la copia {hash[..Math.Min(hash.Length, 12)]}" : mode;
        view.Revision.ToolTip = current.Hash;
        view.Prompt.Text = current.Spec.Message;
        view.PromptDetails.IsExpanded = view.TechnicalDetails.IsExpanded = false;
        view.PreviewTab.Visibility = view.PreviewBar.Visibility = !current.Spec.ReviewOnly && !string.IsNullOrWhiteSpace(current.Spec.Preview) && current.Results.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        Render();
        if (view.Comparison.Visibility == Visibility.Collapsed) Notify("Todavía no hay resultados para comparar.");
    }

    private void Render()
    {
        var original = current.Results.FirstOrDefault(r => r.Slot == "Original");
        var manual = ManualEvaluation;
        var blind = Blind;
        var copies = current.Results.Where(r => r.Slot != "Original").OrderBy(r => BenchmarkSlot.Number(r.Slot)).ToArray();
        var canSave = CanSaveCopies;
        Proposal Describe(LabResult r) => new(r, original, blind, current.Spec, canSave, !Running && current.Review == null,
            !blind && r.Slot != "Original" ? CopyMetrics(r) : []);
        var proposals = copies.Select(Describe).ToArray();
        var entries = original is null || current.Spec.ReviewOnly ? proposals : [.. proposals, Describe(original)];
        var available = proposals.Where(x => x.CanVote).ToArray();
        var showShort = !blind && copies.Any(r => !string.IsNullOrEmpty(r.ShortQuota));
        view.ShortHeader.Visibility = showShort ? Visibility.Visible : Visibility.Collapsed;
        foreach (var proposal in proposals)
        {
            proposal.ShowShort = showShort;
            proposal.Chosen = proposal.Slot == current.Review?.Vote;
        }
        AlignMetrics(proposals);
        view.Proposals.ItemsSource = proposals;
        view.UsageHeader.Text = "Tokens";
        UpdateQuotaNotice(blind || Running ? [] : copies);
        view.ProviderTotals.ItemsSource = blind ? null : UsageByProvider(current.Results).ToArray();
        if (!blind && !Running && current.Results.Any(r => r.Billing is { Length: > 0 }))
            _ = RefreshProjectCostsAsync(proposals);
        view.ColumnHeaders.Visibility = blind ? Visibility.Collapsed : Visibility.Visible;
        view.CopiesTitle.Text = current.Spec.ReviewOnly ? "Informes" : "Copias del proyecto";
        view.CompareButton.Content = current.Spec.ReviewOnly ? "Comparar informes" : "Comparar copias";
        view.CompareButton.Visibility = available.Length >= 2 ? Visibility.Visible : Visibility.Collapsed;
        view.Comparison.Visibility = proposals.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        view.EvidenceScope.Text = Scope() + " · Las pruebas de proyecto quedan fuera del ranking.";
        view.RepeatButton.Visibility = blind || Running ? Visibility.Collapsed : Visibility.Visible;
        view.Subtitle.Text = string.Join(" · ", new[] {
            view.ProjectName != view.Title.Text ? view.ProjectName : null,
            current.Created.LocalDateTime.ToString("dd/MM/yyyy HH:mm"),
            LabJournalItem.CountSummary("corrida", current.Spec.AttemptCount, current.Spec.Rounds, proposals.Length),
            current.Status is "Finalizado" ? null : current.Status, current.Spec.Category,
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        view.EditReview.Visibility = current.Review != null && !Running && HasProposals ? Visibility.Visible : Visibility.Collapsed;
        view.ComparisonDelta = manual && !blind ? Difference(copies) : null;
        view.ReviewNote.Text = current.Review?.Notes ?? "";
        view.ReviewNote.Visibility = string.IsNullOrWhiteSpace(view.ReviewNote.Text) ? Visibility.Collapsed : Visibility.Visible;
        view.Verdict.Text = current.Review?.Vote switch
        {
            "tie" => "Empate",
            "none" => "Ninguna",
            { } slot => $"Elegiste {proposals.FirstOrDefault(p => p.Slot == slot)?.ModelCaption ?? slot}",
            _ => Running ? "En curso" : !HasProposals ? "Sin entregas disponibles" : blind ? "Evaluación a ciegas" : "Tu evaluación"
        };

        swapping = true;
        view.LeftPicker.ItemsSource = entries;
        view.RightPicker.ItemsSource = entries;
        var single = available.Length == 1 && available[0].CanCompare;
        view.LeftPicker.SelectedItem = single ? entries.First(x => x.Original) : available.FirstOrDefault() ?? entries.FirstOrDefault();
        view.RightPicker.SelectedItem = single ? available[0] : available.Skip(1).FirstOrDefault() ?? entries.FirstOrDefault(x => x != view.LeftPicker.SelectedItem);
        view.RightPicker.Visibility = entries.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        view.FileProposalPicker.ItemsSource = available;
        view.FileProposalPicker.SelectedItem = available.FirstOrDefault(p => p.HasFiles) ?? available.FirstOrDefault();
        view.FileProposalPicker.Visibility = available.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        swapping = false;
        RefreshComparison();
        SelectFiles();
        RenderReview(available);
        view.ReviewSection.IsExpanded = current.Review is null;
        UpdateExportButtons();

        view.MetricsPanel.Visibility = !blind && !manual && proposals.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        if (view.MetricsPanel.Visibility == Visibility.Visible) RenderMetrics(copies);
        else view.Metrics.ItemsSource = null;

        view.ChangesTab.Visibility = !current.Spec.ReviewOnly && available.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        view.TestsTab.Visibility = current.Results.Any(r => r.Checks.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
        view.FilesAction.Visibility = view.ChangesTab.Visibility == Visibility.Visible && !available.Any(p => p.HasFiles)
            ? Visibility.Visible : Visibility.Collapsed;
        view.TestsAction.Visibility = view.TestsTab.Visibility;
        view.PreviewAction.Visibility = view.PreviewTab.Visibility;
        var details = view.DetailTabs.Items.OfType<TabItem>().Where(x => x.Visibility == Visibility.Visible).ToArray();
        view.TechnicalDetails.Visibility = details.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (details.Length == 1)
        {
            view.TechnicalDetails.Header = details[0].Header;
            view.DetailTabs.Template = (ControlTemplate)view.Resources["SingleDetail"];
        }
        else
        {
            view.TechnicalDetails.Header = "Archivos y verificaciones";
            view.DetailTabs.ClearValue(Control.TemplateProperty);
        }
        view.DetailTabs.SelectedItem = details.FirstOrDefault();
        UpdateTechnicalPanel();
        ReviewButtonState();
    }

    private void UpdateTechnicalPanel() =>
        view.ComparedVersions.Visibility = view.TestsTab.IsSelected || view.PreviewTab.IsSelected
            ? Visibility.Visible : Visibility.Collapsed;

    private void SelectFiles()
    {
        if (swapping) return;
        var proposal = view.FileProposalPicker.SelectedItem as Proposal;
        view.FileDiff.Content = proposal?.Diff(true);
        view.ProposalExport.Content = proposal;
    }

    private void OpenChanges(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Proposal { ShowsFiles: true } proposal } ||
            !view.FileProposalPicker.Items.Contains(proposal)) return;
        view.FileProposalPicker.SelectedItem = proposal;
        view.Review(view.ChangesTab);
    }

    private void SelectSide(object sender, SelectionChangedEventArgs e)
    {
        if (swapping) return;
        StopPreviews();
        if (view.LeftPicker.SelectedItem == view.RightPicker.SelectedItem && e.RemovedItems.Count > 0)
        {
            swapping = true;
            (sender == view.LeftPicker ? view.RightPicker : view.LeftPicker).SelectedItem = e.RemovedItems[0];
            swapping = false;
        }
        RefreshComparison();
    }

    private void RefreshComparison()
    {
        AlignChecks();
        RefreshPreviewActions();
    }

    private void AlignChecks()
    {
        var left = (view.LeftPicker.SelectedItem as Proposal)?.Tests.ToList() ?? [];
        var right = (view.RightPicker.SelectedItem as Proposal)?.Tests.ToList() ?? [];
        var missing = new CheckRow("", "Sin prueba", null, "");
        var pairs = new List<CheckPair>();
        // Match by name and occurrence, even if a check is missing on one side.
        foreach (var check in left)
        {
            var index = right.FindIndex(r => r.Name == check.Name);
            pairs.Add(new CheckPair(check.Name, check, index < 0 ? missing : right[index]));
            if (index >= 0) right.RemoveAt(index);
        }
        pairs.AddRange(right.Select(r => new CheckPair(r.Name, missing, r)));
        view.CheckPairs.ItemsSource = pairs.OrderByDescending(p => p.Left.Passed != p.Right.Passed)
            .ThenByDescending(p => p.Left.Passed == false || p.Right.Passed == false).ToArray();
    }

    internal static string TokenSummary(LabResult result)
    {
        if (result.Tokens.HasValue) return ShortNumber(result.Tokens);
        if (!result.MeasuredTokens.HasValue || result.MeasuredCalls is not > 0) return "—";
        var subtotal = $"{ShortNumber(result.MeasuredTokens)} · parcial";
        if (result.Calls > result.MeasuredCalls)
            return $"{subtotal} ({Number(result.MeasuredCalls)} de {Number(result.Calls)})";
        if (result.Calls == result.MeasuredCalls && !string.IsNullOrEmpty(result.Error))
            return $"{subtotal} ({CountLabel(result.MeasuredCalls.Value, "llamada")})";
        return "—";
    }

    private void RenderMetrics(LabResult[] results)
    {
        var original = current.Results.FirstOrDefault(r => r.Slot == "Original");
        var reference = original?.Checks.FirstOrDefault(c => c.Name == "Rendimiento");
        static Visibility When(bool present) => present ? Visibility.Visible : Visibility.Collapsed;
        view.ShortColumn.Visibility = When(results.Any(r => !string.IsNullOrWhiteSpace(r.ShortQuota)));
        view.WeekColumn.Visibility = When(results.Any(r => !string.IsNullOrWhiteSpace(r.WeekQuota)));
        view.MetricsHint.Visibility = When(view.ShortColumn.Visibility == Visibility.Visible || view.WeekColumn.Visibility == Visibility.Visible);
        view.ChecksColumn.Visibility = When(results.Any(r => !string.IsNullOrWhiteSpace(r.Error) || r.Checks.Any(c => c.Name != "Rendimiento")));
        view.PerformanceColumn.Visibility = When(results.Any(r => r.Checks.Any(c => c.Name == "Rendimiento")));
        view.GradeColumn.Visibility = When(current.Spec.Criteria.Length > 0 && current.Review?.Scores.Count > 0);
        view.DurationColumn.Visibility = When(results.Any(r => r.DurationMs > 0));
        var continuous = current.Spec.Mode == "session";
        view.CallsColumn.Header = continuous ? "Operaciones" : "Pasos";
        view.CallsColumn.Visibility = When(results.Any(r => (continuous ? r.Operations : r.Calls).HasValue));
        view.TokensColumn.Visibility = When(results.Any(r => r.Tokens.HasValue || r.MeasuredTokens.HasValue));
        view.PlanColumn.Visibility = When(!Blind && results.Any(r => !string.IsNullOrWhiteSpace(r.Plan)));
        string Caption(LabResult result)
        {
            var slot = BenchmarkSlot.RoundLabel(result.Slot, result.Round, current.Spec.Rounds);
            return string.IsNullOrWhiteSpace(result.Candidate?.Model) ? $"Propuesta {slot}" :
                $"{slot} · {ModelLabel(result.Candidate.Model, result.Candidate.Effort)}";
        }
        view.Metrics.ItemsSource = results.Select(r => new
        {
            Label = Caption(r),
            Plan = Blind || string.IsNullOrWhiteSpace(r.Plan) ? "—" : r.Plan,
            Short = string.IsNullOrWhiteSpace(r.ShortQuota) ? "—" : r.ShortQuota,
            Week = string.IsNullOrWhiteSpace(r.WeekQuota) ? "—" : r.WeekQuota,
            Tests = VerificationSummary(r),
            Performance = Performance(r.Checks.FirstOrDefault(c => c.Name == "Rendimiento"), reference),
            Grade = Grade(current.Review?.Scores.GetValueOrDefault(r.Slot)),
            Duration = r.DurationMs > 0 ? PromptDuration(r.DurationMs) : "—",
            Calls = Number(continuous ? r.Operations : r.Calls),
            Tokens = TokenSummary(r)
        }).ToArray();
    }

    private void Notify(string text, bool error = false)
    {
        view.Notice.Text = text;
        view.Notice.SetResourceReference(TextBlock.ForegroundProperty, error ? "AccentDanger" : "AccentSuccess");
        view.Notice.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ContinueFrom(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Proposal { CanShare: true } proposal }) return;
        StopPreviews();
        continueWith(current.Spec with { ParentId = current.Id, ParentSlot = proposal.Slot });
    }

    private void UpdateExportButtons()
    {
        string? copies = null;
        if (CanSaveCopies)
        {
            try { copies = service.ExistingCopies(current); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        }
        view.SaveCopiesButton.Visibility = CanSaveCopies && copies is null ? Visibility.Visible : Visibility.Collapsed;
        view.OpenCopiesButton.Visibility = copies is null ? Visibility.Collapsed : Visibility.Visible;
        view.OpenCopiesButton.ToolTip = copies;
        view.OpenCopiesButton.IsEnabled = view.SaveCopiesButton.IsEnabled = CanSaveCopies && !exporting;
        view.Proposals.IsEnabled = view.ReviewRail.IsEnabled = view.CompareButton.IsEnabled = !exporting;
        view.DiscardButton.IsEnabled = !Running && !exporting;
    }

    private async void SaveCopies(object sender, RoutedEventArgs e) => await OpenSavedCopies();

    private async void OpenPage(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Proposal proposal } && proposal.Page is { } page)
            await OpenSavedCopies(proposal, page);
    }

    private async void OpenFolder(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Proposal { CanOpenFolder: true } proposal })
            await OpenSavedCopies(proposal);
    }

    private async void OpenTerminal(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Proposal { CanOpenFolder: true } proposal })
            await OpenSavedCopies(proposal, terminal: true);
    }

    private async Task OpenSavedCopies(Proposal? proposal = null, string? page = null, bool terminal = false)
    {
        if (!CanSaveCopies || exporting || (proposal is not null && !view.Proposals.Items.Contains(proposal))) return;
        var experiment = current;
        exporting = true;
        UpdateExportButtons();
        Notify("Preparando las copias…");
        try
        {
            var destination = await service.SaveOrFindCopiesAsync(experiment);
            if (current.Id != experiment.Id || !view.IsVisible) return;
            if (proposal is not null && page is not null)
                LabExternalWindows.OpenCopyPage(service.PageInCopy(experiment, proposal.Slot, page), experiment.Spec.Source);
            else
            {
                var folder = proposal is null ? destination : service.CopyFolder(experiment, proposal.Slot);
                var start = terminal ? LabExternalWindows.CopyTerminal(folder)
                                     : new ProcessStartInfo(folder) { UseShellExecute = true, Verb = "open" };
                Process.Start(start)?.Dispose();
            }
            Notify("");
        }
        catch (Exception error) { if (current.Id == experiment.Id) Notify(error.Message, true); }
        finally
        {
            exporting = false;
            UpdateExportButtons();
        }
    }

    private async void Export(object sender, RoutedEventArgs e)
    {
        if (exporting || sender is not Button { DataContext: Proposal { CanShare: true } proposal,
            Tag: "copy" or "branch" or "patch" or "code" } button) return;
        if (button.Tag as string == "patch" && !proposal.HasFiles) return;
        var experiment = current;
        var patch = button.Tag as string == "patch";
        var branch = button.Tag as string == "branch";
        var code = button.Tag as string == "code";
        string dest;
        var name = $"QuotaLab-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        if (patch)
        {
            var dialog = new SaveFileDialog { Title = "Guardar cambios en un parche nuevo", FileName = name + ".patch",
                CreateTestFile = false, AddToRecent = false, OverwritePrompt = false,
                Filter = "Parche de Git (*.patch)|*.patch", DefaultExt = ".patch", CheckFileExists = false, CheckPathExists = true };
            if (dialog.ShowDialog(Window.GetWindow(view)) != true) return;
            dest = dialog.FileName;
        }
        else
        {
            var dialog = new OpenFolderDialog { Title = branch
                ? "Crear un repositorio nuevo con las ramas base y proposal fuera del original"
                : "Elegí dónde crear una carpeta nueva, fuera de tus proyectos" };
            if (dialog.ShowDialog(Window.GetWindow(view)) != true) return;
            dest = Path.Combine(dialog.FolderName, name);
        }
        exporting = true;
        UpdateExportButtons();
        try
        {
            await service.ExportAsync(experiment.Id, proposal.Slot, dest, patch, branch);
            if (code)
            {
                try { LabExternalWindows.Inspect(dest, experiment.Spec.Source); }
                catch (Exception error)
                {
                    if (experiment.Id == current.Id) Notify($"Copia exportada en {dest}. {error.Message}", true);
                    return;
                }
            }
            if (experiment.Id == current.Id) Notify($"{(patch ? "Parche guardado" : "Copia exportada")} en {dest}");
        }
        catch (Exception error)
        {
            if (experiment.Id == current.Id) Notify(error.Message, true);
        }
        finally
        {
            exporting = false;
            UpdateExportButtons();
        }
    }

    private void Discard(object sender, RoutedEventArgs e)
    {
        if (Running || exporting || MessageBox.Show(Window.GetWindow(view),
            "Se eliminarán la copia inicial, las propuestas y la evaluación de este experimento. Las exportaciones se conservan. ¿Descartar?",
            "Descartar experimento", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        StopPreviews();
        try { service.Discard(current.Id); }
        catch (Exception error) { Notify(error.Message, true); return; }
        refreshHistory();
    }
}

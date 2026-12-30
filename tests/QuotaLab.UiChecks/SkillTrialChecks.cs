using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;
using static Program;

internal static class SkillTrialChecks
{
    private const string Skill = "pruebas-primero";

    internal static void Run()
    {
        var comparison = new SkillComparisonView([], id => id);
        Layout(comparison, 660, 360);
        if (!Descendants<Button>(comparison).Any(b => AutomationProperties.GetName(b) == "Probar esta skill"))
            throw new Exception("Una skill sin historial debe poder probarse desde la ficha.");
        Prepare();
        PairedResults();
        FromChatToLibrary();
        Console.WriteLine("OK · Probar una skill de Chats con y sin ella en la Biblioteca");
    }

    private static void Prepare()
    {
        var form = new SkillTrialView(Skill);
        var skill = new SkillOption(Skill, @"C:\skills\pruebas-primero\SKILL.md", "digest", "Agentes", "Agentes");
        var other = skill with { FilePath = "other", ContentHash = "version2", SourceLabel = "Claude Code" };
        var sql = new TaskTemplate("native/sql", "SQL", "", "", NativeTask: "sql");
        var docker = new TaskTemplate("terminal/one", "Harbor", "", "", HarborTask: "one");
        var high = new VersusOption("a", ProviderKind.Codex, "gpt", "Codex", "GPT", "high", "Alto", "a");
        var low = high with { Key = "b", EffortRaw = "low", EffortLabel = "Bajo" };
        var claude = new VersusOption("c", ProviderKind.ClaudeCode, "claude", "Claude", "Sonnet", "high", "Alto", "c");
        SkillTrialController.Selection? selected = null;
        form.Controller.Prepared += result => selected = result;
        form.Controller.Populate([sql, docker, sql with { Id = "custom", IsCustom = true }],
            [high, low, claude], [skill, other, skill with { Name = "otra" }], null);
        Layout(form, 645, 540);
        if (form.Apply.IsEnabled || form.Origins.Items.Count != 2 || form.Tests.Items.Count != 2)
            throw new Exception("No se debe elegir una versión ambigua ni ofrecer una prueba personalizada sin consigna.");
        form.Origins.SelectedIndex = 1;
        var checks = Descendants<CheckBox>(form).ToArray();
        if (checks.Length != 2 || !form.Apply.IsEnabled || form.Count.Text != "6 ejecuciones")
            throw new Exception("Debe haber un modelo por fila y tres rondas por variante.");
        checks[0].IsChecked = false;
        if (form.Apply.IsEnabled) throw new Exception("Se necesita al menos un modelo.");
        checks[0].IsChecked = checks[1].IsChecked = true;
        form.Tests.SelectedValue = docker.Id;
        if (form.Apply.IsEnabled) throw new Exception("No se pueden preparar pruebas de Harbor con Claude Code.");
        form.Tests.SelectedValue = sql.Id;
        form.Rounds.Text = "0";
        if (form.Apply.IsEnabled) throw new Exception("No se pueden preparar cero rondas.");
        form.Rounds.Text = "21";
        Descendants<ComboBox>(form.Models).First().SelectedItem = low;
        if (!form.Apply.IsEnabled || form.Count.Text != "84 ejecuciones" || selected != null)
            throw new Exception("El recuento debe incluir ambas variantes de cada modelo sin ejecutar nada.");
        ClickAndLayout(form, form.Apply);
        if (selected is not { Rounds: 21, Choices: [var left, var right] } || selected.TaskId != sql.Id ||
            left.Option != low || right.Option != claude || !selected.Choices.All(c => c.Compare && c.Skills.SequenceEqual([other.FilePath])))
            throw new Exception("El borrador no conserva exactamente los esfuerzos, la prueba, las rondas o la única skill elegida.");

        var missing = new SkillTrialView(Skill);
        missing.Controller.Populate([sql], [high], [skill with { Name = "otra" }], null);
        if (missing.Apply.IsEnabled || !missing.Note.Text.Contains("skill"))
            throw new Exception("Una skill ausente debe explicarse sin sustituirla.");

        var picker = new SkillTrialView("", chooseSkill: true);
        picker.Controller.Populate([sql], [high], [skill, other, skill with { Name = "otra", FilePath = "otra" }], null);
        if (picker.Apply.IsEnabled || picker.SkillPicker.Items.Count != 2)
            throw new Exception("El acceso general debe agrupar las versiones y esperar la elección de una skill.");
        picker.SkillPicker.SelectedItem = "otra";
        if (!picker.Apply.IsEnabled || picker.OriginPath.Text != "otra")
            throw new Exception("Una skill sin ambigüedad debe poder probarse directamente.");
        picker.SkillPicker.SelectedItem = Skill;
        if (picker.Apply.IsEnabled || picker.Origins.SelectedIndex != -1 || picker.SourceRow.Visibility != Visibility.Visible)
            throw new Exception("Al cambiar de skill hay que descartar el origen anterior y elegir la versión.");
    }

    private static void PairedResults()
    {
        BenchmarkRun Attempt(int i, bool enabled, string batch)
        {
            var start = DateTimeOffset.UnixEpoch.AddMinutes(i);
            return new("native/sql-engine-forensics", false, new(start, start.AddSeconds(50),
                "Codex", "Plus", "codex", "gpt-6.3-astra", "high", 50000, 1,
                BenchmarkReading.Unavailable, BenchmarkReading.Unavailable, "Suite",
                SkillsLabel: enabled ? Skill : null, SkillsHash: enabled ? "digest" : null,
                SkillsActivated: enabled ? [Skill] : null),
                new("tests", i, 20, "v1", null), $"r{i}", BatchId: batch,
                Trial: new(0, 1, 1, true, SkillNames: enabled ? [Skill] : null), Origin: BenchmarkRun.Suite,
                Protocol: new("v1", "astra", 300, enabled ? "digest" : null, true));
        }
        var baseline = Attempt(1, false, "ab");
        var withSkill = Attempt(2, true, "ab");
        var later = Attempt(3, false, "other");
        var match = BenchmarkComparisons.ForSkill(Skill, [baseline, withSkill, later], null).Single();
        if (match.Without?.Runs is not [var run] || run != baseline)
            throw new Exception("Una prueba posterior no puede reemplazar la referencia de la misma ronda.");
        var live = withSkill with { Trial = withSkill.Trial! with { SuiteId = "new" } };
        var bad = baseline with { Trial = baseline.Trial! with { SuiteId = "new" },
            Attempt = baseline.Attempt with { SkillsActivated = [Skill] } };
        if (BenchmarkComparisons.ForSkill(Skill, [bad, live, later], null).Length != 0)
            throw new Exception("No se debe comparar con una referencia que activó skills ni suplirla con una tanda ajena.");
        var partial = baseline with { Trial = baseline.Trial! with { SuiteId = "new", Rounds = 2 } };
        if (BenchmarkComparisons.ForSkill(Skill, [partial, live, later], null).Length != 0)
            throw new Exception("Las tandas deben coincidir también en las rondas declaradas.");
        var report = new BenchmarkBatchReport();
        report.Show([baseline, withSkill], new Dictionary<string, BenchmarkApiCost>());
        Layout(report, 960, 800);
        if (!Descendants<SkillComparisonView>(report).Any() ||
            !Descendants<TextBlock>(report).Any(t => t.Text.Contains("Activación registrada en 1 de 1")))
            throw new Exception("La entrega debe comparar las variantes y distinguir la activación registrada.");
        report.Show([later], new Dictionary<string, BenchmarkApiCost>());
        Layout(report, 960, 800);
        if (Descendants<SkillComparisonView>(report).Any())
            throw new Exception("La comparación quedó visible en un informe ajeno.");
    }

    private static void FromChatToLibrary()
    {
        const string name = "ql-prueba-de-ficha-local";
        var data = Environment.GetEnvironmentVariable("QUOTALAB_DATA_DIR")!;
        if (!Path.GetFullPath(data).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Se necesita un directorio de prueba.");
        var root = Directory.CreateDirectory(Path.Combine(data, "trial-skills"));
        var path = Path.Combine(root.CreateSubdirectory(name).FullName, "SKILL.md");
        File.WriteAllText(path, "Prueba de interfaz");
        var window = new MainWindow();
        var layer = window.ActivityDialogs;
        void WaitFor(Func<bool> ready)
        {
            var end = Environment.TickCount64 + 6000;
            while (!ready())
            {
                if (Environment.TickCount64 >= end)
                    throw new Exception("No se pudo preparar la prueba desde la ficha.");
                layer.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
                Thread.Sleep(5);
            }
            Layout(layer, 1040, 760);
        }
        try
        {
            FieldInfo Field(string key) => typeof(MainWindow).GetField(key, BindingFlags.NonPublic | BindingFlags.Instance)!;
            Field("cachedRuntimeDiagnostics").SetValue(window, Array.Empty<RuntimeDiagnostic>());
            Field("requestedVersusCatalogs").SetValue(window, true);
            Field("benchmarkSkillsFolder").SetValue(window, root.FullName);
            window.Current.Detected = true;
            window.Current.SetCliPath("offline");
            var catalog = (Dictionary<ProviderKind, BenchmarkModelOption[]>)Field("versusLiveCatalogs").GetValue(window)!;
            catalog[window.Current.Kind] = [new("demo", "Demo", null, [new("high", "demo")])];
            var before = BenchmarkStore.ReadResultScopes().Local.Length;
            var history = new SkillHistory([new SkillUsage(name, 1, 1, 0)], 1, 1, "Proyecto", "Hoy",
                _ => [new("s", "p", "Chat", null, DateTimeOffset.Now, "manual", name, default)]);
            var summary = HierarchyRenderer.ChatSummaries([], true, new(), _ => null, history, _ => { }, false);
            layer.Children.Add(summary);
            Layout(layer, 1040, 760);
            void Shortcut(string label) => ClickAndLayout(layer, Descendants<Button>(summary)
                .Single(b => AutomationProperties.GetName(b).StartsWith(label, StringComparison.Ordinal)));
            Shortcut("Comparar esfuerzos");
            if (layer.CurrentContent is not EffortGuideView guide || guide.Back.Visibility != Visibility.Collapsed)
                throw new Exception("El acceso de Chats debe abrir la comparación directamente, sin una lista anterior.");
            ClickAndLayout(layer, guide.Close);
            Shortcut("Probar una skill");
            if (layer.CurrentContent is not SkillTrialView direct || direct.Back.Visibility != Visibility.Collapsed)
                throw new Exception("El acceso de Chats debe abrir el formulario directamente.");
            WaitFor(() => direct.Apply.IsEnabled);
            var picker = Descendants<ComboBox>(direct).Single(b => AutomationProperties.GetName(b) == "Skill a probar");
            if (!name.Equals(picker.SelectedValue) || window.BenchmarksPanel.Mounted != null)
                throw new Exception("Debe priorizar la skill usada sin navegar ni ejecutar pruebas.");
            ClickAndLayout(layer, direct.Close);
            layer.Children.Remove(summary);
            SkillCard.Open(layer, new Button(), history, history.Skills[0], null, layer.Back, _ => { }, true);
            var card = (SkillCardView)layer.CurrentContent!;
            WaitFor(() => card.BenchmarkSlot.Child is SkillComparisonView);
            SkillTrialView Open()
            {
                ClickAndLayout(layer, Descendants<Button>(card).Single(b => AutomationProperties.GetName(b) == "Probar esta skill"));
                return (SkillTrialView)card.Content;
            }
            ClickAndLayout(layer, Open().Back);
            if (window.BenchmarksPanel.Mounted != null || card.Expanded?.Key != "p")
                throw new Exception("Volver de la preparación debe conservar la ficha y el editor.");
            var trial = Open();
            WaitFor(() => trial.Apply.IsEnabled);
            trial.Rounds.Text = "4";
            ClickAndLayout(layer, trial.Apply);
            var editor = window.BenchmarksPanel.Mounted!.RunTab;
            var level = editor.Configurations.Cards.Single().Active.Single();
            if (layer.IsOpen || !level.Compared || level.Selections.Single().Single() != path ||
                editor.ExecutionPicker.Parallelism != 1 || editor.BenchmarkRunButton.Content as string != "Iniciar 8 ejecuciones" ||
                window.SelectedExecutionTasks().Single().Id != trial.Tests.SelectedValue as string ||
                editor.TrackingPanel.Visibility == Visibility.Visible || BenchmarkStore.ReadResultScopes().Local.Length != before)
                throw new Exception("Biblioteca no conservó la pareja de la ficha para revisarla antes de iniciar.");

            var benchmarks = window.BenchmarksPanel.Mounted!;
            ClickAndLayout(benchmarks, benchmarks.ResultsButton);
            ClickAndLayout(benchmarks, benchmarks.Library.SkillTrialButton);
            if (layer.CurrentContent is not SkillTrialView resultTrial || resultTrial.SkillPicker.Visibility != Visibility.Visible)
                throw new Exception("Resultados debe permitir elegir una skill sin pasar por Chats.");
            WaitFor(() => resultTrial.SkillPicker.Items.Count > 0);
            if (resultTrial.Apply.IsEnabled || resultTrial.SkillPicker.SelectedIndex != -1)
                throw new Exception("Resultados no debe iniciar una comparación ni seleccionar una skill automáticamente.");
        }
        finally { window.Close(); }
    }
}

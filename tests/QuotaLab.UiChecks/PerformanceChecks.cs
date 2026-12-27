using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Views.Activity;
using static ShellChecks;

// Run once per process. Don't show the window: Loaded would connect the collectors.
internal static class PerformanceChecks
{
    public static void Run()
    {
        Program.LoadThemes();
        using var process = Process.GetCurrentProcess();
        var window = default(MainWindow)!;
        var overview = Measure(() => window = new MainWindow());
        var firstVisit = Measure(() => Navigate(window, "BenchmarksNav"));
        Navigate(window, "OverviewNav");
        var returnVisit = Measure(() => Navigate(window, "BenchmarksNav"));
        window.Close();
        // Approximately one month of 5 h periods. Opening a chat only needs the selected one.
        var date = DateTimeOffset.UnixEpoch;
        var periods = Enumerable.Range(0, 144).Select(i => new ActivityPeriod(
            i.ToString(), $"Bloque {i}", date.AddHours(i * 5), date.AddHours(i * 5 + 5),
            i == 143, false, 8, "3 de 5 con medición", Estimated: 0.5)).ToArray();
        var ribbon = new ActivityPeriodRibbon();
        void ShowPeriods() => ribbon.Show(periods, periods[^1].Key, false, true, _ => { }, _ => { });
        var openChatPeriods = Measure(ShowPeriods);
        var changeChatPeriods = Measure(() =>
        {
            for (var i = 0; i < 20; i++)
            {
                periods = periods.Select(p => p with { Value = i }).ToArray();
                ShowPeriods();
            }
        });
        // Switching sort order must not parse every prompt or rebuild the period ribbon.
        var projects = Enumerable.Range(1, 24).Select(id => new
        {
            project = $"Proyecto {id}", projectReference = id.ToString(), dropWeek = 1,
            chats = new[] { new { session = $"chat-{id}", title = $"Hilo {id}", dropWeek = 1,
                items = Enumerable.Range(1, 50).Select(i => new
                {
                    reference = $"{id}-{i}", at = date.AddMinutes(id + i), model = "demo",
                    statusWeek = "observed", dropWeek = 0.02, tokens = 1000
                }) } }
        });
        var week = JsonSerializer.SerializeToElement(new { windowId = "w", startsAt = date, endsAt = date.AddDays(7),
            pool = "codex", hasOfficialWeek = true, weeklyProjects = projects, usedPct = 24 });
        var host = new StackPanel();
        var state = new HierarchySelectionState();
        void Draw() => HierarchyRenderer.Render(host, new(), [week], state, ProviderKind.Codex, false, true,
            true, null, _ => { }, new WindowBenchmarkLookup([], null), _ => { });
        Draw();
        var sortDirectory = Measure(() =>
        {
            for (var i = 0; i < 10; i++)
            {
                var label = i % 2 == 0 ? "Ordenar por mayor uso" : "Ordenar por actividad más reciente";
                Program.Descendants<Button>(host).Single(b => AutomationProperties.GetName(b) == label)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        });
        // Keep parsing and ranking outside the cost of opening a skill or refreshing the tree.
        var history = CreateSkillHistory(date);
        void OpenSkill()
        {
            if (history.For("escribir").Length != 2160)
                throw new InvalidOperationException("El perfil de la skill debe recuperar 9 prompts por chat.");
        }
        OpenSkill();
        var openSkill = Measure(OpenSkill);

        var sessions = Enumerable.Range(0, 12000).Select(i =>
            new SessionOption($"s{i}", $"Chat {i}", date.AddMinutes(i), false, $"p{i % 120}", false)).ToArray();
        var folders = Enumerable.Range(0, 120).Select(i => new ProjectOption($"p{i}", $"Proyecto {i}")).ToArray();
        var tree = new ObservableCollection<ExplorerRow>();
        void RefreshTree() => ActivityScopeTreeRenderer.Render(tree, folders, sessions, "p3", "*", ["p3"], "", ["q/s3", "q/s123"], "q/");
        RefreshTree();
        var refreshTree = Measure(RefreshTree);

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            overview, firstVisit, returnVisit, openChatPeriods, changeChatPeriods, sortDirectory, openSkill, refreshTree
        }));

        object Measure(Action action)
        {
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            var allocated = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            action();
            var elapsed = Stopwatch.GetElapsedTime(start);
            var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
            process.Refresh();
            return new
            {
                ms = elapsed.TotalMilliseconds,
                cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds,
                allocatedBytes = bytes,
                privateBytes = process.PrivateMemorySize64,
                workingSetBytes = process.WorkingSet64
            };
        }
    }

    private static SkillHistory CreateSkillHistory(DateTimeOffset start)
    {
        object Prompt(int chat, int index)
        {
            var at = start.AddMinutes(25 * chat + index);
            return new
            {
                reference = $"t{chat}-{index}", at, preview = $"Revisión {index}",
                model = $"gpt-demo-{index % 5}", statusWeek = "observed", dropWeek = 0.01,
                skills = index % 3 == 0 ? new[]
                {
                    new { name = "escribir", at, origin = "manual" },
                    new { name = "revisar", at = at.AddSeconds(15), origin = "agent" }
                } : []
            };
        }

        object Chat(int id) => new
        {
            session = $"s{id}", title = $"Chat {id}", prompts = 25,
            items = Enumerable.Range(0, 25).Select(i => Prompt(id, i))
        };

        var entries = Enumerable.Range(0, 24).Select(p =>
        {
            var project = JsonSerializer.SerializeToElement(new
            {
                project = $"Proyecto {p}", projectReference = $"p{p}", prompts = 250,
                chats = Enumerable.Range(p * 10, 10).Select(Chat)
            });
            return ActivityDirectoryEntry.From(project, false, true);
        }).ToArray();
        return SkillHistory.Directory(entries, null, new ChatBlockSelection("w", "Semana", 10080));
    }
}

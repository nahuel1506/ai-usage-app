using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private sealed record AccountProject(string Id, string Title, int Chats, int Prompts, DateTimeOffset? Last,
        double? Usage, ActivityReading Reading)
    {
        internal static AccountProject From(JsonElement row, bool weekly)
        {
            var chats = row.Rows("chats").ToArray();
            var items = chats.SelectMany(c => c.Rows("items"));
            var usage = row.Number(weekly ? "dropWeek" : "drop5h");
            return new(row.Text("projectReference") ?? row.Text("project") ?? "", row.Text("project") ?? "Sin proyecto",
                chats.Length, (int)(row.Count("prompts") ?? items.Count()), items.Max(i => i.Date("at")), usage,
                ActivityAllocationData.ScopeState(row, false, weekly, usage));
        }
    }

    private static void AccountProjects(StackPanel table, ActivityAccountRing ring, JsonElement[] projects,
        ActivityAllocationData allocation, bool weekly, JsonElement window, WindowBenchmarkSummary benchmarks,
        Action<string> openProject, Action? openBenchmarks, ActivityDirectoryState state, Action redraw)
    {
        var all = projects.Select(p => AccountProject.From(p, weekly))
            .OrderByDescending(p => p.Usage).ThenByDescending(p => p.Last).ThenBy(p => p.Title, TextOrder).ToArray();
        var ordered = state.RecentFirst ? all.OrderByDescending(p => p.Last).ToArray() : all;
        var (visible, _) = state.Entries.Slice(ordered);
        var palette = ActivityAllocation.Colors;
        var colors = PageColors(all, visible);
        var rows = new DistributionTable(table, allocation.Reconciles ? ring : null, false, all.Length, state, redraw);

        foreach (var project in visible)
        {
            var hint = $"{project.Title} · {CountLabel(project.Chats, "chat")} · {CountLabel(project.Prompts, "prompt")}";
            if (project.Last is { } last) hint += $"\nÚltima actividad · {LocalTime(last)}";
            rows.Add(new(project.Title, project.Usage, colors[project], project.Reading, Number(project.Chats), Number(project.Prompts)),
                "Abrir proyecto " + project.Title, hint, () => openProject(project.Id));
        }

        void Breakdown() => ActivityAllocation.ShowPopup(table, "Consumo de la cuenta", _ =>
        {
            var content = new StackPanel();
            if (allocation.Account is { } total) content.Children.Add(AccountText($"{Percent(total)} usado", bold: true));
            if (allocation.Unassigned > 0)
            {
                var explanation = AccountText($"{Percent(allocation.Unassigned)} sin atribuir. Si se superponen chats o faltan lecturas, no se puede saber cuánto gastó cada proyecto.");
                explanation.TextWrapping = TextWrapping.Wrap;
                explanation.Margin = new Thickness(0, 8, 0, 8);
                content.Children.Add(explanation);
            }
            if (window.Number("exactPp").HasValue)
                content.Children.Add(QuotaBreakdown(window, "Uso que no se pudo atribuir a un proyecto ni a una prueba.", benchmarks: benchmarks));
            return content;
        });
        if (allocation.Account.HasValue)
        {
            ring.EnableBreakdown(Breakdown);
            if (allocation.Reconciles)
            {
                var others = allocation.Projects.Where(p => !visible.Any(v => v.Id == p.Reference)).ToArray();
                var remaining = others.Sum(p => p.Usage ?? 0);
                if (remaining > 0)
                    rows.Add(new(CountLabel(others.Length, "proyecto") + " más", remaining, palette[^2]),
                        "Ver el resto de los proyectos", "Consumo de los proyectos de las otras páginas",
                        () => ActivityAllocation.ShowPopup(table, "Otros proyectos", close =>
                            ActivityAllocation.ProjectList(others, weekly, id => { close(); openProject(id); })));
                if (allocation.Benchmarks > 0)
                    rows.Add(new("Benchmarks", allocation.Benchmarks, Ui.Theme("AccentPurple")),
                        "Abrir benchmarks", "Consumo atribuido a las pruebas de QuotaLab", openBenchmarks ?? Breakdown);
                if (allocation.Unassigned > 0)
                    rows.Add(new("Sin atribuir", allocation.Unassigned, palette[^1]), "Cómo se calcula el uso sin atribuir",
                        "Consumo que no se pudo asociar a un proyecto ni a una prueba", Breakdown);
            }
            else
            {
                ring.Add("Consumo de la cuenta", allocation.Account.Value, Ui.Theme("AccentPrimary"));
                var note = AccountText("Las mediciones por proyecto no coinciden con el total de la cuenta.", muted: true);
                note.TextWrapping = TextWrapping.Wrap;
                table.Children.Add(AccountLink(note, "Ver mediciones de la cuenta", Breakdown));
            }
        }
        if (projects.Length == 0) table.Children.Add(AccountText("Sin prompts registrados en este período.", muted: true));
        rows.Pager(state, all.Length, redraw);
    }
}

using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static void ProjectChats(StackPanel table, ActivityAccountRing ring, WindowEntry[] chats,
        ActivityAllocationData allocation, bool weekly, bool hasWeekly, bool current, string project,
        ActivityDirectoryState state, Action redraw, Action<string> openProject, Action<string> openChat)
    {
        var metric = weekly ? "dropWeek" : "drop5h";
        var status = weekly ? "statusWeek" : "status5h";
        double? Quota(WindowEntry chat) => chat.Data.Number(metric);
        var ranked = chats.OrderByDescending(Quota).ThenByDescending(c => c.At).ThenBy(c => c.Title, TextOrder).ToArray();
        var ordered = state.RecentFirst ? ranked.OrderByDescending(c => c.At).ToArray() : ranked;
        var (visible, pages) = state.Entries.Slice(ordered);
        var colors = PageColors(ranked, visible);
        var palette = ActivityAllocation.Colors;
        // A reset or a capped reading can make the measured chats disagree with the
        // project. Never stretch slices to conceal an inconsistent or unknown total.
        var projectUse = allocation.Usage;
        var account = allocation.Account;
        var matches = projectUse.HasValue && Math.Abs(chats.Sum(c => Quota(c) ?? 0) - projectUse.Value) < .005;
        var fits = !account.HasValue || projectUse <= account + .005;
        var rows = new DistributionTable(table, matches && fits ? ring : null, true, chats.Length, state, redraw);
        foreach (var chat in visible)
        {
            var usage = Quota(chat);
            var reading = ActivityAllocationData.ScopeState(chat.Data, true, weekly, usage);
            var complete = chat.Items.Count(i => i.Text(status) == "observed" && i.Number(metric).HasValue);
            var measured = $"{Number(complete)} de {Number(chat.Items.Length)}";
            var preview = CleanPromptPreview(chat.Latest.Text("preview")).ReplaceLineEndings(" ");
            var title = chat.Title.ReplaceLineEndings(" ");
            var last = chat.At?.ToLocalTime();
            var showDate = weekly && (!current || last?.Date != DateTime.Today);
            var stamp = last?.ToString(showDate ? "dd/MM" : "HH:mm", Locale) ?? "—";
            var hint = title + (last is { } at ? $" · {LocalTime(at)}" : "") + $"\n{preview}\n{measured} prompts con medición completa";
            if (!weekly && hasWeekly)
            {
                var parts = chat.Data.Rows("weekDrops").ToArray();
                if (parts.Length > 1) hint += "\n" + WeekSegmentsHint(parts);
                else if (chat.Data.Number("dropWeek") is { } week) hint += $"\nCuota semanal en este tramo · {Percent(week)}";
            }
            rows.Add(new(title, usage, colors[chat], reading, stamp, measured, preview), "Abrir chat " + title, hint,
                chat.Session is { Length: > 0 } id ? () => openChat(id) : null);
        }

        if (pages > 1)
        {
            var otherUsage = ranked.Where(chat => !colors.ContainsKey(chat)).Sum(c => Quota(c) ?? 0);
            if (otherUsage > 0)
                rows.Add(new(CountLabel(chats.Length - visible.Length, "chat") + " más", otherUsage, palette[^2]),
                    "Ver más chats", "Consumo de los chats de las otras páginas. Ir a la página siguiente.", () =>
                    {
                        state.Entries.Page = (state.Entries.Page + 1) % pages;
                        redraw();
                    });
        }

        void Detail() => ActivityAllocation.ShowPopup(ring, "Cuota del proyecto", close =>
        {
            var panel = ActivityAllocation.Figures(allocation, weekly, hasWeekly);
            var others = allocation.Projects.Where(p => p.Reference != project).ToArray();
            if (allocation.Unassigned > 0)
                panel.Children.Add(AccountText($"Sin atribuir · {Percent(allocation.Unassigned)}", muted: true));
            if (allocation.Benchmarks > 0)
                panel.Children.Add(AccountText($"Benchmarks · {Percent(allocation.Benchmarks)}", muted: true));
            if (others.Length > 0)
            {
                var title = AccountText("Otros proyectos del período", bold: true);
                title.Margin = new Thickness(0, 14, 0, 7);
                panel.Children.Add(title);
                panel.Children.Add(ActivityAllocation.ProjectList(others, weekly, id => { close(); openProject(id); }));
            }
            return panel;
        });
        ring.EnableBreakdown(Detail, "Ver mediciones del proyecto y de la cuenta");
        if (projectUse is { } usageTotal && (!matches || !fits))
        {
            ring.Add("Cuota del proyecto", usageTotal, Ui.Theme("AccentPrimary"));
            var note = AccountText(!fits ? "La medición del proyecto supera la de la cuenta." :
                "El total del proyecto y las mediciones por chat no coinciden.", muted: true);
            note.TextWrapping = TextWrapping.Wrap;
            table.Children.Add(note);
        }
        if (fits && account - projectUse is { } rest)
        {
            // Even without reliable per-chat slices the two scope totals can still be comparable.
            if (!matches) ring.Add("Resto de la cuenta", rest, palette[^1]);
            rows.Add(new("Resto de la cuenta", Math.Max(0, rest), palette[^1]), "Ver el resto de la cuenta",
                "Otros proyectos, pruebas y consumo sin atribuir", Detail);
        }
        rows.Pager(state, chats.Length, redraw);
    }
}

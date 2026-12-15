using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static void RenderDistribution(StackPanel body, JsonElement window, bool weekly, bool showPool,
        bool hasWeekly, string? project, ActivityDirectoryEntry[] entries, WindowBenchmarkSummary benchmarks,
        ActivityDirectoryState state, Action redraw, Action<string> open, Action? openBenchmarks,
        JsonElement modelHistory, JsonElement accountUsage, Action? returnToCurrent, ActivityPeriodRibbon? ribbon)
    {
        var period = WindowSelection(window, weekly ? 10080 : 300);
        var allocation = ActivityAllocationData.From(window, weekly, project, null, benchmarkPp: benchmarks.AttributedDropPp);
        var budget = project is null
            ? CreateAccountBudget(allocation, window, benchmarks, period, accountUsage)
            : ProjectBudget(allocation, period.IsCurrent);
        var summary = ribbon is not null && budget is not null && (project is not null || allocation.Account.HasValue);
        ribbon?.SetSummary(summary ? budget : null, summary ? AccountTotals(entries) : null);
        if (!summary && budget is not null) body.Children.Add(budget);
        if (project is not null && allocation.Usage > allocation.Account)
            body.Children.Add(AccountText("La medición del proyecto supera la de la cuenta.", muted: true));

        if (entries.Length == 0)
        {
            state.Reset();
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 36, 0, 24) };
            empty.Children.Add(AccountText("Sin actividad en esta ventana", muted: true));
            if (returnToCurrent is not null)
            {
                var back = Command("Volver a la ventana en curso", returnToCurrent);
                back.Margin = new Thickness(0, 8, 0, 0);
                empty.Children.Add(back);
            }
            body.Children.Add(empty);
        }
        else
        {
            var scope = showPool && period.Pool is { } pool ? Ui.PoolLabel(pool) : null;
            if (period.CalendarWeek) scope = "Semana sin lectura oficial";
            var skills = SkillUsage.RankDirectory(entries);
            var used = entries.Sum(e => e.WithSkills);
            var total = entries.Sum(e => e.Prompts);
            var selected = state.ResolveSkill(skills);
            if (selected is not null)
                entries = entries.Where(e => e.Skills.Any(s => s.Name.Equals(selected, StringComparison.OrdinalIgnoreCase)))
                    .Select(e => ActivityDirectoryEntry.From(e.Source, project is not null, weekly, selected)).ToArray();
            void SelectSkill(string? name)
            {
                var parent = body.Parent as StackPanel;
                state.SetSkill(name == selected ? null : name);
                redraw();
                parent?.BringIntoView(new Rect(0, 0, 1, 1));
            }
            RenderDirectory(body, entries, project is not null, weekly, hasWeekly, state, redraw, open, scope, summary,
                selected, () => SelectSkill(null));
            var models = AccountModelUsage.Group(entries.SelectMany(e => e.Items), weekly);
            if (models.Length > 1 || models.Length == 1 && skills.Length > 0)
                AccountModels(body, models, state.Models, redraw, weekly: weekly,
                    history: model => ModelQuotaHistory.ForScope(modelHistory, period.Pool, project, weekly, model));
            var skillTable = new StackPanel();
            body.Children.Add(skillTable);
            ChatSkills(skillTable, skills, used, total, state.Skills, selected, SelectSkill, project is not null);
            var legend = QuotaLegend(entries.Any(e => e.Estimated > 0), entries.Any(e => e.PartialCost),
                entries.Any(e => e.Cost.HasValue), entries.Any(e => e.PartialTokens));
            if (legend.Length > 0)
            {
                var note = AccountText(legend, muted: true);
                note.TextWrapping = TextWrapping.Wrap;
                note.Margin = new Thickness(6, 12, 0, 0);
                body.Children.Add(note);
            }
        }
        if (project is null && benchmarks.Runs.Length > 0) RenderWindowBenchmarks(body, benchmarks, openBenchmarks);
    }

    internal static string QuotaLegend(bool estimated, bool partialPrice, bool priced, bool partialTokens = false)
    {
        var notes = new List<string>();
        if (estimated) notes.Add("≈ Cuota estimada");
        if (partialPrice || partialTokens)
            notes.Add(partialPrice && partialTokens ? "* Precio o tokens parciales" : partialPrice ? "* Precio parcial" : "* Tokens parciales");
        if (priced) notes.Add("API en USD a precios de referencia");
        return string.Join(" · ", notes);
    }

    private static TextBlock AccountText(string text, bool bold = false, bool muted = false) => new()
    {
        Text = text, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, FontSize = muted ? 12 : 13,
        Foreground = Ui.Theme(muted ? "TextMuted" : "TextPrimary"), VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Button AccountLink(FrameworkElement content, string name, Action action)
    {
        var button = Command("", action);
        button.Content = content;
        button.Padding = button.BorderThickness = new Thickness(0);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(button, name);
        return button;
    }

}

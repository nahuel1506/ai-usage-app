using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal enum DirectoryOrder { Recent, Quota, Api }

internal sealed class ActivityDirectoryState
{
    internal PaginatorState Entries { get; } = new(5);
    internal PaginatorState Models { get; } = new(8);
    internal PaginatorState Skills { get; } = new(8);
    internal string? SelectedSkill { get; private set; }
    internal DirectoryOrder Order { get; set; }

    internal void SetSkill(string? name)
    {
        SelectedSkill = name;
        Entries.Reset();
        Models.Reset();
    }

    internal string? ResolveSkill(SkillUsage[] skills)
    {
        if (SelectedSkill is not null)
        {
            var match = skills.FirstOrDefault(s => s.Name.Equals(SelectedSkill, StringComparison.OrdinalIgnoreCase));
            if (match is null) SetSkill(null);
            else SelectedSkill = match.Name;
        }
        return SelectedSkill;
    }

    internal void Reset()
    {
        SetSkill(null);
        Skills.Reset();
    }
}

internal static partial class HierarchyRenderer
{
    private static string CountLabel(int count, string singular) => $"{Number(count)} {singular}{(count == 1 ? "" : "s")}";

    internal static void AddPageButtons(StackPanel tools, string entity, PaginatorState pager, int total, Action redraw)
    {
        if (total <= pager.PageSize) return;
        var start = pager.FirstItemIndex;
        var end = Math.Min(start + pager.PageSize, total);
        var range = Meta($"{Number(start + 1)}–{Number(end)} de {Number(total)}");
        range.Margin = new Thickness(9, 0, 5, 0);
        range.FontSize = 12;
        tools.Children.Add(range);
        foreach (var step in new[] { -1, 1 })
        {
            var button = Command("", () => { pager.Page += step; redraw(); });
            button.Padding = new Thickness(7, 5, 7, 5);
            button.IsEnabled = step < 0 ? start > 0 : end < total;
            var hint = $"{(step < 0 ? "Anterior" : "Siguiente")} página de {entity}";
            button.ToolTip = hint;
            AutomationProperties.SetName(button, hint);
            var chevron = Ui.Icon("IconChevronRightGeo", Ui.Theme("AccentPrimary"), 13, new Thickness(), 1.8);
            if (step < 0) chevron.LayoutTransform = new RotateTransform(180);
            button.Content = chevron;
            tools.Children.Add(button);
        }
    }
}

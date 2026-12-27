using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal enum DirectoryOrder { Quota, LatestPrompt, Recent, Api }

internal sealed class ActivityDirectoryState
{
    internal PaginatorState Benchmarks { get; } = new(4);
    internal PaginatorState Entries { get; } = new(5);
    internal PaginatorState Models { get; } = new(8);
    internal PaginatorState Skills { get; } = new(8);
    internal string? SelectedSkill { get; private set; }
    internal (string Window, bool Daily, int Index)? ChatInterval { get; set; }
    internal DirectoryOrder Order { get; set; }
    internal bool Ascending { get; set; }
    internal (string Session, string Key)? BrowsedPrompt { get; set; }

    internal void SetSkill(string? name)
    {
        SelectedSkill = name;
        BrowsedPrompt = null;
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
        ChatInterval = null;
        SetSkill(null);
        Skills.Reset();
        Benchmarks.Reset();
    }
}

internal static partial class HierarchyRenderer
{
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
            var hint = $"{(step < 0 ? "Anterior" : "Siguiente")} página de {entity}";
            var chevron = Ui.Icon("IconChevronRightGeo", "AccentPrimary", 13, new Thickness(), 1.8);
            if (step < 0) chevron.LayoutTransform = new RotateTransform(180);
            var button = ActivityLink(chevron, hint, _ => { pager.Page += step; redraw(); }, muted: true);
            button.Padding = new Thickness(7, 5, 7, 5);
            button.IsEnabled = step < 0 ? start > 0 : end < total;
            tools.Children.Add(button);
        }
    }
}

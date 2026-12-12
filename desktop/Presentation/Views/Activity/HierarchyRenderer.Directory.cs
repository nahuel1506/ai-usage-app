using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal enum DirectoryOrder { Recent, Quota, Api }

internal sealed class ActivityDirectoryState
{
    internal PaginatorState Entries { get; } = new(5);
    internal PaginatorState Models { get; } = new(8);
    internal DirectoryOrder Order { get; set; }

    internal void Reset()
    {
        Entries.Reset();
        Models.Reset();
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

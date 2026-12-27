using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using QuotaLab.Core.Models;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Shared;

// Shared by the technical prompt tables and benchmark results.
internal static class Paginator
{
    internal static readonly int[] TableSizes = [15, 30, 50];
    internal static readonly int[] CompactTableSizes = [10, 25, 50];

    internal static void RenderBar(
        FrameworkElement barHost,
        Panel controlsHost,
        TextBlock? infoLabel,
        int totalItems,
        PaginatorState state,
        int[] pageSizes,
        Action onChanged,
        string? suffixHint = null)
    {
        controlsHost.Children.Clear();
        var size = Math.Max(1, state.PageSize);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalItems / (double)size));
        state.Page = Math.Clamp(state.Page, 0, totalPages - 1);

        var showSizePicker = pageSizes.Length > 1 && totalItems > pageSizes[0];
        var showPages = totalPages > 1;
        var showBar = showPages || showSizePicker || !string.IsNullOrEmpty(suffixHint);

        if (infoLabel is not null)
        {
            if (totalItems == 0)
            {
                infoLabel.Text = suffixHint ?? "";
            }
            else
            {
                var start = state.FirstItemIndex + 1;
                var end = Math.Min(totalItems, state.FirstItemIndex + size);
                var range = showPages || showSizePicker
                    ? $"Mostrando {Number(start)}–{Number(end)} de {Number(totalItems)}"
                    : $"{Number(totalItems)} {(totalItems == 1 ? "elemento" : "elementos")}";
                infoLabel.Text = string.IsNullOrEmpty(suffixHint) ? range : $"{range} · {suffixHint}";
            }
        }

        barHost.Visibility = showBar ? Visibility.Visible : Visibility.Collapsed;
        if (!showPages && !showSizePicker) return;

        if (showSizePicker)
        {
            var sizes = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, showPages ? 12 : 0, 0)
            };
            sizes.Children.Add(new TextBlock
            {
                Text = "Por página", Foreground = Ui.Theme("TextMuted"), FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
            });
            foreach (var sizeOption in pageSizes)
            {
                sizes.Children.Add(PageLink(Number(sizeOption), $"{Number(sizeOption)} por página", () =>
                {
                    state.PageSize = sizeOption;
                    state.Reset();
                    onChanged();
                }, current: sizeOption == state.PageSize));
            }
            controlsHost.Children.Add(sizes);
        }

        if (showPages)
            controlsHost.Children.Add(BuildCompact(state.Page, totalPages, page => { state.Page = page; onChanged(); }));
    }

    private static StackPanel BuildCompact(int page, int totalPages, Action<int> go)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(PageLink("‹", "Página anterior", () => go(page - 1), enabled: page > 0));
        foreach (var token in ComputePageTokens(page, totalPages))
        {
            if (token < 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "…", Foreground = Ui.Theme("TextMuted"), FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0)
                });
                continue;
            }
            var number = Number(token + 1);
            panel.Children.Add(PageLink(number, $"Página {number}", () => go(token), current: token == page));
        }
        panel.Children.Add(PageLink("›", "Página siguiente", () => go(page + 1), enabled: page + 1 < totalPages));
        return panel;
    }

    private static Button PageLink(string text, string name, Action activate, bool enabled = true, bool current = false)
    {
        var button = new Button
        {
            Style = Ui.FindStyle("MutedReadingLink"), Content = text, MinWidth = 27, MinHeight = 28,
            FontSize = text is "‹" or "›" ? 18 : 12, Padding = new Thickness(4, 0, 4, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = enabled && !current
        };
        AutomationProperties.SetName(button, current ? name + " · Actual" : name);
        if (current)
        {
            button.Opacity = 1;
            button.FontWeight = FontWeights.SemiBold;
            button.SetResourceReference(Control.ForegroundProperty, "AccentPrimary");
        }
        else if (enabled) button.Click += (_, _) => activate();
        return button;
    }

    /// <summary>
    /// Computes compact page index sequence with -1 representing ellipsis:
    /// Always shows page 0, last page, and a window around current page (never exceeds 7 numeric buttons).
    /// </summary>
    internal static int[] ComputePageTokens(int page, int totalPages)
    {
        if (totalPages <= 7)
            return Enumerable.Range(0, totalPages).ToArray();

        var tokens = new List<int> { 0 };
        var start = Math.Max(1, page - 1);
        var end = Math.Min(totalPages - 2, page + 1);

        if (page <= 2) { start = 1; end = 3; }
        else if (page >= totalPages - 3) { start = totalPages - 4; end = totalPages - 2; }

        if (start > 1) tokens.Add(-1);
        for (var p = start; p <= end; p++) tokens.Add(p);
        if (end < totalPages - 2) tokens.Add(-1);
        tokens.Add(totalPages - 1);
        return tokens.ToArray();
    }
}

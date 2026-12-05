using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AIUsage.Core.Models;
using static AIUsage.Core.Formatting.Formatters;

namespace AIUsage.Presentation.Shared;

/// <summary>
/// Unified, coherent pagination control shared across every tab (Resumen, Chats y análisis, Benchmarks):
/// - Smart numbered page buttons with ellipsis (never 50 buttons, direct jump to first/last/neighbors)
/// - Optional page-size selector pills (e.g. 15 | 30 | 50) when item count exceeds the smallest page size
/// - Auto-hides cleanly when everything fits on one page
/// </summary>
internal static class Paginator
{
    internal static readonly int[] TableSizes = [15, 30, 50];
    internal static readonly int[] LargeTableSizes = [20, 50, 100];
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

        var surface = Ui.Theme("BgSurface");
        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var border = Ui.Theme("BorderSubtle");
        var primary = Ui.Theme("TextPrimary");
        var muted = Ui.Theme("TextMuted");
        var accent = Ui.Theme("AccentPrimary");

        if (showSizePicker)
        {
            var sizeWrap = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, showPages ? 12 : 0, 0),
            };
            sizeWrap.Children.Add(new TextBlock
            {
                Text = "Por página:",
                Foreground = muted,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            });
            var group = new Border
            {
                Background = surfaceAlt,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(2),
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var opt in pageSizes)
            {
                var active = state.PageSize == opt;
                var captured = opt;
                var pill = new Border
                {
                    Background = active ? accent : Brushes.Transparent,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 2.5, 7, 2.5),
                    Cursor = active ? Cursors.Arrow : Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = opt.ToString(Locale),
                        Foreground = active ? Brushes.White : muted,
                        FontSize = 11,
                        FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    },
                };
                if (!active)
                {
                    pill.MouseLeftButtonUp += (_, _) =>
                    {
                        state.PageSize = captured;
                        state.Page = 0;
                        onChanged();
                    };
                }
                row.Children.Add(pill);
            }
            group.Child = row;
            sizeWrap.Children.Add(group);
            controlsHost.Children.Add(sizeWrap);
        }

        if (showPages)
            controlsHost.Children.Add(BuildNav(state.Page, totalPages, p => { state.Page = p; onChanged(); }, surfaceAlt, surface, border, primary, muted, accent));
    }

    internal static StackPanel BuildCompact(int page, int totalPages, Action<int> onGoToPage)
    {
        var surface = Ui.Theme("BgSurface");
        var surfaceAlt = Ui.Theme("BgSurfaceAlt");
        var border = Ui.Theme("BorderSubtle");
        var primary = Ui.Theme("TextPrimary");
        var muted = Ui.Theme("TextMuted");
        var accent = Ui.Theme("AccentPrimary");
        return BuildNav(page, totalPages, onGoToPage, surfaceAlt, surface, border, primary, muted, accent);
    }

    private static StackPanel BuildNav(
        int page,
        int totalPages,
        Action<int> onGoToPage,
        Brush bg,
        Brush surface,
        Brush border,
        Brush primary,
        Brush muted,
        Brush accent)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        panel.Children.Add(MakeBtn("‹", page > 0, false, bg, border, primary, accent, () => onGoToPage(page - 1), "Página anterior"));

        foreach (var token in ComputePageTokens(page, totalPages))
        {
            if (token == -1)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "…",
                    Foreground = muted,
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 4, 0),
                });
            }
            else
            {
                var target = token;
                var isCurrent = target == page;
                panel.Children.Add(MakeBtn(
                    (target + 1).ToString(Locale),
                    !isCurrent,
                    isCurrent,
                    isCurrent ? accent : surface,
                    isCurrent ? accent : border,
                    isCurrent ? Brushes.White : primary,
                    accent,
                    () => onGoToPage(target)));
            }
        }

        panel.Children.Add(MakeBtn("›", page + 1 < totalPages, false, bg, border, primary, accent, () => onGoToPage(page + 1), "Página siguiente"));
        return panel;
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

    private static Border MakeBtn(
        string text,
        bool enabled,
        bool isCurrent,
        Brush bg,
        Brush border,
        Brush fg,
        Brush accent,
        Action onClick,
        string? tooltip = null)
    {
        var b = new Border
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            MinWidth = 27,
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(2, 0, 2, 0),
            Opacity = enabled || isCurrent ? 1.0 : 0.38,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
            ToolTip = tooltip,
            Child = new TextBlock
            {
                Text = text,
                Foreground = fg,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        };
        if (enabled)
        {
            b.MouseEnter += (_, _) => b.BorderBrush = accent;
            b.MouseLeave += (_, _) => b.BorderBrush = border;
            b.MouseLeftButtonUp += (_, _) => onClick();
        }
        return b;
    }
}

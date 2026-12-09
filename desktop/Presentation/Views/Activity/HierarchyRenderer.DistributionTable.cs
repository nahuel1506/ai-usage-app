using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    // Rank determines the color even when the visible page is sorted by time.
    // Reserve the last two colors for the other pages and the account remainder.
    private static Dictionary<T, Brush> PageColors<T>(T[] ranked, T[] visible) where T : notnull
    {
        var colors = new Dictionary<T, Brush>();
        var palette = ActivityAllocation.Colors;
        var count = palette.Length - 2;
        for (var rank = 0; rank < ranked.Length; rank++)
        {
            var row = ranked[rank];
            if (!visible.Contains(row)) continue;
            var tone = rank % count;
            if (colors.Count < count)
                while (colors.ContainsValue(palette[tone])) tone = (tone + 1) % count;
            colors[row] = palette[tone];
        }
        return colors;
    }

    private sealed record DistributionRow(string Label, double? Usage, Brush Color,
        ActivityReading? Reading = null, string? First = null, string? Second = null, string? Preview = null);

    private sealed class DistributionTable
    {
        private readonly List<Grid> lines = [];
        private readonly StackPanel table;
        private readonly ActivityAccountRing? ring;
        private readonly bool chats;
        private int layout = -1;

        internal DistributionTable(StackPanel table, ActivityAccountRing? ring, bool chats, int count,
            ActivityDirectoryState state, Action redraw)
        {
            this.table = table;
            this.ring = ring;
            this.chats = chats;
            var header = Line(30);
            var orderHint = state.RecentFirst ? "Ordenar por mayor uso" : "Ordenar por actividad más reciente";
            FrameworkElement Sort(FrameworkElement content)
            {
                if (count <= 1) return content;
                var link = AccountLink(content, orderHint, () =>
                {
                    state.RecentFirst = !state.RecentFirst;
                    state.Entries.Reset();
                    redraw();
                });
                link.HorizontalAlignment = HorizontalAlignment.Left;
                link.ToolTip = orderHint;
                return link;
            }

            if (chats)
            {
                SetCell(header, AccountText("Chat", muted: true), 0);
                SetCell(header, Sort(AccountCaption(state.RecentFirst ? "Último ↓" : "Último", "IconClockGeo")), 1, true);
                var measured = AccountCaption("Medidos", "IconCheckGeo");
                measured.ToolTip = "Prompts con medición completa del período";
                SetCell(header, measured, 2, true);
            }
            else
            {
                SetCell(header, Sort(AccountText(state.RecentFirst ? "Proyecto · Recientes" : "Proyecto", muted: true)), 0);
                SetCell(header, AccountText("Chats", muted: true), 1, true);
                SetCell(header, AccountText("Prompts", muted: true), 2, true);
            }
            SetCell(header, AccountText("Cuota", muted: true), 3, true);
            table.Children.Add(header);
            table.SizeChanged += (_, e) => { if (e.WidthChanged) Fit(e.NewSize.Width); };
        }

        private Grid Line(int height)
        {
            var row = new Grid { MinHeight = height };
            for (var i = 0; i < 4; i++) row.ColumnDefinitions.Add(new ColumnDefinition());
            lines.Add(row);
            return row;
        }

        private void Fit(double width)
        {
            var next = width < 288 ? 0 : width < 330 ? 1 : width < 404 ? 2 : 3;
            if (layout == next) return;
            layout = next;
            foreach (var row in lines)
            {
                row.ColumnDefinitions[1].Width = new GridLength(layout < 3 ? 0 : chats ? 81 : 60);
                row.ColumnDefinitions[2].Width = new GridLength(layout < 1 ? 0 : chats ? 85 : 64);
                row.ColumnDefinitions[3].Width = new GridLength(layout < 2 ? 81 : 95);
                foreach (UIElement cell in row.Children)
                {
                    var col = Grid.GetColumn(cell);
                    if (col is 1 or 2)
                        cell.Visibility = row.ColumnDefinitions[col].Width.Value == 0 ? Visibility.Collapsed : Visibility.Visible;
                }
            }
        }

        internal void Add(DistributionRow entry, string name, string hint, Action? action)
        {
            var aggregate = entry.Reading is null;
            var row = Line(entry.Preview is null ? 35 : 51);
            var identity = new DockPanel { Margin = new Thickness(0, 0, 4, 0) };
            identity.Children.Add(new Border
            {
                Width = 9, Height = 9, Background = entry.Color, CornerRadius = new(2),
                VerticalAlignment = entry.Preview is null ? VerticalAlignment.Center : VerticalAlignment.Top,
                Margin = new Thickness(0, entry.Preview is null ? 0 : 5, 8, 0)
            });
            var title = AccountText(entry.Label, muted: aggregate);
            if (entry.Preview is { } preview)
            {
                var words = new StackPanel();
                words.Children.Add(title);
                var detail = AccountText(preview, muted: true);
                detail.Margin = new Thickness(0, 2, 0, 0);
                words.Children.Add(detail);
                identity.Children.Add(words);
            }
            else identity.Children.Add(aggregate ? WithInfo(title) : title);
            SetCell(row, identity, 0);
            if (entry.First is not null) SetCell(row, AccountText(entry.First, muted: chats), 1, true);
            if (entry.Second is not null) SetCell(row, AccountText(entry.Second), 2, true);

            var quota = entry.Usage.HasValue ? Percent(entry.Usage) : entry.Reading == ActivityReading.Shared ? "Compartida" : "Sin lectura";
            var amount = AccountText(quota, bold: entry.Usage.HasValue && !aggregate, muted: aggregate || !entry.Usage.HasValue);
            if (entry.Reading == ActivityReading.Partial)
            {
                var partial = new StackPanel { Orientation = Orientation.Horizontal };
                partial.Children.Add(Ui.Icon("IconTargetGeo", Ui.Theme("MeasurementPartialFg"), 13, new Thickness(0, 0, 5, 0)));
                partial.Children.Add(amount);
                SetCell(row, partial, 3, true);
                hint += "\nMedición parcial. Solo se incluye el consumo que se pudo atribuir.";
            }
            else SetCell(row, amount, 3, true);
            var link = AccountLink(row, name, () => action?.Invoke());
            link.IsEnabled = action is not null;
            link.ToolTip = hint;
            AutomationProperties.SetHelpText(link, hint);
            table.Children.Add(WindowLine(link));
            if (entry.Usage is > 0) ring?.Add(entry.Label, entry.Usage.Value, entry.Color, link.IsEnabled ? link : null);
        }

        internal void Pager(ActivityDirectoryState state, int total, Action redraw)
        {
            if (total <= state.Entries.PageSize) return;
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            AddPageButtons(bar, chats ? "chats" : "proyectos", state.Entries, total, redraw);
            table.Children.Add(bar);
        }
    }
}

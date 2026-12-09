using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class ActivityAllocation
{
    internal static void ShowPopup(FrameworkElement anchor, string title, Func<Action, FrameworkElement> content)
    {
        var popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true
        };
        void Close() => popup.IsOpen = false;
        void Unloaded(object sender, RoutedEventArgs args) => Close();
        var panel = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var close = Link(Ui.Icon("IconWinCloseGeo", Ui.Theme("TextMuted"), 15, new Thickness(0)), "Cerrar", Close);
        close.Width = close.Height = 26;
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(Label(title, 16, "TextPrimary", true));
        panel.Children.Add(header);
        var body = content(Close);
        panel.Children.Add(body);
        var card = new Border
        {
            Width = Math.Min(455, SystemParameters.WorkArea.Width - 40), Padding = new Thickness(18, 12, 18, 14),
            Margin = new Thickness(12), Background = Ui.Theme("BgSurface"), BorderBrush = Ui.Theme("BorderSubtle"),
            BorderThickness = new(1), CornerRadius = new(10), Effect = Ui.PopupShadow(),
            Child = new ScrollViewer { Content = panel, MaxHeight = SystemParameters.WorkArea.Height - 64,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        card.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        popup.Child = card;
        anchor.Unloaded += Unloaded;
        popup.Closed += (_, _) => anchor.Unloaded -= Unloaded;
        popup.Opened += (_, _) => { if (!body.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) close.Focus(); };
        popup.IsOpen = true;
    }

    internal static StackPanel ProjectList(ActivityProjectShare[] projects, bool weekly, Action<string> openProject)
    {
        var colors = ProjectColors(projects.Select(p => p.Reference));
        var pager = new PaginatorState(5);
        var panel = new StackPanel();
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var unit = Label(weekly ? "Semanal" : "5 h");
        unit.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(unit, Dock.Right);
        searchRow.Children.Add(unit);
        searchRow.Children.Add(Ui.Icon("IconSearchGeo", Ui.Theme("TextMuted"), 15));
        var input = new Grid();
        var search = new TextBox { MinHeight = 32, FontSize = 13 };
        AutomationProperties.SetName(search, "Buscar proyecto");
        var hint = Label("Buscar proyecto", 13);
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(10, 0, 0, 0);
        input.Children.Add(search);
        input.Children.Add(hint);
        searchRow.Children.Add(input);
        panel.Children.Add(searchRow);
        var rows = new StackPanel();
        panel.Children.Add(rows);

        var footer = new DockPanel { Margin = new(0, 8, 0, 0) };
        var info = Label("");
        var range = Label("");
        var previous = Link(Label("‹", 20), "Página anterior");
        var next = Link(Label("›", 20), "Página siguiente");
        previous.Click += (_, _) => { pager.Page--; Refresh(); };
        next.Click += (_, _) => { pager.Page++; Refresh(); };
        previous.HorizontalContentAlignment = next.HorizontalContentAlignment = HorizontalAlignment.Center;
        range.Margin = new Thickness(0, 0, 6, 0);
        previous.Width = next.Width = 28;
        foreach (var item in new FrameworkElement[] { next, previous, range })
        {
            DockPanel.SetDock(item, Dock.Right);
            footer.Children.Add(item);
        }
        footer.Children.Add(info);
        panel.Children.Add(footer);

        void Refresh()
        {
            hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var term = search.Text.Trim();
            var matches = term.Length == 0 ? projects : projects.Where(p =>
                Locale.CompareInfo.IndexOf(p.Name, term, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0).ToArray();
            var (page, count) = pager.Slice(matches);
            rows.Children.Clear();
            foreach (var project in page)
            {
                var item = new DockPanel();
                var arrow = Ui.Icon("IconChevronRightGeo", Ui.Theme("TextMuted"), 13, new Thickness(10, 0, 0, 0));
                var usage = Label(project.Usage.HasValue ? Percent(project.Usage) : "Sin medición", 12, "TextPrimary", true);
                DockPanel.SetDock(arrow, Dock.Right);
                DockPanel.SetDock(usage, Dock.Right);
                item.Children.Add(arrow);
                item.Children.Add(usage);
                item.Children.Add(Ui.Icon("IconFolderGeo", colors(project.Reference), 17, new Thickness(0, 0, 9, 0)));
                var name = new StackPanel { Margin = new(0, 0, 8, 0) };
                name.Children.Add(Label(project.Name, 13, "TextPrimary", true));
                name.Children.Add(Label(project.Prompts == 1 ? "1 prompt" : $"{Number(project.Prompts)} prompts", 11.5));
                item.Children.Add(name);
                var button = Link(item, $"{project.Name} · {usage.Text}", () => openProject(project.Reference));
                button.Padding = new Thickness(5, 7, 5, 7);
                rows.Children.Add(button);
            }
            if (matches.Length == 0)
                rows.Children.Add(Label(projects.Length == 0 ? "Sin proyectos en este período" : "Sin coincidencias"));
            previous.IsEnabled = pager.Page > 0;
            next.IsEnabled = pager.Page + 1 < count;
            range.Text = page.Length == 0 ? "" : $"{pager.FirstItemIndex + 1}–{pager.FirstItemIndex + page.Length} de {matches.Length}";
            info.Text = term.Length > 0 ? (matches.Length == 1 ? "1 resultado" : $"{matches.Length} resultados")
                : projects.Any(p => p.Usage.HasValue) ? $"Uso medido · {Percent(projects.Sum(p => p.Usage))}" : "Sin medición";
        }
        search.TextChanged += (_, _) => { pager.Reset(); Refresh(); };
        Refresh();
        return panel;
    }
}

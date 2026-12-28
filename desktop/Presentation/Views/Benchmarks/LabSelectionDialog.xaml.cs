using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class LabSelectionDialog : UserControl
{
    private readonly ActivityDialogLayer layer;
    private Action<string>? filter;

    private LabSelectionDialog(Button anchor, string title, string description, string search)
    {
        InitializeComponent();
        layer = ActivityDialogLayer.For(anchor);
        Title.Text = title;
        Description.Text = description;
        Placeholder.Text = search;
        AutomationProperties.SetName(SearchBox, search);
    }

    private void Close(object sender, RoutedEventArgs e) => layer.Close();

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        var query = SearchBox.Text.Trim();
        Placeholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        filter?.Invoke(query);
    }

    private void FitActions(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var compact = e.NewSize.Width < 365;
        Grid.SetRow(Actions, compact ? 1 : 0);
        Grid.SetColumn(Actions, compact ? 0 : 1);
        Grid.SetColumnSpan(Status, compact ? 2 : 1);
        Status.Margin = compact ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 7, 0);
    }

    private void Clear(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    internal static void PickModels(Button anchor, LabModelChoice[] catalog, IReadOnlyList<LabModelCard> cards,
        LabModelCard? current, IReadOnlyDictionary<ProviderKind, QuotaSample?> samples,
        int remaining, string limitHint, Action<LabModelChoice[]> apply)
    {
        var adding = current == null;
        var dialog = new LabSelectionDialog(anchor, adding ? "Agregar modelos" : "Cambiar modelo",
            adding ? "Cada modelo se agrega una sola vez. Empieza en Alto si está disponible."
                   : "Se conservan las skills y los niveles compatibles.", "Buscar modelo o proveedor");
        var checks = new List<(LabModelChoice Model, CheckBox Check)>();
        var groups = new List<(Border Group, List<(string Text, FrameworkElement Item)> Items)>();
        dialog.Footer.Visibility = adding ? Visibility.Visible : Visibility.Collapsed;
        dialog.Search.Visibility = catalog.Length > 8 ? Visibility.Visible : Visibility.Collapsed;

        LabModelChoice[] Picked() => checks.Where(pair => pair.Check.IsChecked == true).Select(pair => pair.Model).ToArray();
        void Update()
        {
            var count = Picked().Length;
            foreach (var (_, check) in checks)
                check.IsEnabled = count < remaining || check.IsChecked == true;
            dialog.ApplyButton.IsEnabled = count > 0 && count <= remaining;
            dialog.ApplyButton.Content = count switch { 0 => "Agregar", 1 => "Agregar 1 modelo", _ => $"Agregar {count} modelos" };
            dialog.Status.Text = count == remaining ? limitHint
                : "Podés marcar más niveles en cada modelo.";
        }

        void Choose(LabModelChoice[] selected)
        {
            if (dialog.layer.CurrentContent != dialog) return;
            dialog.layer.Close();
            apply(selected);
        }

        foreach (var provider in catalog.GroupBy(m => m.Kind!.Value)
            .OrderBy(g => g.Key switch { ProviderKind.Codex => 0, ProviderKind.ClaudeCode => 1, _ => 2 }))
        {
            var pools = provider.GroupBy(m => m.Pool).ToArray();
            foreach (var pool in pools)
            {
                var label = provider.Key.DisplayName() + (pools.Length > 1 ? $" · {Ui.PoolLabel(pool.Key)}" : "");
                var meters = LabQuotaMeter.Read(samples.GetValueOrDefault(provider.Key), pool.Key);
                var panel = new StackPanel();
                panel.Children.Add(ProviderHeading(provider.Key, label, meters));
                var group = new Border { Child = panel, Padding = new Thickness(0, 11, 0, 8),
                    BorderThickness = new Thickness(0, groups.Count == 0 ? 0 : 1, 0, 0) };
                group.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
                dialog.ModelList.Children.Add(group);
                var rows = new List<(string, FrameworkElement)>();
                groups.Add((group, rows));
                foreach (var model in pool)
                {
                    bool selected = current?.Model == model;
                    bool used = !selected && cards.Any(c => c.Model == model);
                    bool compatible = current == null || current.Compatible(model);
                    var status = used ? "Ya agregado" : !compatible ? "Skills distintas por nivel"
                        : model.Default.PriceOnly ? "Acceso sin confirmar" : "";
                    var name = new TextBlock { Text = model.Label, TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center, FontSize = 13.5 };
                    var row = new DockPanel { MinHeight = 31, Margin = new Thickness(26, 0, 0, 0) };
                    if (status.Length > 0)
                    {
                        var note = new TextBlock { Text = status, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                            MaxWidth = 132, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(7, 0, 0, 0) };
                        note.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                        DockPanel.SetDock(note, Dock.Right);
                        row.Children.Add(note);
                    }
                    FrameworkElement item = row;
                    if (adding)
                    {
                        var check = new CheckBox { IsChecked = used, IsEnabled = !used, Content = name,
                            VerticalAlignment = VerticalAlignment.Center };
                        AutomationProperties.SetName(check, model.Label);
                        if (!used)
                        {
                            checks.Add((model, check));
                            check.Click += (_, _) => Update();
                        }
                        row.Children.Add(check);
                    }
                    else
                    {
                        if (selected)
                        {
                            var mark = Ui.Icon("IconCheckGeo", "AccentPrimary", 15, new Thickness(6, 0, 8, 0));
                            DockPanel.SetDock(mark, Dock.Right);
                            row.Children.Add(mark);
                        }
                        row.Children.Add(name);
                        var button = new Button { Style = Ui.FindStyle("ReadingLink"), Content = row, IsEnabled = !used && compatible };
                        if (selected) button.SetResourceReference(BackgroundProperty, "BgSelected");
                        AutomationProperties.SetName(button, model.Label);
                        button.Click += (_, _) => { if (button.IsEnabled) Choose([model]); };
                        item = button;
                    }
                    panel.Children.Add(item);
                    rows.Add(($"{model.Label} {label}", item));
                }
            }
        }
        dialog.filter = query =>
        {
            foreach (var (group, items) in groups)
            {
                foreach (var (text, item) in items)
                    item.Visibility = text.Contains(query, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                group.Visibility = items.Any(i => i.Item.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
            }
            dialog.Empty.Visibility = groups.Any(g => g.Group.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
            dialog.ModelScroll.ScrollToTop();
        };
        dialog.ApplyButton.Click += (_, _) => { if (dialog.ApplyButton.IsEnabled) Choose(Picked()); };
        Update();
        dialog.layer.Open(anchor, dialog.Title.Text, 646, dialog);
    }

    private static DockPanel ProviderHeading(ProviderKind kind, string label, LabQuotaMeter[] meters)
    {
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        var image = new Image { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
        Ui.SetBrandMarkKey(image, Ui.ProviderMarkKey(kind));
        heading.Children.Add(image);
        heading.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 180 });
        var balance = meters.Length == 0 ? "Sin lectura de cuota"
            : string.Join(" · ", meters.Select(m => m.Percent + (m.Label == "5 h" ? " en 5 h" : " semanal"))) + " disponible";
        heading.Children.Add(new TextBlock { Text = balance, Style = Ui.FindStyle("Meta"),
            TextAlignment = TextAlignment.Right, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return heading;
    }
}

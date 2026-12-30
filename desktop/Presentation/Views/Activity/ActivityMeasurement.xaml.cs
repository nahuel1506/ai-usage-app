using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record MeasurementItem(string Name, string Amount, string Caption, QuotaBreakdown Parts,
    Brush? Color = null, string? AccessibleName = null);

// The dial and strip can sit on either side of a table or chart. Their selection
// is local to the displayed window and independent of paging and navigation.
public partial class ActivityMeasurement : UserControl
{
    internal ActivityRing Ring { get; } = new();
    internal TextBlock Amount { get; } = new() { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock caption = new() { FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center };
    private MeasurementItem? total;
    private IReadOnlyList<MeasurementItem> parts = [];
    private Brush[] palette = [];
    private int? pinned;
    internal int? Active { get; private set; }
    internal event Action<int?>? Changed;

    public ActivityMeasurement()
    {
        InitializeComponent();
        Ring.Hovered += Preview;
        Reset.Click += (_, _) => Pin(null);
        Legend.SizeChanged += (_, e) => { if (e.WidthChanged) AlignKeys(); };
        var guide = new ToolTip { Placement = PlacementMode.Top, MaxWidth = 405 };
        Help.ToolTip = guide;
        Help.ToolTipOpening += (_, _) => guide.Content = Guide();
        Help.Click += (_, _) =>
        {
            var detail = new ActivityDetail();
            detail.Add(Guide());
            detail.Show(Help, "Tipos de medición", 390);
        };
    }

    internal Grid Dial(Button? details = null)
    {
        const double diameter = 168;
        var dial = new Grid { Width = diameter, Height = diameter };
        dial.Children.Add(Ring);
        var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Amount.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        center.Children.Add(new Viewbox { MaxWidth = diameter * .70, StretchDirection = StretchDirection.DownOnly, Child = Amount });
        center.Children.Add(caption);
        if (details != null) details.Content = center;
        dial.Children.Add((UIElement?)details ?? center);
        return dial;
    }

    internal void Set(MeasurementItem? overview, IReadOnlyList<MeasurementItem> items, double? accountUsed = null)
    {
        pinned = null;
        Reset.Visibility = Visibility.Collapsed;
        total = overview;
        parts = items;
        if (overview != null && (keys.Length == 0 || keys[0].Brush != Ui.Theme("TextPrimary"))) BuildLegend();
        palette = items.Any(item => item.Color is null)
            ? Enumerable.Range(0, Math.Min(6, items.Count)).Select(ActivityRing.ColorFor).ToArray() : [];
        var slices = items.Select((item, i) => new ActivityRingSlice(item.Parts.Total, ColorAt(i),
            $"{item.AccessibleName ?? item.Name} · {item.Amount}", () => Pin(i))).ToArray();
        if (slices.Length == 0 && overview is { Parts.Total: > 0 })
            slices = [new(overview.Parts.Total, Ui.Theme("TextMuted"), overview.Name)];
        Ring.SetSegments(slices, accountUsed, showToolTips: false);
        Visibility = overview is null ? Visibility.Collapsed : Visibility.Visible;
        Display(null);
    }

    private Brush ColorAt(int i) => parts[i].Color ?? palette[i % palette.Length];

    internal Brush? Marker(int? index) => index is { } i && parts[i].Parts.Total > 0 ? ColorAt(i) : null;
    internal double PartialPp => total?.Parts.Partial ?? 0;

    internal void Preview(int? index)
    {
        var next = pinned ?? (index >= 0 && index < parts.Count ? index : null);
        Ring.HighlightedIndex = next;
        if (Active != next) Display(next);
    }

    private void Pin(int? index)
    {
        pinned = index == pinned ? null : index;
        Reset.Visibility = pinned.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Preview(null);
    }

    internal void HandleEscape(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !pinned.HasValue) return;
        Pin(null);
        e.Handled = true;
    }

    private void Display(int? index)
    {
        Active = index;
        var item = index is { } i ? parts[i] : total;
        if (item != null)
        {
            Scope.Text = item.Name;
            Amount.Text = item.Amount;
            Amount.FontSize = item.Amount.Contains('%') ? 23 : 15;
            caption.Text = item.Caption;
            ShowParts(item.Parts);
        }
        Changed?.Invoke(index);
    }

    private sealed record KeyItem(string Label, string Description, Brush Brush, Func<QuotaBreakdown, double> Value)
    {
        internal readonly ColumnDefinition Column = new();
        internal readonly StackPanel Key = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        internal readonly TextBlock Number = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) };
        internal Border Swatch() => new() { Background = Brush, Width = 17, Height = 9, CornerRadius = new(2), Margin = new Thickness(0, 0, 7, 0) };
    }

    private KeyItem[] keys = [];

    private static Brush Pattern(Brush ink, bool dots)
    {
        var tile = new DrawingGroup();
        using (var dc = tile.Open())
        {
            dc.DrawRectangle(Ui.Theme("TrackBg"), null, new Rect(0, 0, 6, 6));
            if (dots) dc.DrawEllipse(ink, null, new Point(3, 3), 1.2, 1.2);
            else
            {
                var pen = new Pen(ink, 1.6);
                for (var x = -6; x <= 6; x += 6)
                    dc.DrawLine(pen, new Point(x, 6), new Point(x + 6, 0));
            }
        }
        return new DrawingBrush(tile)
        {
            Viewbox = new Rect(0, 0, 6, 6), ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 6, 6), ViewportUnits = BrushMappingMode.Absolute, TileMode = TileMode.Tile
        };
    }

    private void BuildLegend()
    {
        Bar.ColumnDefinitions.Clear();
        Bar.Children.Clear();
        Legend.Children.Clear();
        var muted = Ui.Theme("TextMuted");
        var light = muted.Clone();
        light.Opacity = .56;
        keys =
        [
            new("Completa", "Se midió el consumo desde el inicio hasta el final del prompt.", Ui.Theme("TextPrimary"), p => p.Complete),
            new("Parcial", "Las lecturas cubren solo una parte del prompt. El consumo real puede ser mayor.", light, p => p.Partial),
            new("Estimada", "La lectura es compartida. Se calculó qué parte del consumo corresponde a cada prompt.", Pattern(muted, false), p => p.Estimated),
            new("Sin asignar", "Hay consumo registrado que todavía no se pudo asociar a un proyecto o chat.", Pattern(muted, true), p => p.Unassigned),
            new("Benchmarks", "Consumo atribuido a pruebas de modelos.", muted, p => p.Benchmarks)
        ];
        foreach (var key in keys)
        {
            Bar.ColumnDefinitions.Add(key.Column);
            var segment = new Border { Background = key.Brush, CornerRadius = new(2), ToolTip = key.Description };
            Grid.SetColumn(segment, Bar.Children.Count);
            Bar.Children.Add(segment);
            key.Key.ToolTip = key.Description;
            key.Key.Children.Add(key.Swatch());
            key.Key.Children.Add(new TextBlock { Text = key.Label, FontSize = 13, Foreground = muted, VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(key.Number, key.Label);
            key.Key.Children.Add(key.Number);
            Legend.Children.Add(key.Key);
        }
    }

    private StackPanel Guide()
    {
        var panel = new StackPanel { MaxWidth = 345 };
        foreach (var key in keys.Where(k => k.Key.Visibility == Visibility.Visible))
        {
            if (panel.Children.Count > 0) panel.Children.Add(new Border
            {
                Height = 1, Background = Ui.Theme("BorderSubtle"), Margin = new Thickness(0, 3, 0, 3)
            });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 2) };
            row.Children.Add(key.Swatch());
            row.Children.Add(new TextBlock { Text = key.Label, FontSize = 13, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(row);
            panel.Children.Add(new TextBlock { Text = key.Description, TextWrapping = TextWrapping.Wrap, FontSize = 12.5,
                Foreground = Ui.Theme("TextMuted"), Margin = new Thickness(24, 0, 0, 6) });
        }
        return panel;
    }

    private void ShowParts(QuotaBreakdown values)
    {
        var hasValue = false;
        for (var i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            var value = key.Value(values);
            key.Column.Width = new GridLength(value, GridUnitType.Star);
            ((Border)Bar.Children[i]).Margin = new Thickness(value > 0 && hasValue ? 1 : 0, 0, 0, 0);
            hasValue |= value > 0;
            key.Number.Text = value <= 0 ? "—" : value < .005 ? "< 0,01 %" : Percent(value);
            key.Key.Visibility = i < 3 || value > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        Bar.Background = hasValue ? null : Ui.Theme("TrackBg");
        AlignKeys();
    }

    private void AlignKeys()
    {
        if (keys.Length == 0) return;
        var visible = keys.Where(k => k.Key.Visibility == Visibility.Visible).ToArray();
        Legend.Columns = Math.Clamp((int)Legend.ActualWidth / 136, 1, visible.Length);
        for (int i = 0; i < visible.Length; i++)
            visible[i].Key.HorizontalAlignment = i % Legend.Columns == 0 ? HorizontalAlignment.Left
                : (i + 1) % Legend.Columns == 0 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
    }
}

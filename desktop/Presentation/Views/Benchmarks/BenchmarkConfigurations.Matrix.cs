using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkConfigurations
{
    private sealed record ModelLine(Border Highlight, ModelMetadata Name, CheckBox[] Levels);
    private readonly List<ModelLine> models = [];
    private readonly List<Grid> rows = [];
    private bool? compactLayout;
    private readonly Dictionary<(ProviderKind Provider, string Pool), WrapPanel> balances = [];
    private readonly Dictionary<ProviderKind, QuotaSample?> samples = [];

    internal void SetQuota(QuotaSample? sample, ProviderKind provider)
    {
        if (sample?.Provider != provider) sample = null;
        if (samples.GetValueOrDefault(provider) == sample) return;
        samples[provider] = sample;
        foreach (var (key, panel) in balances)
            if (key.Provider == provider) ShowBalance(panel, sample, key.Pool);
    }

    private void BuildModels()
    {
        Agents.Children.Clear();
        models.Clear();
        balances.Clear();
        rows.Clear();
        compactLayout = null;
        if (available.Length == 0) return;

        var efforts = available.Select(o => NormalizeEffortKey(o.EffortRaw)).Distinct().OrderBy(EffortRank).ToArray();
        var headings = new UniformGrid { Rows = 1, Columns = efforts.Length };
        foreach (var effort in efforts)
        {
            var label = Label(effort == "unspecified" ? "Auto" : EffortLabel(effort));
            label.TextAlignment = TextAlignment.Center;
            headings.Children.Add(label);
        }
        var title = Label("Modelo");
        title.Margin = new Thickness(8, 0, 0, 0);
        var heading = Columns(title, headings);
        heading.Margin = new Thickness(0, 12, 0, 4);
        Agents.Children.Add(heading);

        var options = available.DistinctBy(o => o.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var provider in options.GroupBy(o => o.Provider))
        {
            var pools = provider.GroupBy(o => o.QuotaPool).ToArray();
            foreach (var pool in pools)
            {
                AddProvider(provider.Key, pool.Key, pools.Length > 1);
                foreach (var model in pool.GroupBy(o => o.Model, StringComparer.OrdinalIgnoreCase))
                    AddModel(model, efforts);
            }
        }
        AlignColumns(Agents.ActualWidth);
    }

    private void AddProvider(ProviderKind provider, string pool, bool distinguishPools)
    {
        var heading = new DockPanel();
        var text = provider.DisplayName() + (distinguishPools ? $" · {Ui.PoolLabel(pool)}" : "");
        var title = Label(text, muted: false);
        title.Margin = new Thickness(0, 0, 10, 0);
        heading.Children.Add(title);
        var panel = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        balances[(provider, pool)] = panel;
        ShowBalance(panel, samples.GetValueOrDefault(provider), pool);
        heading.Children.Add(panel);
        var rule = new Border { Child = heading, Margin = new Thickness(0, 16, 0, 0),
            BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 7) };
        rule.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        Agents.Children.Add(rule);
    }

    private static void ShowBalance(WrapPanel panel, QuotaSample? sample, string pool)
    {
        panel.Children.Clear();
        // Only Antigravity has separate balances per model family. Avoid falling back to Gemini.
        string? key = sample?.Provider == ProviderKind.Antigravity ? pool : null;
        var five = sample?.Left(300, key);
        var week = sample?.Left(10080, key);
        panel.Children.Add(Label(five.HasValue || week.HasValue ? "Disponible" : "Sin lectura"));
        if (five.HasValue) Add("IconTimerGeo", $"{Percent(five)} en 5 h");
        if (week.HasValue) Add("IconCalendarGeo", $"{Percent(week)} semanal");

        void Add(string icon, string text)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal };
            item.Children.Add(Ui.Icon(icon, "TextMuted", 13, new Thickness(10, 0, 4, 0)));
            item.Children.Add(Label(text));
            panel.Children.Add(item);
        }
    }

    private void AddModel(IGrouping<string, VersusOption> model, string[] efforts)
    {
        var name = new ModelMetadata { Model = model.Key, IsEmphasized = true, Margin = new Thickness(8, 0, 4, 0) };
        TextElement.SetFontSize(name, 13.5);
        TextElement.SetFontWeight(name, FontWeights.Medium);
        var levels = new UniformGrid { Rows = 1, Columns = efforts.Length };
        var options = model.ToLookup(o => NormalizeEffortKey(o.EffortRaw));
        foreach (var effort in efforts)
        {
            if (options[effort].FirstOrDefault() is not { } option)
            {
                var dash = Label("—");
                dash.TextAlignment = TextAlignment.Center;
                levels.Children.Add(dash);
                continue;
            }
            var level = new CheckBox { Tag = option, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 5, 0, 5), MinHeight = 26 };
            AutomationProperties.SetName(level, $"{option.Provider.DisplayName()} · {option.Model} · {option.EffortLabel}");
            ToolTipService.SetShowOnDisabled(level, true);
            level.Checked += ToggleLevel;
            level.Unchecked += ToggleLevel;
            levels.Children.Add(level);
        }
        var row = Columns(name, levels);
        row.MinHeight = 46;
        var shade = new Border { OpacityMask = (Brush)FindResource("SelectionFade") };
        shade.SetResourceReference(Border.BackgroundProperty, "BgSurfaceTint");
        var highlight = new Border { Child = shade, BorderThickness = new Thickness(2, 0, 0, 0),
            IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        highlight.SetResourceReference(Border.BorderBrushProperty, "AccentPrimary");
        Grid.SetColumnSpan(highlight, 2);
        Grid.SetRowSpan(highlight, 2);
        Panel.SetZIndex(highlight, -1);
        row.Children.Add(highlight);
        Agents.Children.Add(row);
        models.Add(new(highlight, name, levels.Children.OfType<CheckBox>().ToArray()));
    }

    private void RefreshLevels(HashSet<string> selected, bool canAdd)
    {
        var limit = project ? $"El proyecto admite hasta {maximum} copias." : $"La prueba admite hasta {maximum} configuraciones.";
        foreach (var model in models)
        {
            bool active = false;
            foreach (var level in model.Levels)
            {
                var option = (VersusOption)level.Tag;
                bool chosen = selected.Contains(option.Key);
                level.IsChecked = chosen;
                bool enabled = chosen || canAdd;
                level.IsEnabled = enabled;
                level.ToolTip = enabled ? null : limit;
                AutomationProperties.SetHelpText(level, enabled ? "" : limit);
                active |= chosen;
            }
            if ((model.Highlight.Visibility == Visibility.Visible) == active) continue;
            model.Highlight.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            model.Name.SetResourceReference(TextElement.ForegroundProperty, active ? "AccentPrimary" : "TextPrimary");
        }
    }

    private Grid Columns(FrameworkElement title, UniformGrid levels)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new() { Width = new GridLength(2.3, GridUnitType.Star), MinWidth = 150 });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(levels.Columns, GridUnitType.Star) });
        row.RowDefinitions.Add(new());
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Children.Add(title);
        row.Children.Add(levels);
        rows.Add(row);
        return row;
    }

    private void ResizeColumns(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) AlignColumns(e.NewSize.Width);
    }

    // Move the names above their row on narrow screens, keeping the same keyboard targets.
    private void AlignColumns(double width)
    {
        if (rows.Count == 0) return;
        bool compact = width < 150 + 52 * rows[0].ColumnDefinitions[1].Width.Value;
        if (compactLayout == compact) return;
        compactLayout = compact;
        foreach (var row in rows)
        {
            var name = row.Children[0];
            var levels = row.Children[1];
            name.Visibility = row == rows[0] && compact ? Visibility.Collapsed : Visibility.Visible;
            if (name is ModelMetadata model)
                model.Margin = new Thickness(8, compact ? 6 : 0, 4, 0);
            Grid.SetColumnSpan(name, compact ? 2 : 1);
            Grid.SetColumn(levels, compact ? 0 : 1);
            Grid.SetColumnSpan(levels, compact ? 2 : 1);
            Grid.SetRow(levels, compact ? 1 : 0);
        }
    }

    private static TextBlock Label(string text, bool muted = true)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            FontSize = muted ? 12 : 13.5, FontWeight = muted ? FontWeights.Normal : FontWeights.SemiBold };
        label.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextMuted" : "TextPrimary");
        return label;
    }
}

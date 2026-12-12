using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Benchmarks;

/// <summary>Same keyboard order and responsive columns in the library and project editors.</summary>
public class BenchmarkModelRow : Grid
{
    internal void Configure(FrameworkElement badge, FrameworkElement provider, FrameworkElement model,
        FrameworkElement effort, FrameworkElement skills, FrameworkElement actions)
    {
        Margin = new Thickness(0, 8, 0, 8);
        for (var i = 0; i < 3; i++) RowDefinitions.Add(new() { Height = GridLength.Auto });
        ColumnDefinitions.Add(new() { Width = new GridLength(34) });
        ColumnDefinitions.Add(new() { Width = new GridLength(196) });
        ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star), MinWidth = 115 });
        ColumnDefinitions.Add(new() { Width = new GridLength(362) });
        ColumnDefinitions.Add(new());
        ColumnDefinitions.Add(new() { Width = new GridLength(60) });

        foreach (var item in new[] { badge, provider, model, effort, skills, actions })
        {
            item.VerticalAlignment = VerticalAlignment.Center;
            if (item.Parent is null) Children.Add(item);
        }
        badge.Margin = new Thickness(0, 0, 10, 0);
        badge.Width = badge.Height = 24;
        provider.Margin = model.Margin = new Thickness(0, 0, 8, 0);
        SetColumn(provider, 1);
        SetColumn(model, 2);
        SetColumn(actions, 5);

        void Fit(double width)
        {
            var narrow = width < 845;
            ColumnDefinitions[1].Width = new GridLength(width < 485 ? 124 : 196);
            ColumnDefinitions[3].Width = new GridLength(narrow ? 0 : 362);
            var stacked = width < 1090;
            SetRow(effort, narrow ? 1 : 0);
            SetColumn(effort, narrow ? 1 : 3);
            SetColumnSpan(effort, narrow ? 5 : 1);
            effort.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(2, 0, 14, 0);
            SetRow(skills, narrow ? 2 : stacked ? 1 : 0);
            SetColumn(skills, stacked ? 1 : 4);
            SetColumnSpan(skills, stacked ? 5 : 1);
            skills.Margin = new Thickness(0, stacked ? 8 : 0, 0, 0);
            ColumnDefinitions[4].Width = stacked ? new GridLength(0) : new GridLength(1.2, GridUnitType.Star);
        }
        Fit(ActualWidth);
        SizeChanged += (_, e) => { if (e.WidthChanged) Fit(e.NewSize.Width); };
    }
}

/// <summary>Uses the row layout so columns line up even with different numbers of efforts.</summary>
public sealed class BenchmarkModelHeader : BenchmarkModelRow
{
    public BenchmarkModelHeader()
    {
        static TextBlock Label(string text)
        {
            var label = new TextBlock { Text = text, FontSize = 12 };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            return label;
        }
        Configure(new Border(), Label("Proveedor"), Label("Modelo"), Label("Esfuerzo"), Label("Skills"), new Border());
        Margin = new Thickness(0, 0, 0, 2);
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            // Retain the available width to detect the return to the full table layout.
            MaxHeight = e.NewSize.Width >= 1090 ? double.PositiveInfinity : 0;
        };
    }
}

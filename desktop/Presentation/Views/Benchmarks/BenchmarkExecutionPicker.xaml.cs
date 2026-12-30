using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkExecutionPicker : UserControl
{
    private sealed record LimitOption(int Count)
    {
        public string Label => Count == 0 ? "Todas a la vez" : $"{Count} a la vez";
    }

    private bool syncing, parallel, shared;
    private int limit = 2;
    private int runs;

    public BenchmarkExecutionPicker()
    {
        InitializeComponent();
        Mode.SelectionChanged += (_, _) =>
        {
            if (syncing || Mode.SelectedItem == null) return;
            parallel = Mode.SelectedItem == ParallelOption;
            Refresh();
            Changed?.Invoke();
            Committed?.Invoke();
        };
        Limit.SelectionChanged += (_, _) =>
        {
            if (syncing || Limit.SelectedValue is not int value) return;
            limit = value;
            Changed?.Invoke();
            Committed?.Invoke();
        };
        TimePreset.SelectionChanged += (_, _) =>
        {
            if (TimePreset.SelectedValue is not string value) return;
            var custom = value == "custom";
            CustomTimeout.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            if (!custom)
            {
                if (TimeoutBox.Text == value) return;
                TimeoutBox.Text = value;
                Committed?.Invoke();
            }
            else if (TimePreset.IsKeyboardFocusWithin)
            {
                TimeoutBox.Focus();
                TimeoutBox.SelectAll();
            }
        };
        TimeoutBox.TextChanged += (_, _) => MatchTimeout();
        TimeoutBox.LostKeyboardFocus += (_, _) => MatchTimeout();
        MatchTimeout();
        RoundsDecBtn.Click += (_, _) => StepRounds(-1);
        RoundsIncBtn.Click += (_, _) => StepRounds(1);
        RoundsInput.LostFocus += (_, _) => Committed?.Invoke();
        TimeoutBox.LostFocus += (_, _) => Committed?.Invoke();
        RoundsInput.TextChanged += (_, _) => Changed?.Invoke();
        TimeoutBox.TextChanged += (_, _) => Changed?.Invoke();
        Update(0, false, false);
    }

    internal event Action? Changed;

    private void MatchTimeout()
    {
        // Don't collapse the custom field while a partially typed value matches a preset.
        if (TimeoutBox.IsKeyboardFocused) return;
        var item = TimePreset.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, TimeoutBox.Text));
        TimePreset.SelectedValue = item?.Tag ?? "custom";
    }

    private void StepRounds(int delta)
    {
        BenchmarkRounds.TryParse(RoundsInput.Text, out var current);
        RoundsInput.Text = BenchmarkRounds.Step(current, delta).ToString();
        Committed?.Invoke();
    }

    internal void CopyFrom(BenchmarkExecutionPicker other)
    {
        Parallelism = other.Parallelism;
        RoundsInput.Text = other.RoundsInput.Text;
        TimeoutBox.Text = other.TimeoutBox.Text;
    }

    internal event Action? Committed;

    private void FitSchedule(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var grid = (Grid)sender;
        var wide = e.NewSize.Width >= 890;
        var stacked = e.NewSize.Width < 585;
        grid.ColumnDefinitions[0].Width = wide ? GridLength.Auto : new(1, GridUnitType.Star);
        grid.ColumnDefinitions[2].Width = wide ? GridLength.Auto : new(0);
        Grid.SetColumnSpan(RoundsSlot, stacked ? 3 : 1);
        Grid.SetRow(ExecutionMode, wide ? 0 : 1);
        Grid.SetColumn(ExecutionMode, wide ? 1 : 0);
        Grid.SetColumnSpan(ExecutionMode, wide ? 1 : 3);
        Grid.SetRow(TimeSlot, stacked ? 2 : 0);
        Grid.SetColumn(TimeSlot, wide ? 2 : stacked ? 0 : 1);
        Grid.SetColumnSpan(TimeSlot, stacked ? 3 : 1);
        ExecutionMode.HorizontalAlignment = wide ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        TimeSlot.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    internal static bool SharesQuota(IEnumerable<VersusOption> options) =>
        options.GroupBy(o => o.Provider).Any(group => group.Skip(1).Any() &&
            (group.Any(o => o.QuotaPool == ProviderKindExtensions.UnknownPool) ||
             group.Select(o => o.QuotaPool).Distinct(StringComparer.OrdinalIgnoreCase).Count() < group.Count()));

    internal static string Summary(int parallelism, int configurations) =>
        configurations < 2 || parallelism == 1 ? "En serie" : parallelism == 0 ? "Todas a la vez" :
        $"{Math.Min(parallelism, configurations)} a la vez";

    // Preserve the requested width while the user edits the list of configurations.
    internal int Parallelism
    {
        get => parallel ? limit : 1;
        set
        {
            parallel = value is 0 or > 1;
            limit = parallel ? value : 2;
            Refresh();
        }
    }

    internal void Update(long runsPerRound, bool editable, bool sharesQuota, string? resourceNotice = null)
    {
        runs = (int)Math.Clamp(runsPerRound, 0, int.MaxValue);
        shared = sharesQuota;
        Restriction.Text = resourceNotice ?? "";
        Mode.IsEnabled = Limit.IsEnabled = editable;
        ParallelOption.IsEnabled = runs > 1;
        Refresh();
    }

    private void Refresh()
    {
        syncing = true;
        try
        {
            var concurrent = parallel && runs > 1;
            Restriction.Visibility = concurrent && Restriction.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Mode.SelectedItem = concurrent ? ParallelOption : SerialOption;
            Pair.Visibility = concurrent && runs == 2 ? Visibility.Visible : Visibility.Collapsed;
            Limit.Visibility = concurrent && runs > 2 ? Visibility.Visible : Visibility.Collapsed;
            if (Limit.Visibility == Visibility.Visible)
            {
                if (Limit.Items.Count != runs - 1)
                    Limit.ItemsSource = Enumerable.Range(2, runs - 2).Select(n => new LimitOption(n)).Append(new(0)).ToArray();
                Limit.SelectedValue = limit >= runs ? 0 : limit;
            }
            var warning = concurrent && shared;
            Note.Visibility = concurrent ? Visibility.Visible : Visibility.Collapsed;
            Note.SetResourceReference(Border.BackgroundProperty, warning ? "BgWarningTint" : "BgCanvas");
            NoticeIcon.SetResourceReference(Path.DataProperty, warning ? "SharedQuotaIcon" : "IconInfoGeo");
            NoticeIcon.SetResourceReference(Shape.StrokeProperty, warning ? "AccentAmber" : "AccentPrimary");
            Notice.Text = warning
                ? "Cuota compartida. Si se superponen ejecuciones del mismo grupo, se mide el consumo conjunto. En los resultados podés estimar el reparto si hay precios API y lecturas comparables."
                : "La cuota se mide por separado si hay lecturas válidas y no hay otra actividad.";
        }
        finally { syncing = false; }
    }
}

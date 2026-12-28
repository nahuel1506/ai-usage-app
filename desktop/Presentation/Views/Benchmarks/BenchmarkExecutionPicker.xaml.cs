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
        };
        Limit.SelectionChanged += (_, _) =>
        {
            if (syncing || Limit.SelectedValue is not int value) return;
            limit = value;
            Changed?.Invoke();
        };
        Update(0, false, false);
    }

    internal event Action? Changed;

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
            Note.Visibility = runs == 0 ? Visibility.Collapsed : Visibility.Visible;
            Note.SetResourceReference(Border.BackgroundProperty, warning ? "BgWarningTint" : "BgCanvas");
            NoticeIcon.SetResourceReference(Path.DataProperty, warning ? "SharedQuotaIcon" : "IconInfoGeo");
            NoticeIcon.SetResourceReference(Shape.StrokeProperty, warning ? "AccentAmber" : "AccentPrimary");
            Notice.Text = warning
                ? "Cuota compartida. Si se superponen ejecuciones del mismo grupo, se mide el consumo conjunto. En los resultados podés estimar el reparto si hay precios API y lecturas comparables."
                : runs == 1 ? "Agregá otro modelo o nivel de esfuerzo para ejecutar en paralelo."
                : concurrent ? "La cuota se mide por separado si hay lecturas válidas y no hay otra actividad."
                : "Cada ejecución empieza cuando termina la anterior.";
        }
        finally { syncing = false; }
    }
}

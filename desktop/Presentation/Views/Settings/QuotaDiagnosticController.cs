using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Settings;

internal sealed class QuotaDiagnosticController
{
    private readonly QuotaDiagnosticView view;
    private ProviderState? source;
    private IReadOnlyList<BenchmarkRun> benchmarks = [];
    private string? pool;
    private int minutes = 10080;

    internal QuotaDiagnosticController(QuotaDiagnosticView view)
    {
        this.view = view;
        view.Weekly.Click += SelectLimit;
        view.FiveHours.Click += SelectLimit;
        view.Gemini.Click += SelectPool;
        view.ClaudeGpt.Click += SelectPool;
    }

    internal void Show(ProviderState state, IReadOnlyList<BenchmarkRun> runs)
    {
        if (state != source)
        {
            source = state;
            minutes = 10080;
            pool = null;
            view.Events.Children.Clear();
        }
        benchmarks = runs;
        Render();
    }

    private void SelectLimit(object sender, RoutedEventArgs e)
    {
        minutes = sender == view.Weekly ? 10080 : 300;
        Render();
    }

    private void SelectPool(object sender, RoutedEventArgs e) => SelectPool((string)((Button)sender).Tag);

    internal void SelectPool(string? selected)
    {
        if (selected is null || selected == pool) return;
        pool = selected;
        Render();
    }

    private void Render()
    {
        if (source is not { } state) return;
        var sample = state.AccountBalance;
        var agy = state.Kind == ProviderKind.Antigravity;
        var bothGroups = agy && sample?.AvailableWindows("gemini").Any == true &&
            sample.AvailableWindows("claude_gpt").Any;
        if (!bothGroups || pool is null)
            pool = agy && sample?.AvailableWindows("claude_gpt").Any == true && !bothGroups
                ? "claude_gpt" : state.Kind.DefaultPool();
        view.Pools.Visibility = bothGroups ? Visibility.Visible : Visibility.Collapsed;
        view.Agent.Visibility = bothGroups ? Visibility.Collapsed : Visibility.Visible;
        view.Agent.Text = agy && sample != null ? Ui.PoolLabel(pool) : state.Kind.DisplayName();
        Ui.ApplySegmentedSelection(pool, view.Gemini, view.ClaudeGpt);

        var quota = sample?.AvailableWindows(state.Kind == ProviderKind.Codex ? null : pool) ?? default;
        if (!quota.Both) minutes = quota.HasFiveHours ? 300 : 10080;
        view.Limits.Visibility = quota.Both ? Visibility.Visible : Visibility.Collapsed;
        view.SingleLimit.Text = quota.WeeklyOnly ? "Solo semanal" : quota.HasFiveHours && !quota.Both ? "Solo 5 horas" : "";
        Ui.ApplySegmentedSelection(minutes.ToString(), view.Weekly, view.FiveHours);
        var report = QuotaDiagnostic.For(state, pool, minutes, DateTimeOffset.UtcNow, benchmarks);
        view.Used.Text = Percent(report.Used);
        view.Scope.Text = report.Used is null ? "" : minutes == 10080 ? "usado en la semana" : "usado en 5 horas";
        view.Status.Text = report.Status;
        view.StatusIcon.SetResourceReference(Path.DataProperty, report.Fresh ? "IconCheckGeo" : "IconClockGeo");
        view.StatusIcon.SetResourceReference(Shape.StrokeProperty, report.Fresh ? "AccentSuccess" : "AccentAmber");
        view.Note.Text = report.Note;
        view.Period.Text = report.Period;
        ShowAmounts(report);
        view.ShowEvents(report.Events ?? []);
    }

    private void ShowAmounts(QuotaDiagnostic report)
    {
        view.Bar.Children.Clear();
        view.Bar.ColumnDefinitions.Clear();
        view.Legend.Children.Clear();
        view.Bar.Visibility = report.Used.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (report.Used is not { } used) return;
        if (report.Parts is { } parts)
        {
            AddPart("Medido", parts.Complete + parts.Partial, "AccentPrimary");
            AddPart("Estimado", parts.Estimated, "EstimateStripes", estimate: true);
            if (parts.Benchmarks > 0) AddPart("Benchmarks", parts.Benchmarks, "AccentPurple");
            AddPart("Sin atribuir", parts.Unassigned, "AccentAmber");
        }
        else AddPart("Cuenta", used, "AccentPrimary");
        AddPart("Disponible", 100 - used, "TrackBg");
    }

    private void AddPart(string caption, double amount, string brushKey, bool estimate = false) =>
        view.AddPart(caption, amount, amount > 0 && estimate ? QuotaEstimate.Format(amount) : Percent(amount), brushKey);
}

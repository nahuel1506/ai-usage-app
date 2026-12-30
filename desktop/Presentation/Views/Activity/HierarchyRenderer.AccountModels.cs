using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    internal static readonly RoutedEvent EffortsRequested = EventManager.RegisterRoutedEvent(
        nameof(EffortsRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(HierarchyRenderer));

    internal sealed class EffortRequest(string? model, bool weekly) : RoutedEventArgs(EffortsRequested)
    {
        internal string? Model { get; } = model;
        internal bool Weekly { get; } = weekly;
    }

    private static Button EffortLink(string? model, bool weekly)
        => BenchmarkAction("IconTargetGeo", "Comparar esfuerzos", button =>
            button.RaiseEvent(new EffortRequest(model, weekly)));

    private static Button BenchmarkAction(string icon, string title, Action<Button> open)
    {
        var label = new DockPanel { Children =
        {
            Ui.Icon(icon, "AccentPrimary", 15, new Thickness(0, 0, 6, 0)),
            LinkText(title, size: 13)
        }};
        var action = ActivityLink(label, title + " en Benchmarks", open);
        action.HorizontalAlignment = HorizontalAlignment.Left;
        action.Padding = new Thickness(0, 9, 4, 2);
        return action;
    }

    internal static void AccountModels(StackPanel body, AccountModelUsage[] models, PaginatorState pager, Action redraw,
        bool hasQuota = true, string? scope = null, bool weekly = false, Func<AccountModelUsage, ModelQuotaHistory?>? history = null)
    {
        var (page, _) = pager.Slice(models);
        var title = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        AddPageButtons(tools, "modelos", pager, models.Length, redraw);
        DockPanel.SetDock(tools, Dock.Right);
        title.Children.Add(tools);
        var units = hasQuota ? weekly ? "Semanal · API en USD" : "Cuota 5 h · API en USD" : "API en USD";
        var caption = scope is null ? units : $"{scope} · {units}";
        if (models.Any(m => m.MeanDurationMs.HasValue)) caption += " · Duración media";
        var context = AccountText(caption, muted: true);
        title.Children.Add(context);
        body.Children.Add(title);

        var table = new StackPanel();
        body.Children.Add(table);
        var layout = -1;
        void Draw(double width)
        {
            var next = width < 560 ? 0 : 1;
            if (next == layout) return;
            layout = next;
            table.Children.Clear();
            foreach (var model in page)
            {
                var line = new Grid { MinHeight = 42, Margin = new Thickness(6, 3, 6, 3) };
                line.ColumnDefinitions.Add(new ColumnDefinition());
                if (layout > 0) line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                if (hasQuota) line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(layout == 0 ? 93 : 139) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(layout == 0 ? 79 : 105) });
                var count = CountLabel(model.Prompts, "prompt");
                var identity = new StackPanel();
                identity.Children.Add(AccountModelName(model, duration: true));
                SetCell(line, identity, 0);
                if (layout == 0) identity.Children.Add(AccountText(count, muted: true));
                else SetCell(line, AccountText(count, muted: true), 1);
                if (hasQuota)
                    SetCell(line, LinkText(ActivityPeriod.FormatTotal(model.MeasuredPp, model.Estimated), bold: true),
                        line.ColumnDefinitions.Count - 2, true);
                var price = Money(model.CostUsd) + (model.PartialCost ? "*" : "");
                SetCell(line, hasQuota ? AccountText(price) : LinkText(price), line.ColumnDefinitions.Count - 1, true);
                table.Children.Add(WindowLine(ModelLink(line, model, hasQuota, weekly, history)));
            }
        }
        Draw(body.ActualWidth);
        table.SizeChanged += (_, e) => { if (e.WidthChanged) Draw(e.NewSize.Width); };
        if (page.Any(model => model.PartialCost)) body.Children.Add(Meta("* Precio parcial"));
        body.Children.Add(EffortLink(null, !hasQuota || weekly));
    }

    private static Button ModelLink(FrameworkElement content, AccountModelUsage model, bool hasQuota,
        bool weekly, Func<AccountModelUsage, ModelQuotaHistory?>? history)
    {
        var name = ModelLabel(model.Model, model.Effort);
        var result = new List<string> { name, CountLabel(model.Prompts, "prompt") };
        if (hasQuota)
        {
            result.Add($"Cuota · {ActivityPeriod.FormatTotal(model.MeasuredPp, model.Estimated)}");
            if (model.MeasuredPp.HasValue)
                result.Add($"Cuota medida · {Percent(model.MeasuredPp)}" + (model.Quota.Partial > 0 ? " · parcial" : ""));
            if (model.Estimated > 0) result.Add($"Estimada · {QuotaEstimate.Format(model.Estimated)}");
            result.Add($"{Number(model.Quota.Measured)} de {Number(model.Prompts)} con medición completa");
            result.Add($"Mediana por prompt · {Percent(model.Quota.Median)}");
        }
        result.Add($"Equivalente API · {UsdAmount(model.CostUsd, model.PartialCost)}");
        result.Add($"Duración media · {PromptDuration(model.MeanDurationMs)}");
        return ActivityLink(content, string.Join(" · ", result),
            source => ModelDetail(source, model, hasQuota, weekly, history?.Invoke(model)));
    }

    private static ModelMetadata AccountModelName(AccountModelUsage model, bool duration = false)
    {
        var label = new ModelMetadata
        {
            Model = model.Model, Effort = model.Effort,
            Duration = duration ? PromptDuration(model.MeanDurationMs) : null,
            IsEmphasized = true, Margin = new Thickness(0, 0, 8, 0)
        };
        TextElement.SetFontSize(label, duration ? 13 : 14);
        return label;
    }

    private static void ModelDetail(FrameworkElement source, AccountModelUsage selected, bool hasQuota,
        bool weekly, ModelQuotaHistory? history)
    {
        var title = ModelLabel(selected.Model, selected.Effort);
        var detail = new ActivityDetail();
        if (hasQuota)
        {
            detail.Usage(weekly ? "Cuota semanal" : "Cuota de 5 h", selected.MeasuredPp, selected.Estimated);
            detail.Divide();
        }
        detail.Metric(selected.PartialCost ? "Equivalente API parcial" : "Equivalente API", UsdAmount(selected.CostUsd));
        detail.Metric($"Duración media · {CountLabel(selected.Timed, "prompt")}", PromptDuration(selected.MeanDurationMs),
            icon: selected.MeanDurationMs.HasValue ? "IconTimerGeo" : null);
        detail.Metric("Prompts registrados", Number(selected.Prompts));
        if (hasQuota)
        {
            detail.Metric("Con medición completa", Number(selected.Quota.Measured));
            if (selected.Quota.Partial > 0) detail.Metric("Con medición parcial", Number(selected.Quota.Partial));
            if (selected.EstimatedCount > 0) detail.Metric("Con estimación", Number(selected.EstimatedCount));
            detail.Metric("Mediana por prompt", Percent(selected.Quota.Median));
            detail.Divide(weekly ? "Últimos 30 días · Semanal" : "Últimos 30 días · 5 h");
            detail.Metric("Mediana por prompt", history?.Median is { } median ? Percent(median) : "No disponible");
            if (history is not null)
                detail.Metric("Con medición completa", $"{Number(history.Measured)} de {Number(history.Prompts)}");
            if (history?.Estimated is > 0 and var estimate)
                detail.Metric("Cuota estimada", QuotaEstimate.Format(estimate));
            detail.Note("La mediana es el valor central del consumo por prompt. Solo incluye mediciones completas de este modelo y esfuerzo.");
        }
        detail.Add(EffortLink(selected.Model, !hasQuota || weekly));
        detail.ShowModal(source, title, 480, AccountModelName(selected));
    }
}

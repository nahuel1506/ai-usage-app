using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    internal static void AccountModels(StackPanel body, AccountModelUsage[] models, PaginatorState pager, Action redraw,
        bool hasQuota = true, string? scope = null, bool weekly = false, Func<AccountModelUsage, ModelQuotaHistory?>? history = null)
    {
        var (page, _) = pager.Slice(models);
        var title = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        AddPageButtons(tools, "modelos", pager, models.Length, redraw);
        DockPanel.SetDock(tools, Dock.Right);
        title.Children.Add(tools);
        var units = hasQuota ? weekly ? "Semanal · API en USD" : "Cuota 5 h · API en USD" : "API en USD";
        var context = AccountText(scope is null ? units : $"{scope} · {units}", muted: true);
        DockPanel.SetDock(context, Dock.Right);
        title.Children.Add(context);
        title.Children.Add(Ui.Icon("IconModelGeo", Ui.Theme("TextMuted"), 16, new Thickness(0, 0, 8, 0)));
        var heading = AccountText("Modelos y esfuerzo", bold: true);
        heading.FontSize = 15;
        title.Children.Add(heading);
        body.Children.Add(title);

        var table = new StackPanel();
        body.Children.Add(table);
        var maximum = models.Max(m => (m.MeasuredPp ?? 0) + m.Estimated);
        var layout = -1;
        void Draw(double width)
        {
            var next = width < 560 ? 0 : width < 735 ? 1 : 2;
            if (next == layout) return;
            layout = next;
            context.Visibility = width < 540 && scope is null ? Visibility.Collapsed : Visibility.Visible;
            table.Children.Clear();
            foreach (var model in page)
            {
                var line = new Grid { MinHeight = 42, Margin = new Thickness(6, 3, 6, 3) };
                line.ColumnDefinitions.Add(new ColumnDefinition());
                if (layout > 0) line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                if (layout == 2 && hasQuota)
                {
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
                    var bar = QuotaMeter(model.MeasuredPp ?? 0, model.Estimated, maximum);
                    bar.Margin = new Thickness(6, 0, 12, 0);
                    SetCell(line, bar, 2);
                }
                if (hasQuota) line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(layout == 0 ? 93 : 139) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(layout == 0 ? 79 : 105) });
                var name = model.Effort is null ? model.Model : $"{model.Model} · {EffortLabel(model.Effort)}";
                var count = CountLabel(model.Prompts, "prompt");
                var identity = new StackPanel();
                identity.Children.Add(AccountModelName(model.Model, name));
                SetCell(line, identity, 0);
                if (layout == 0) identity.Children.Add(AccountText(count, muted: true));
                else SetCell(line, AccountText(count, muted: true), 1);
                var result = new List<string> { name, count };
                if (hasQuota)
                {
                    var amount = QuotaLabel(model.MeasuredPp, model.Estimated);
                    SetCell(line, amount, line.ColumnDefinitions.Count - 2, true);
                    if (model.MeasuredPp.HasValue)
                        result.Add($"Cuota medida · {Percent(model.MeasuredPp)}" + (model.Quota.Partial > 0 ? " · parcial" : ""));
                    if (model.Estimated > 0) result.Add($"Estimada · {QuotaEstimate.Format(model.Estimated)}");
                    result.Add($"{Number(model.Quota.Measured)} de {Number(model.Prompts)} con medición completa");
                    result.Add($"Mediana por prompt · {Percent(model.Quota.Median)}");
                }
                var price = Money(model.CostUsd) + (model.PartialCost ? "*" : "");
                SetCell(line, AccountText(price), line.ColumnDefinitions.Count - 1, true);
                result.Add($"Equivalente API · {price}");
                result.Add($"Duración media · {PromptDuration(model.MeanDurationMs)}");
                var button = AccountLink(line, string.Join(" · ", result),
                    () => ModelDetail(table, model, hasQuota, weekly, history?.Invoke(model)));
                button.ToolTip = string.Join(Environment.NewLine, result) + "\nVer detalle e historial de 30 días";
                table.Children.Add(WindowLine(button));
            }
        }
        Draw(body.ActualWidth);
        table.SizeChanged += (_, e) => { if (e.WidthChanged) Draw(e.NewSize.Width); };
    }

    private static FrameworkElement AccountModelName(string model, string nameText)
    {
        var text = AccountText(nameText, bold: true);
        text.Margin = new Thickness(0, 0, 8, 0);
        var markKey = ResolveModelFamily(model) switch
        {
            "openai" => "OpenAiModelMark",
            "gemini" => "GeminiModelMark",
            "claude" => "ClaudeModelMark",
            _ => null
        };
        if (markKey is null) return text;

        var mark = new Image
        {
            Width = 16, Height = 16, Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        mark.SetResourceReference(Image.SourceProperty, markKey);
        RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
        var name = new DockPanel();
        name.Children.Add(mark);
        name.Children.Add(text);
        return name;
    }

    private static void ModelDetail(FrameworkElement source, AccountModelUsage selected, bool hasQuota,
        bool weekly, ModelQuotaHistory? history)
    {
        var title = selected.Effort is null ? selected.Model : $"{selected.Model} · {EffortLabel(selected.Effort)}";
        ActivityAllocation.ShowPopup(source, title, () =>
        {
            var details = new StackPanel();
            void Metric(string name, string value)
            {
                var row = new DockPanel { MinHeight = 30 };
                var amount = AccountText(value, bold: true);
                DockPanel.SetDock(amount, Dock.Right);
                row.Children.Add(amount);
                row.Children.Add(AccountText(name, muted: true));
                details.Children.Add(WindowLine(row));
            }
            if (hasQuota)
                Metric(selected.Quota.Partial > 0 ? "Cuota medida · incluye parciales" : "Cuota medida",
                    Percent(selected.MeasuredPp));
            Metric(selected.PartialCost ? "Equivalente API parcial" : "Equivalente API",
                Money(selected.CostUsd));
            if (hasQuota) Metric("Mediana por prompt", Percent(selected.Quota.Median));
            Metric("Prompts registrados", Number(selected.Prompts));
            if (hasQuota) Metric("Con medición completa", Number(selected.Quota.Measured));
            if (hasQuota && selected.Quota.Partial > 0) Metric("Con medición parcial", Number(selected.Quota.Partial));
            if (hasQuota && selected.Estimated > 0)
                Metric($"Estimada · {CountLabel(selected.EstimatedCount, "prompt")}", QuotaEstimate.Format(selected.Estimated));
            Metric($"Duración media · {CountLabel(selected.Timed, "prompt")}", PromptDuration(selected.MeanDurationMs));
            if (!hasQuota) return details;
            var heading = AccountText(weekly ? "Últimos 30 días · Semanal" : "Últimos 30 días · 5 h", bold: true);
            heading.Margin = new Thickness(0, 14, 0, 3);
            details.Children.Add(heading);
            Metric("Mediana por prompt", history?.Median is { } median ? Percent(median) : "No disponible");
            if (history is not null)
                Metric("Con medición completa", $"{Number(history.Measured)} de {Number(history.Prompts)}");
            if (history?.Estimated is > 0 and var estimate)
                Metric("Cuota compartida estimada", QuotaEstimate.Format(estimate));
            var explanation = AccountText("La mediana es el valor central del consumo por prompt para ese modelo y esfuerzo. Solo cuenta las lecturas completas. Quedan fuera las parciales, los reinicios de cuota y la actividad simultánea.", muted: true);
            explanation.TextWrapping = TextWrapping.Wrap;
            explanation.Margin = new Thickness(0, 12, 0, 4);
            details.Children.Add(explanation);
            return details;
        });
    }
}

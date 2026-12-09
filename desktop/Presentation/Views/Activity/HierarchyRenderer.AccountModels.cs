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
        if (scope is not null)
        {
            var context = AccountText(scope, muted: true);
            DockPanel.SetDock(context, Dock.Right);
            title.Children.Add(context);
        }
        title.Children.Add(Ui.Icon("IconModelGeo", Ui.Theme("TextMuted"), 16, new Thickness(0, 0, 8, 0)));
        var heading = AccountText("Modelos y esfuerzo", bold: true);
        heading.FontSize = 15;
        title.Children.Add(heading);
        body.Children.Add(title);

        var table = new StackPanel();
        body.Children.Add(table);
        int previous = -1;
        void Draw(double width)
        {
            var layout = width < 520 ? 0 : width < 700 ? 1 : 2;
            if (layout == previous) return;
            previous = layout;
            table.Children.Clear();

            Grid Line()
            {
                var row = new Grid { MinHeight = layout == 0 ? 46 : 35 };
                void Column(double stars, int min) => row.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(stars, GridUnitType.Star), MinWidth = min
                });
                Column(1.45, 0);
                Column(layout == 0 ? 0 : .74, layout == 0 ? 0 : 67);
                Column(layout == 0 ? 0 : .65, layout == 0 ? 0 : layout == 1 ? 92 : 122);
                Column(.79, 80);
                if (hasQuota) Column(.72, 97);
                return row;
            }

            var head = Line();
            head.MinHeight = 33;
            SetCell(head, AccountText("Modelo", muted: true), 0);
            if (layout != 0)
            {
                SetCell(head, layout == 2 ? AccountCaption("Esfuerzo", "IconEffortGeo") : AccountText("Esfuerzo", muted: true), 1);
                SetCell(head, AccountCaption(layout == 2 ? "Duración media" : "Duración", "IconClockGeo"), 2, true);
            }
            if (hasQuota)
            {
                SetCell(head, layout == 2 ? AccountCaption("Medidos", "IconCheckGeo") : AccountText("Medidos", muted: true), 3, true);
                var help = AccountLink(WithInfo(AccountText("Por prompt", muted: true)), "Cómo se calcula la cuota por prompt", () =>
                    ModelDetail(table, models, null, true, weekly, null));
                help.ToolTip = "Mediana de cuota por prompt con medición completa";
                SetCell(head, help, 4, true);
            }
            else SetCell(head, AccountText("Prompts", muted: true), 3, true);
            table.Children.Add(head);
            foreach (var model in page)
            {
                var line = Line();
                var label = AccountModelName(model.Model);
                var effort = EffortLabel(model.Effort);
                var duration = PromptDuration(model.MeanDurationMs);
                if (layout == 0)
                {
                    var compact = new StackPanel();
                    compact.Children.Add(label);
                    var detail = new StackPanel { Orientation = Orientation.Horizontal };
                    detail.Children.Add(AccountText(effort, muted: true));
                    detail.Children.Add(Ui.Icon("IconClockGeo", Ui.Theme("TextMuted"), 12, new Thickness(9, 0, 4, 0)));
                    detail.Children.Add(AccountText(duration, muted: true));
                    compact.Children.Add(detail);
                    SetCell(line, compact, 0);
                }
                else
                {
                    SetCell(line, label, 0);
                    SetCell(line, AccountText(effort), 1);
                    SetCell(line, AccountText(duration), 2, true);
                }
                var measured = $"{Number(model.Quota.Measured)} de {Number(model.Prompts)}";
                SetCell(line, AccountText(hasQuota ? measured : Number(model.Prompts)), 3, true);
                if (hasQuota) SetCell(line, AccountText(Percent(model.Quota.Median), bold: true), 4, true);
                var description = $"{model.Model} · {effort}";
                var result = hasQuota ? $"{measured} con medición completa · {Percent(model.Quota.Median)} por prompt"
                    : CountLabel(model.Prompts, "prompt");
                var button = AccountLink(line, $"{description} · {result}",
                    () => ModelDetail(table, models, model, hasQuota, weekly, history?.Invoke(model)));
                button.ToolTip = $"{description}\n{result}\nVer detalle";
                table.Children.Add(WindowLine(button));
            }
        }
        Draw(body.ActualWidth);
        table.SizeChanged += (_, e) => { if (e.WidthChanged) Draw(e.NewSize.Width); };
    }

    private static FrameworkElement AccountModelName(string model)
    {
        var text = AccountText(model, bold: true);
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

    private static void ModelDetail(FrameworkElement source, AccountModelUsage[] models, AccountModelUsage? selected, bool hasQuota,
        bool weekly, ModelQuotaHistory? history)
    {
        var title = selected is null ? "Cuota por prompt" : $"{selected.Model} · {EffortLabel(selected.Effort)}";
        ActivityAllocation.ShowPopup(source, title, _ =>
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
            if (selected is not null)
            {
                if (hasQuota) Metric("Mediana por prompt", Percent(selected.Quota.Median));
                Metric("Prompts registrados", Number(selected.Prompts));
                if (hasQuota) Metric("Con medición completa", Number(selected.Quota.Measured));
                if (hasQuota && selected.Quota.Partial > 0) Metric("Con medición parcial", Number(selected.Quota.Partial));
                Metric($"Duración media · {CountLabel(selected.Timed, "prompt")}", PromptDuration(selected.MeanDurationMs));
                var heading = AccountText(weekly ? "Últimos 30 días · Semanal" : "Últimos 30 días · 5 h", bold: true);
                heading.Margin = new Thickness(0, 14, 0, 3);
                details.Children.Add(heading);
                Metric("Mediana por prompt", history?.Median is { } median ? Percent(median) : "No disponible");
                if (history is not null)
                    Metric("Con medición completa", $"{Number(history.Measured)} de {Number(history.Prompts)}");
            }
            else Metric("Con medición completa", $"{Number(models.Sum(m => m.Quota.Measured))} de {Number(models.Sum(m => m.Prompts))}");
            if (!hasQuota) return details;
            var explanation = AccountText("La mediana es el valor central del consumo por prompt para ese modelo y esfuerzo. Solo cuenta las lecturas completas. Quedan fuera las parciales, los reinicios de cuota y la actividad simultánea.", muted: true);
            explanation.TextWrapping = TextWrapping.Wrap;
            explanation.Margin = new Thickness(0, 12, 0, 4);
            details.Children.Add(explanation);
            return details;
        });
    }
}

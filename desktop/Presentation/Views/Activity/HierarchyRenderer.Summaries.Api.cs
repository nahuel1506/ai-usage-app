using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static (PromptCostPart[] Parts, bool Partial) CostBreakdown(IEnumerable<JsonElement> prices, double? total)
    {
        if (total is null) return ([], false);
        var byLabel = new Dictionary<string, PromptCostPart>();
        var incomplete = false;
        foreach (var price in prices)
        {
            if (price.Number("usd") is not { } usd || usd < 0) continue;
            var subtotal = 0d;
            foreach (var part in PromptInspection.CostParts(price))
            {
                if (part.Amount < 0) continue;
                subtotal += part.Amount;
                byLabel[part.Label] = byLabel.TryGetValue(part.Label, out var current)
                    ? current with { Amount = current.Amount + part.Amount } : part;
            }
            // Older records can include a non-zero total without any components, even below one cent.
            if (usd > 0 && subtotal == 0) incomplete = true;
        }
        var parts = byLabel.Values.ToArray();
        var tolerance = total < 0.01 ? 0.00005 : total < 1 ? 0.0005 : 0.005;
        return (parts, incomplete || Math.Abs(parts.Sum(p => p.Amount) - total.Value) >= tolerance);
    }

    private static StackPanel ApiSummary(IEnumerable<UsageTotals> readings,
        IEnumerable<(JsonElement Cost, string? Model)> prices, bool chat, bool incomplete)
    {
        const string title = "Tokens y API";
        var totals = UsageTotals.Sum(readings, incomplete);
        var price = UsdAmount(totals.Cost, totals.PartialCost);
        var (parts, partialBreakdown) = CostBreakdown(prices.Select(p => p.Cost), totals.Cost);
        var note = totals.Cost is null ? "Sin precios para este período."
            : parts.Length == 0 ? "Sin desglose de precios."
            : partialBreakdown ? "Desglose parcial de precios." : null;
        void Show(Button anchor)
        {
            var detail = new ActivityDetail();
            detail.Metric("Equivalente API", price, primary: true);
            detail.Metric(totals.PartialTokens ? "Tokens registrados · parcial" : "Tokens registrados", Number(totals.Tokens));
            if (parts.Length > 0)
            {
                detail.Divide("Importes por concepto");
                foreach (var part in parts) detail.Metric(part.Label, UsdAmount(part.Amount));
            }
            detail.Note(note);
            if (totals.PartialCost) detail.Note("El subtotal incluye solo las llamadas con precio disponible.");
            if (totals.Cost is null || totals.PartialCost)
                foreach (var reason in prices.Select(p => ApiPriceCoverage.ExplainGap(p.Cost, p.Model)).Distinct())
                    detail.Note(reason);
            if (incomplete) detail.Note("Historial parcial.");
            detail.Note("El equivalente API usa tarifas de referencia en dólares. El costo de la suscripción se calcula aparte.");
            detail.ShowModal(anchor, title, 480);
        }

        var body = SummarySection(title, "IconDollarGeo", Show);
        var main = new StackPanel { Margin = new Thickness(0, chat ? 10 : 15, 0, 0) };
        var values = new DockPanel();
        var tokens = SummaryText(totals.Tokens.HasValue ? $"{ShortNumber(totals.Tokens)} tokens" : "Sin datos de tokens", muted: true);
        var tokenInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        tokenInfo.Children.Add(tokens);
        if (totals.PartialTokens)
        {
            var partial = SummaryText("Total parcial", muted: true, size: 11.5);
            partial.HorizontalAlignment = HorizontalAlignment.Right;
            tokenInfo.Children.Add(partial);
        }
        DockPanel.SetDock(tokenInfo, Dock.Right);
        values.Children.Add(tokenInfo);
        var amount = LinkText(price, bold: true, size: totals.PartialCost ? 18 : 22);
        amount.Name = "ApiTotal";
        values.Children.Add(new Viewbox
        {
            Child = amount, HorizontalAlignment = HorizontalAlignment.Left, StretchDirection = StretchDirection.DownOnly
        });
        main.Children.Add(values);
        if (totals.Cost > 0 && parts.Length > 0 && !partialBreakdown)
        {
            var bar = new Grid { Height = 9, Margin = new Thickness(0, 14, 0, 9) };
            foreach (var part in parts.Where(p => p.Amount > 0))
            {
                var segment = new Border { CornerRadius = new CornerRadius(2),
                    Margin = new Thickness(bar.Children.Count == 0 ? 0 : 2, 0, 0, 0) };
                segment.SetResourceReference(Border.BackgroundProperty, part.Color);
                Grid.SetColumn(segment, bar.ColumnDefinitions.Count);
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part.Amount, GridUnitType.Star) });
                bar.Children.Add(segment);
            }
            main.Children.Add(bar);
        }
        var open = ActivityLink(main, $"Ver desglose de tokens y API · {price} · {tokens.Text}", Show);
        body.Children.Add(open);
        if (note is not null)
        {
            var message = SummaryText(note, muted: true);
            message.Margin = new Thickness(0, 12, 0, 6);
            body.Children.Add(message);
        }
        foreach (var part in parts)
        {
            var line = new DockPanel { MinHeight = chat ? 30 : 36 };
            var usd = SummaryText(UsdAmount(part.Amount), bold: true);
            usd.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(usd, Dock.Right);
            line.Children.Add(usd);
            var dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 7, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, part.Color);
            line.Children.Add(dot);
            line.Children.Add(SummaryText(part.Label, muted: true));
            body.Children.Add(line);
        }
        return body;
    }
}

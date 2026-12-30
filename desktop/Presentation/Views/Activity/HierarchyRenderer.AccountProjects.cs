using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using System.Windows.Automation;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Shared;
using QuotaLab.Modules.Analytics;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static FrameworkElement DirectoryTotal(ActivityAllocationData allocation, JsonElement window,
        ChatBlockSelection period, JsonElement accountUsage,
        ActivityFeed feed)
    {
        var project = feed.Chats;
        var filtered = feed.State.SelectedSkill is not null;
        var entries = feed.Rows.Select(r => r.Entry).ToArray();
        var measured = !filtered && (project || entries.Length == 0) ? allocation.Usage
            : entries.Any(e => e.Measured.HasValue) ? entries.Sum(e => e.Measured) : null;
        var estimated = project && !filtered ? allocation.Estimated ?? 0 : entries.Sum(e => e.Estimated);
        var caption = filtered ? "Total filtrado" : project ? "Total del proyecto"
            : entries.Length == 0 ? "Uso de la cuenta" : "Total de proyectos";
        var amount = ActivityPeriod.FormatTotal(measured, estimated);
        var missing = !measured.HasValue && estimated <= 0;
        var label = missing ? "Sin medición" : estimated > 0 ? "Incluye estimaciones"
            : entries.Any(e => e.Reading != ActivityReading.Complete) ? "Medición parcial" : "Medido";
        var attributed = measured.GetValueOrDefault() + estimated;
        var accountView = !project && !filtered && allocation.Account.HasValue;
        var display = accountView ? Percent(allocation.Account) : missing ? "Sin medición" : amount;
        var total = accountView ? allocation.Account!.Value : attributed;
        var partial = !project && !filtered && window.Number("partialPp") is { } recorded
            ? recorded : entries.Sum(e => e.Partial);
        var others = (project || filtered) && !missing && allocation.Account is { } value
            ? value - attributed : 0;
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        void Center(string text, double size, bool muted = false, bool bold = false)
        {
            var line = AccountText(text, bold, muted);
            line.FontSize = size;
            line.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(line);
        }
        Center(feed.Weekly ? "Cuota semanal" : "Cuota de 5 h", 16, bold: true);
        var button = ActivityLink(null, project ? "Ver mediciones del proyecto" : "Ver mediciones de la cuenta", ShowDetail, muted: true);
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Padding = new Thickness(3, 4, 3, 4);
        var chart = feed.Measurement.Dial(button);
        chart.Margin = new Thickness(0, 13, 0, 11);
        panel.Children.Add(chart);
        var slices = new List<MeasurementItem>();
        var breakdown = QuotaBreakdown.FromTotals(entries.Sum(e => e.Measured), partial, entries.Sum(e => e.Estimated));
        var benchmarks = accountView ? allocation.Benchmarks : 0;
        var remaining = total - breakdown.Total - benchmarks;
        var mismatch = remaining <= -.005;
        var scope = filtered ? "Total filtrado" : project ? "Todo el proyecto" : accountView ? "Toda la cuenta" : "Todos los proyectos";
        var description = missing && !accountView ? "en el período" : accountView ? "utilizado" : project ? "en el proyecto" : "en proyectos";
        // Never rescale the slices to fill the circle, or show a reconciled split that we don't have.
        if (mismatch)
        {
            breakdown = default;
            scope = "El reparto supera el total registrado.";
        }
        else
        {
            foreach (var row in feed.Rows)
            {
                var item = row.Entry;
                slices.Add(new(item.Title, TotalCaption(item), project ? "en el chat" : "en el proyecto", item.Breakdown, row.Color));
            }
            if (benchmarks > 0)
                slices.Add(new("Benchmarks", Percent(benchmarks), "en pruebas", new(0, 0, 0, 0, benchmarks), Ui.Theme("TextMuted")));
            if (remaining >= 0.005)
                slices.Add(new("Sin asignar", Percent(remaining), "sin asignar", new(0, 0, 0, remaining), Ui.Theme("ControlBorder")));
            breakdown = breakdown with { Unassigned = remaining >= .005 ? remaining : 0, Benchmarks = benchmarks };
        }
        feed.Measurement.Set(new(scope, display, description, breakdown), slices,
            mismatch ? total : accountView || missing ? null : allocation.Account);
        if (allocation.Account is >= 0 and <= 100)
            Center(ActivityPeriod.BalanceLabel(allocation.Account, period.IsCurrent), 14.5, bold: true);
        if (accountView)
        {
            var end = period.IsCurrent ? window.Date("resetsAt") ?? period.End : period.End;
            if (end is { } date)
            {
                var stamp = date.ToLocalTime().ToString(feed.Weekly ? "d MMM" : "d MMM · HH:mm", Locale).TrimEnd('.');
                Center((period.IsCurrent ? "Reinicia el " : "Cerró el ") + stamp, 13, muted: true);
            }
        }
        else
        {
            var count = entries.Sum(e => e.Prompts);
            Center($"{CountLabel(count, "prompt")}  ·  {CountLabel(entries.Length, project ? "chat" : "proyecto")}", 13, muted: true);
        }

        void ShowDetail(Button source)
        {
            var detail = new ActivityDetail();
            // The ring already shows the active scope. Only add a subtotal when it differs.
            if (accountView && entries.Length > 0 && !missing && Math.Abs(total - attributed) >= .005)
                detail.Usage(caption, measured, estimated, partial);
            else
                detail.Attribution(measured, estimated, entries.Length == 0 ? 0 : partial);
            var count = entries.Sum(e => e.Prompts);
            if (count > 0)
            {
                var complete = entries.Sum(e => e.Complete);
                var estimatedCount = entries.Sum(e => e.Moments.Count(m => m.Quota.Estimated > 0));
                var coverage = $"{Number(complete)} de {CountLabel(count, "prompt")} con medición completa";
                if (estimatedCount > 0) coverage += $" · {CountLabel(estimatedCount, "estimado")}";
                detail.Note(coverage);
            }
            else if (estimated <= 0 && allocation.Account.HasValue)
                detail.Note("No hay prompts registrados en esta selección.");
            if (allocation.Account is { } account)
            {
                if (!accountView && (missing || Math.Abs(account - attributed) >= .005))
                    detail.Metric("Uso de la cuenta", Percent(account));
                if (others >= 0.005)
                    detail.Metric("Resto del uso", estimated > 0 ? QuotaEstimate.Format(others) : Percent(others));
                if (!project && !filtered)
                {
                    if (allocation.Benchmarks > 0) detail.Metric("Benchmarks", Percent(allocation.Benchmarks));
                    if (allocation.RemainingAfterEstimates > 0)
                        detail.Metric("Sin asignar", Percent(allocation.RemainingAfterEstimates));
                }
                if (!allocation.Reconciles)
                    detail.Note("Las mediciones por proyecto no coinciden con el total de la cuenta.");
                else if (!project && !filtered && estimated - allocation.EstimatedAccount >= 0.005)
                    detail.Note("La estimación supera el consumo sin atribuir de la cuenta.");
                if (!project && !filtered && allocation.RemainingAfterEstimates > 0)
                {
                    detail.Note(QuotaEvidence.Describe(window, allocation.RemainingAfterEstimates, allocation.Benchmarks));
                    if (period.Minutes == 10080) detail.Note(RemoteUsageNoteForPeriod(accountUsage, period.Start, period.End));
                }
            }
            else detail.Note("Sin lectura de la cuenta para este período.");
            detail.Show(source, "Cómo se calculó", 320);
        }
        var help = $"{caption} · {amount} · {label}";
        if (allocation.Account is { } used)
            help += $" · Uso de la cuenta · {Percent(used)} · {(period.IsCurrent ? "Disponible" : "Sin usar")} · {Percent(allocation.Balance)}";
        if (others >= 0.005) help += $" · Otros usos · {Percent(others)}";
        AutomationProperties.SetHelpText(button, help);
        return panel;
    }

    private static string? RemoteUsageNoteForPeriod(JsonElement accountUsage, DateTimeOffset? start, DateTimeOffset? end)
    {
        if (accountUsage.ValueKind != JsonValueKind.Object || start is null || end is null) return null;
        var fromDate = start.Value.ToUniversalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var toDate = end.Value.ToUniversalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        long serverTokens = 0, remoteTokens = 0;
        foreach (var bucket in accountUsage.Rows("dailyBuckets"))
        {
            var date = bucket.Text("date");
            if (string.IsNullOrEmpty(date) || string.CompareOrdinal(date, fromDate) < 0 || string.CompareOrdinal(date, toDate) > 0)
                continue;
            serverTokens += bucket.Count("serverTokens") ?? 0;
            remoteTokens += bucket.Count("remoteTokens") ?? 0;
        }
        if (serverTokens <= 0 || remoteTokens <= 0) return null;
        var sharePct = remoteTokens * 100.0 / serverTokens;
        if (sharePct < 5.0) return null;
        return $"El historial oficial de Codex registra además ~{ShortNumber(remoteTokens)} tokens ({sharePct:0.#} %) fuera de esta PC en esta semana (Codex Web, otros dispositivos o Workspace).";
    }
}

using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Benchmarks.Domain;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static void RenderAccountBudget(StackPanel body, ActivityAllocationData allocation, JsonElement window,
        WindowBenchmarkSummary benchmarks, ChatBlockSelection period, JsonElement accountUsage)
    {
        FrameworkElement? budget = null;
        void Breakdown() => ActivityAllocation.ShowPopup(budget!, "Consumo de la cuenta", () =>
        {
            var content = new StackPanel();
            void Note(string message)
            {
                var note = AccountText(message, muted: true);
                note.TextWrapping = TextWrapping.Wrap;
                note.Margin = new Thickness(0, 6, 0, 4);
                content.Children.Add(note);
            }
            if (allocation.Account is { } total) content.Children.Add(AccountText($"{Percent(total)} usado", bold: true));
            if (!allocation.Reconciles)
                Note("Las mediciones por proyecto no coinciden con el total de la cuenta.");
            else if (allocation.EstimatedAccount > 0)
                Note($"Se estimó el reparto de {Percent(allocation.EstimatedAccount)} entre prompts simultáneos. Esa parte ya está incluida en el uso de la cuenta.");
            var remoteHint = period.Minutes == 10080 && allocation.RemainingAfterEstimates > 0
                ? RemoteUsageNoteForPeriod(accountUsage, period.Start, period.End) : null;
            if (remoteHint is not null) Note(remoteHint);
            if (window.Number("exactPp").HasValue)
                content.Children.Add(QuotaBreakdown(window, allocation, benchmarks));
            return content;
        });
        budget = AccountBudget(allocation, period.IsCurrent, Breakdown);
        body.Children.Add(budget);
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

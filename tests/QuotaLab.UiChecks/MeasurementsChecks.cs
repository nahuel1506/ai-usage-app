using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Core.Formatting;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Charts;
using QuotaLab.Presentation.Views.Activity;

internal static class MeasurementsChecks
{
    internal static void Run()
    {
        CheckProjectTotals();
        CheckQuotaSamples();
        CheckPools();
        CheckHistoricalPools();
    }

    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    private static void CheckProjectTotals()
    {
        var week = Json("""
            {"hasOfficialWeek":false,"directProjects":[{"projectReference":"p1","dropWeek":0},
              {"projectReference":"p2","dropWeek":null},{"projectReference":"p3","dropWeek":2}],
             "weeklyProjects":[{"projectReference":"p3","dropWeek":80}]}
            """);
        if (HierarchyRenderer.MeasuredUsage(HierarchyRenderer.WindowProjects(week, true, "p1"), true) != 0 ||
            HierarchyRenderer.MeasuredUsage(HierarchyRenderer.WindowProjects(week, true, "p2"), true) != null ||
            HierarchyRenderer.MeasuredUsage(HierarchyRenderer.WindowProjects(week, true, "p3"), true) != 2)
            throw new Exception("El consumo del proyecto mezcló ventanas o inventó una lectura.");
        SessionOption Chat(string id, string project, int hour) =>
            new(id, id, DateTimeOffset.UnixEpoch.AddHours(hour), false, project, false);
        var rows = new ObservableCollection<ExplorerRow>();
        SessionOption[] chats = [Chat("a", "p1", 3), Chat("b", "p2", 6), Chat("c", "p2", 1), Chat("d", "p2", 7)];
        void Render(string search) => ActivityScopeTreeRenderer.Render(rows, [new("p2", "Casas")], chats,
            "p2", "b", ["p1", "p2"], search, ["s/c"], "s/");
        Render("");
        if (!rows.Select(r => r.Reference).SequenceEqual(["*", "p2", "c", "d", "b", "p1", "a"]) ||
            rows.Single(r => r.Active).Reference != "b" || rows.Any(r => r.Caption.Contains('%')))
            throw new Exception("El árbol debe ordenar por actividad, conservar los fijados y mostrar solo antigüedad.");
        Render("casas");
        if (rows.Count(r => r.IsChat) != 3) throw new Exception("Buscar un proyecto debe revelar sus chats.");
        ActivityScopeTreeRenderer.Render(rows, [new("*", "Todos"), new("p3", "Nuevo")], [],
            "*", "*", [], "", [], "s/");
        if (!rows.Select(r => r.Reference).SequenceEqual(["*", "p3"]))
            throw new Exception("El catálogo debe mostrar también los proyectos sin chats.");
    }

    private static void CheckPools()
    {
        var data = Json("""
            {"turns":[{"reference":"g","kind":"question","configuredModels":["Claude"],"quotaPools":["gemini"]},
                 {"reference":"c","kind":"question","configuredModels":["GPT"],"quota":[{"pool":"claude_gpt","status":"unavailable"}]},
                 {"reference":"u","quotaPools":[],"configuredModels":["Gemini"]},
                 {"reference":"ambiguous","quota":[{"pool":"gemini"},{"pool":"claude_gpt"}],"tokensObserved":300},
                 {"reference":"m","quotaPools":["gemini","claude_gpt"],"byPool":{
                      "gemini":{"reference":"m","tokensObserved":10},"claude_gpt":{"reference":"m","tokensObserved":90}}}]}
            """);
        foreach (var pool in new[] { "gemini", "claude_gpt" })
        {
            var gemini = pool == "gemini";
            var rows = ChatPromptRows.Build(data.Rows("turns"), pool, true, default, null, null);
            if (AccountModelUsage.Group(rows).Single().Model != (gemini ? "Claude" : "GPT"))
                throw new InvalidOperationException("El desglose del chat debe respetar el grupo incluso si el modelo sugiere otro.");
            var turns = data.Rows("turns").Select(t => InteractionAnalyticsService.TurnForPool(t, pool))
                .Where(t => t.ValueKind == JsonValueKind.Object).ToArray();
            if (turns.Length != 2 || turns[0].Text("reference") != (gemini ? "g" : "c") ||
                turns[1].Count("tokensObserved") != (gemini ? 10 : 90))
                throw new InvalidOperationException("El filtro de prompts mezcló llamadas de distintos grupos.");
        }
    }

    private static void CheckHistoricalPools()
    {
        var state = new ProviderState(ProviderKind.Antigravity)
        {
            LatestSample = new QuotaSample(DateTimeOffset.UtcNow, Json("""
                {"quota":{"windows":[{"pool":"gemini","minutes":300,"usedPercent":15}]}}
                """), false, ProviderKind.Antigravity)
        };
        var history = Json("""
            {"turns":[{"quotaPools":["claude_gpt"]},{"quotaPools":["gemini"]}],
             "sessionQuotaHistory":{"blocks":[{"pool":"gemini"}],"weeks":[{"pool":"claude_gpt"}]}}
            """);
        var global = MainWindow.ActiveAggregatePool(state, "claude_gpt");
        var single = ChatPoolOptions.FromTurns(history.Rows("turns").Take(1));
        var mixed = ChatPoolOptions.FromTurns(history.Rows("turns"));
        if (global != "gemini" || single.Both || single.Resolve("gemini", global) != "claude_gpt" ||
            !mixed.Both || mixed.Resolve(null, global) != "gemini" || mixed.Resolve("claude_gpt", global) != "claude_gpt" ||
            mixed.Resolve("gemini", null) != "gemini" || mixed.Resolve(null, null) != "gemini")
            throw new InvalidOperationException("La última lectura dejó inaccesible un grupo histórico o invalidó el resumen.");
        var historical = InteractionAnalyticsService.ChatWindows(history, "claude_gpt", state.QuotaFor("claude_gpt"));
        if (!historical.WeeklyOnly || InteractionAnalyticsService.ChatWindows(history, "gemini", state.QuotaFor("gemini")).HasWeekly)
            throw new InvalidOperationException("Las ventanas históricas se mezclaron entre grupos.");
        var chat = new ActivitySingleChatView();
        chat.SetHistory(false, false, "Sin lecturas");
        if (chat.HistoryButton.Visibility != Visibility.Collapsed || chat.HistoryHeading.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Un chat sin períodos debe explicar que no hay lecturas.");
        chat.SetHistory(true, false, "");
        if (chat.HistoryButton.Visibility != Visibility.Visible || chat.HistoryHeading.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("El chat no recuperó los controles de períodos.");
    }

    private static void CheckQuotaSamples()
    {
        var measured = new PromptQuotaCell(0, ActivityReading.Complete, "");
        var row = ChatPromptRows.Build([Json("""{"kind":"question","reference":"t"}""")], null, true, default, null, null).Single();
        PromptQuotaCell[] samples = [
            measured, measured, measured with { Value = 9 },
            measured with { Reading = ActivityReading.Shared, Value = 8 }, measured with { CrossedReset = true, Value = 12 },
            measured with { Reading = ActivityReading.Partial, Value = 4 }, measured with { Value = null },
        ];
        if (samples[0].Attributed != 0 || samples[3].Attributed.HasValue || samples[4].Attributed.HasValue ||
            !samples[5].Partial || samples[5].Attributed != 4 || samples[6].Complete)
            throw new InvalidOperationException("La atribución del prompt confundió una cuota parcial, compartida o ausente.");
        var models = AccountModelUsage.Group(samples.Select((cell, i) => row with
            { WeeklyQuota = cell, Effort = "Alto", DurationMs = i == 0 ? 0 : i == 1 ? 3000 : null })
            .Append(row with { Effort = "Medio", WeeklyQuota = measured with { Value = 5 } }));
        if (models.Length != 2 || models[0] is not { Prompts: 7, Timed: 2, MeanDurationMs: 1500 } ||
            models[1].Quota.Median != 5 || models[1].MeanDurationMs.HasValue ||
            models[0].Quota != new PromptQuotaSummary(0, 3, 1))
            throw new InvalidOperationException("La estadística incluyó una baja sin aislar o descartó un cero real.");
    }
}

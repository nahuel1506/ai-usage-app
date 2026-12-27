using System.Text.Json;
using System.Windows.Media;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab;

public partial class MainWindow
{
    private void RenderPromptTimeline(JsonElement turn, bool hasDetails, string? pool, QuotaAvailability quota, PromptSkill[] skills)
    {
        var modal = PromptDetailModal;
        modal.ExecutionTimeline.Visibility = VisibleWhen(hasDetails);
        if (!hasDetails)
        {
            modal.TimelineRows.ItemsSource = null;
            return;
        }

        var events = new List<(DateTimeOffset At, string Label, string Color, string Icon, string? Skill)>();
        void Add(DateTimeOffset? at, string text, string color, string icon, string? skill = null)
        {
            if (at.HasValue) events.Add((at.Value, text, color, icon, skill));
        }

        void Reading(JsonElement point, string window, string icon)
        {
            if (ChatPromptRows.AvailableReading(point) is { } available)
                Add(point.Date("at"), $"{window} · {available} disponible", "AccentSecondary", icon);
        }

        var messages = turn.Rows("messages").ToArray();
        if (messages.Length == 0)
            Add(turn.Date("sentAt") ?? turn.Date("startedAt"), turn.Text("kind") == "question" ? "Prompt enviado" : "Inicio automático", "AccentPrimary", "IconChatGeo");
        for (var i = 0; i < messages.Length; i++)
            Add(messages[i].Date("sentAt"), i == 0 ? "Prompt enviado" : $"Mensaje adicional {i}", "AccentPrimary", "IconChatGeo");

        foreach (var skill in skills)
        {
            var (origin, color) = PromptSkillList.Origin(skill.Origin);
            Add(skill.At, $"Skill · {skill.Name} · {origin}", color, "IconBoltGeo", skill.Name);
        }
        foreach (var actor in turn.Rows("activity").Where(actor => actor.Text("kind") == "subagent"))
            Add(actor.Date("firstAt"), $"Primera llamada de {actor.Text("label")}", "AccentPurple", "IconCommunityGeo");
        var requests = turn.Rows("requests").ToArray();
        foreach (var request in requests)
            Add(request.Date("at"), $"{request.Text("actor") ?? "Llamada"} · {ModelLabel(request.Text("model") ?? "Sin identificar")}", "TextMuted", "IconPromptGeo");
        var tools = turn.Rows("toolCalls").ToArray();
        foreach (var tool in tools)
            Add(tool.Date("at"), tool.Text("actor") is { Length: > 0 } actor
                ? $"{tool.Text("name")} · {actor}" : tool.Text("name") ?? "Herramienta", "AccentAmber", "IconSettingsGeo");

        foreach (var window in turn.Rows("quota"))
        {
            if (!InteractionAnalyticsService.MatchesPool(window, pool)) continue;
            var minutes = window.Count("minutes");
            if (!(minutes == 300 && quota.HasFiveHours || minutes == 10080 && quota.HasWeekly)) continue;
            var label = minutes == 300 ? "5 h" : "Semanal";
            var icon = minutes == 300 ? "IconClockGeo" : "IconCalendarGeo";
            Reading(window.Get("before"), label, icon);
            Reading(window.Get("after"), label, icon);
        }
        var (outcome, tone, mark) = turn.Text("status") switch
        {
            "aborted" => ("Turno interrumpido", "AccentAmber", "IconFailureGeo"),
            "error" => ("Turno con error", "AccentDanger", "IconFailureGeo"),
            "completed" => ("Fin del turno", "AccentSuccess", "IconCheckGeo"),
            _ => ("Fin del turno", "TextMuted", "IconClockGeo"),
        };
        Add(turn.Date("endedAt"), outcome, tone, mark);

        var notes = new List<string>();
        if (Current.SelectedChatBlock is not null)
            notes.Add("Actividad del turno completo");
        if (turn.Count("observedRequests") is { } calls && calls > requests.Length)
            notes.Add($"Llamadas registradas · {Number(requests.Length)} de {Number(calls)}");
        if (turn.Count("observedTools") is { } totalTools && totalTools > tools.Length)
            notes.Add($"Invocaciones registradas · {Number(tools.Length)} de {Number(totalTools)}");
        modal.TimelineCoverage.Text = string.Join(" · ", notes);
        modal.TimelineCoverage.Visibility = VisibleWhen(notes.Count > 0);
        modal.ExecutionTimeline.Header = "Cronología";
        modal.ExecutionTimeline.ToolTip = $"{Number(events.Count)} eventos del turno";
        modal.ExecutionTimeline.Visibility = VisibleWhen(events.Count > 0);
        var includeDay = events.Select(e => e.At.LocalDateTime.Date).Distinct().Skip(1).Any();
        modal.TimelineRows.ItemsSource = events.OrderBy(e => e.At).Select(e => new
        {
            Time = includeDay ? e.At.ToLocalTime().ToString("dd/MM HH:mm:ss", Locale) : ClockTime(e.At),
            Event = e.Label,
            e.Skill,
            Icon = (Geometry)modal.FindResource(e.Icon),
            Marker = Ui.Theme(e.Color),
        }).ToArray();
    }
}

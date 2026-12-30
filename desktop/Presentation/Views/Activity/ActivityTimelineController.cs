using System.Windows;
using System.Windows.Automation;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Views.Overview;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal sealed record TimelineChatRow(string Session, string Title, string Project, string Amount, string Caption,
    bool Available, string Hint)
{
    public string AccessibleName => $"Abrir chat · {Title} · {Project} · {Amount} {Caption}".TrimEnd();
}

internal sealed record TimelinePromptRow(string Session, string Key, string Preview, string Context, string Stamp,
    string? Model, string? Effort, string Duration,
    string Amount, string Method, bool Estimated, bool Available, string Hint)
{
    public string AccessibleName => "Abrir prompt · " + Preview;
}

internal sealed class ActivityTimelineController
{
    internal ActivityTimelineView View { get; } = new();
    private readonly PaginatorState chats = new(5), prompts = new(6);
    private ChatTimeline timeline = null!;
    private HierarchySelectionState selection = null!;
    private readonly Dictionary<string, SessionOption> available = new(StringComparer.Ordinal);
    private int selected;

    internal ActivityTimelineController()
    {
        View.TimelinePlot.Pick = Pick;
        View.NextSpan.Click += (_, _) => Pick(selected + 1);
        View.PreviousSpan.Click += (_, _) => Pick(selected - 1);
        View.ZoomSpan.Click += (_, _) =>
        {
            selection.ZoomSpan = !selection.ZoomSpan;
            Draw();
        };
    }

    internal void Show(ChatTimeline data, HierarchySelectionState state, SessionOption[] sessions, DateTimeOffset? reset,
        string? resetRange = null)
    {
        var refresh = selection == state && state.SelectedSpan.HasValue;
        timeline = data;
        selection = state;
        available.Clear();
        foreach (var session in sessions) available[session.Reference] = session;
        var week = data.Weekly;
        var points = data.Points;
        View.QuotaName.Text = week ? "Semana" : "Cuota 5 h";
        View.Balance.Text = points.Length > 0 ? Percent(points[^1].Value) : "—";
        View.AsOf.Text = points.Length > 0 ? "Última lectura · " + Stamp(points[^1].At) : "Sin lecturas";
        View.AsOf.ToolTip = points.Length > 0 ? LocalTime(points[^1].At) : null;
        View.AsOf.Visibility = points.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        View.Reset.Text = resetRange ?? (reset is not { } at ? "" : at <= DateTimeOffset.UtcNow ? "Reinicio · " + Stamp(at)
            : !week && at.LocalDateTime.Date == DateTime.Today ? $"Reinicia a las {at.ToLocalTime():HH:mm}"
            : $"Reinicia el {at.ToLocalTime():dd/MM} · {at.ToLocalTime():HH:mm}");
        View.Guide.Text = (points.Length, data.Chats.Length) switch
        {
            (0, 0) => "Sin lecturas de saldo ni prompts en este período.",
            (0, _) => "Sin historial de saldo para este período. Elegí una barra para ver los prompts.",
            (_, 0) => "Sin prompts registrados en este período.",
            _ when data.Spans.Any(s => s.IsDrop) => "Elegí una caída del saldo para ver qué chats estaban activos.",
            _ => "Sin caídas entre lecturas comparables. Elegí una barra para ver los prompts."
        };
        View.ChartArea.Visibility = points.Length > 0 || data.Chats.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        View.QuotaName.Visibility = View.ChatHeading.Visibility = data.Chats.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var initial = data.InitialSpan(state.SelectedSpan);
        if (!refresh || initial != selected)
        {
            chats.Reset();
            prompts.Reset();
            RevealActiveChat(initial);
        }
        selected = initial;
        Draw();
    }

    private void RevealActiveChat(int index)
    {
        if (index < 0) return;
        var span = timeline.Spans[index];
        var first = Array.FindIndex(timeline.Chats, chat => chat.Turns.Any(span.Contains));
        if (first >= 0) chats.Page = first / chats.PageSize;
    }

    private void Pick(int index)
    {
        if (index < 0 || index >= timeline.Spans.Length || index == selected) return;
        selected = index;
        RevealActiveChat(index);
        prompts.Reset();
        Draw();
    }

    private void Draw()
    {
        var view = View;
        var (rows, _) = chats.Slice(timeline.Chats);
        view.ChatPages.Children.Clear();
        HierarchyRenderer.AddPageButtons(view.ChatPages, "chats", chats, timeline.Chats.Length, Draw);
        view.ZoomSpan.Visibility = selected >= 0 && timeline.End - timeline.Start > TimeSpan.FromMinutes(15) &&
            (timeline.Spans[selected].End - timeline.Spans[selected].Start) < (timeline.End - timeline.Start) / 5
                ? Visibility.Visible : Visibility.Collapsed;
        view.ZoomSpan.Content = selection.ZoomSpan ? "Ver período completo" : "Acercar al tramo";
        view.TimelinePlot.Show(timeline, rows, selected, selection.ZoomSpan);
        view.ChatRows.ItemsSource = rows.Select(chat =>
        {
            bool canOpen = available.TryGetValue(chat.Session, out var session);
            var amount = RecentChatAmount.For(chat.Source, timeline.Weekly, prompt: false, partialHistory: session?.Partial == true);
            var hint = $"{chat.Title} · {chat.Project}\nCuota del período · {amount.Description}";
            if (!canOpen) hint += "\nEste chat no figura en el historial local.";
            return new TimelineChatRow(chat.Session, chat.Title, chat.Project,
                amount.Numeric ? amount.Text : "—", amount.Caption, canOpen, hint);
        }).ToArray();
        view.Selection.Visibility = selected < 0 ? Visibility.Collapsed : Visibility.Visible;
        view.PromptPages.Children.Clear();
        var balance = $"Saldo de la cuenta · {view.Balance.Text} · {view.AsOf.Text}";
        if (selected < 0)
        {
            view.PromptRows.ItemsSource = null;
            AutomationProperties.SetName(view.TimelinePlot, balance);
            return;
        }
        var span = timeline.Spans[selected];
        selection.SelectedSpan = (span.Start, span.End);
        bool first = selected == 0, last = selected == timeline.Spans.Length - 1;
        if (first && view.PreviousSpan.IsKeyboardFocused || last && view.NextSpan.IsKeyboardFocused)
            view.TimelinePlot.Focus();
        view.PreviousSpan.IsEnabled = !first;
        view.NextSpan.IsEnabled = !last;
        view.Position.Text = $"{Number(selected + 1)} / {Number(timeline.Spans.Length)}";
        view.When.Text = Interval(span.Start, span.End);
        view.Change.Text = span.IsDrop
            ? $"El saldo bajó del {Percent(span.Before)} al {Percent(span.After)}"
            : "Actividad sin caída coincidente";
        AutomationProperties.SetName(view.TimelinePlot, $"{balance} · Tramo {view.Position.Text} · {view.When.Text} · {view.Change.Text}");

        var matching = timeline.Chats.SelectMany(chat => chat.Turns.Where(span.Contains).Select(turn => (chat, turn)))
            .OrderBy(pair => pair.turn.Start).ToArray();
        view.Explanation.Text = matching.Length == 0 ? "Sin prompts registrados en este tramo."
            : span.IsDrop ? "La cuota de cada prompt corresponde al período completo y puede abarcar varias caídas."
            : "Cada cifra muestra la cuota del prompt en el período elegido.";
        var (page, _) = prompts.Slice(matching);
        view.PromptRows.ItemsSource = page.Select(pair => Prompt(pair.chat, pair.turn)).ToArray();
        HierarchyRenderer.AddPageButtons(view.PromptPages, "prompts", prompts, matching.Length, Draw);
    }

    private TimelinePromptRow Prompt(TimelineChat chat, TimelineTurn turn)
    {
        var preview = CleanPromptPreview(turn.Item.Text("preview")).ReplaceLineEndings(" ");
        var model = turn.Item.Text("model");
        var effort = turn.Item.Text("effort");
        var duration = PromptDuration(turn.Item.Count("durationMs"));
        var context = $"{chat.Project}   ·   {chat.Title}";
        var amount = RecentChatAmount.For(turn.Item, timeline.Weekly, prompt: true);
        var stamp = Interval(turn.Start, turn.End);
        bool canOpen = turn.Key.Length != 0 && available.ContainsKey(chat.Session);
        var hint = $"{preview}\n{context} · {ModelLabel(model ?? "—", effort)}\n{stamp} · {amount.Description}";
        if (!canOpen) hint += "\nEste prompt no figura en el historial local.";
        var method = amount.Status switch { "Estimada" => "Estimado", "Medida" => "Medido", _ => amount.Status };
        return new(chat.Session, turn.Key, preview, context, stamp, model, effort, duration, amount.Numeric ? amount.Text : "—",
            method, amount.Estimated, canOpen, hint);
    }

    private string Stamp(DateTimeOffset time) => time.ToLocalTime().ToString(
        timeline.Weekly || time.LocalDateTime.Date != DateTime.Today ? "dd/MM HH:mm" : "HH:mm", Locale);

    private string Interval(DateTimeOffset start, DateTimeOffset end)
    {
        var a = start.ToLocalTime();
        var b = end.ToLocalTime();
        if (start == end) return Stamp(start);
        var day = timeline.Weekly || a.Date != b.Date ? a.ToString("dd/MM ", Locale) : "";
        var clock = end - start < TimeSpan.FromMinutes(1) ? "HH:mm:ss" : "HH:mm";
        return day + a.ToString(clock, Locale) + " – " + (a.Date != b.Date ? b.ToString("dd/MM ", Locale) : "") + b.ToString(clock, Locale);
    }
}

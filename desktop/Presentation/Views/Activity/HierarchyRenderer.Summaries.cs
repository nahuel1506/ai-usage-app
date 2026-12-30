using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    internal static readonly RoutedEvent SkillTrialRequested = EventManager.RegisterRoutedEvent(
        nameof(SkillTrialRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(HierarchyRenderer));

    internal sealed class SkillTrialRequest(string? skill) : RoutedEventArgs(SkillTrialRequested)
    {
        internal string? Skill { get; } = skill;
    }

    internal static FrameworkElement DirectorySummaries(ActivityDirectoryEntry[] entries, bool weekly,
        ActivityDirectoryState state, Func<AccountModelUsage, ModelQuotaHistory?> history,
        SkillHistory skills, Action<string?> selectSkill)
    {
        // Models and prices follow the filter. Skill coverage still describes the full window.
        var moments = entries.SelectMany(entry => entry.Moments);
        var models = AccountModelUsage.Group(moments);
        var project = entries.Any(entry => entry.Source.Get("items").ValueKind == System.Text.Json.JsonValueKind.Array);
        return SummaryLayout(false,
            ModelSummary(models, entries.Sum(e => e.Prompts), weekly, state.Models, history, false),
            SkillSummary(skills, state, selectSkill, project),
            ApiSummary(entries.Select(e => e.Usage), moments.Select(m => (m.Item.Get("apiCost"), m.Model)), false, false));
    }

    internal static FrameworkElement CalendarSummaries(CalendarSkillPrompt[] matches, bool projectView,
        ActivityDirectoryState state, SkillHistory skills, Action<string?> selectSkill)
    {
        var items = matches.SelectMany(prompt => prompt.Items);
        var models = AccountModelUsage.Group(items, weekly: true);
        if (matches.Any(prompt => prompt.Items.Length > 1))
        {
            // Pools have separate calls and prices but share the prompt and its duration.
            var prices = models.ToDictionary(m => (m.Model, m.Effort));
            var distinct = matches.SelectMany(prompt => prompt.Items.DistinctBy(item =>
                AccountModelUsage.Key(item.Text("model"), item.Text("effort"))));
            models = AccountModelUsage.Group(distinct, weekly: true).Select(model =>
            {
                var price = prices[(model.Model, model.Effort)];
                return model with { CostUsd = price.CostUsd, PartialCost = price.PartialCost };
            }).ToArray();
        }
        return SummaryLayout(false,
            ModelSummary(models, matches.Length, true, state.Models, null, false),
            SkillSummary(skills, state, selectSkill, projectView),
            ApiSummary(items.Select(UsageTotals.From), items.Select(item => (item.Get("apiCost"), item.Text("model"))), false, false));
    }

    internal static FrameworkElement ChatSummaries(InteractionRow[] rows, bool weekly, ActivityDirectoryState state,
        Func<AccountModelUsage, ModelQuotaHistory?> history, SkillHistory skills, Action<string?> selectSkill, bool incomplete,
        bool hasQuota = true)
    {
        var models = AccountModelUsage.Group(rows);
        var totals = rows.Select(UsageTotals.From);
        // ApiCost is scoped to this window. Raw may contain calls on the other side of a reset.
        return SummaryLayout(true,
            ModelSummary(models, rows.Length, weekly, state.Models, hasQuota ? history : null, true),
            SkillSummary(skills, state, selectSkill, null),
            ApiSummary(totals, rows.Select(row => (row.ApiCost, (string?)row.Model)), true, incomplete));
    }

    private static Grid SummaryLayout(bool chat, params FrameworkElement[] sections)
    {
        var grid = new Grid();
        foreach (var section in sections)
        {
            var box = new Border { Child = section };
            box.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
            grid.Children.Add(box);
        }

        var lastGutter = -1;
        void Arrange(double width)
        {
            var gutter = chat || width < 840 ? 0 : width < 920 ? 12 : 25;
            if (lastGutter == gutter) return;
            lastGutter = gutter;
            var horizontal = gutter > 0;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var i = 0; i < grid.Children.Count; i++)
            {
                var box = (Border)grid.Children[i];
                if (horizontal) grid.ColumnDefinitions.Add(new ColumnDefinition());
                else grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(box, horizontal ? 0 : i);
                Grid.SetColumn(box, horizontal ? i : 0);
                box.BorderThickness = i == 0 ? new Thickness(0)
                    : horizontal ? new Thickness(1, 0, 0, 0) : new Thickness(0, 1, 0, 0);
                var last = i == grid.Children.Count - 1;
                box.Padding = horizontal
                    ? new Thickness(i == 0 ? 0 : gutter, 0, last ? 0 : gutter, 0)
                    : new Thickness(0, i == 0 ? 0 : 19, 0, last ? 0 : 23);
            }
        }
        Arrange(double.PositiveInfinity);
        if (!chat) grid.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        return grid;
    }

    private static TextBlock SummaryText(string value, bool muted = false, bool bold = false, double? size = null)
    {
        var text = AccountText(value, bold, muted);
        text.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextMuted" : "TextPrimary");
        text.FontSize = size ?? (muted ? 13 : 14);
        return text;
    }

    private static StackPanel SummarySection(string title, string icon, Action<Button> open)
    {
        var row = new DockPanel { MinHeight = 28 };
        var arrow = Ui.Icon("IconChevronRightGeo", "TextMuted", 13, new Thickness(5, 0, 2, 0));
        DockPanel.SetDock(arrow, Dock.Right);
        row.Children.Add(arrow);
        row.Children.Add(Ui.Icon(icon, "TextMuted", 16, new Thickness(0, 0, 9, 0)));
        row.Children.Add(LinkText(title, bold: true, size: 16));
        var button = ActivityLink(row, title, open);
        AutomationProperties.SetHelpText(button, "Abrir el desglose completo");
        return new StackPanel { Children = { button } };
    }

    private static StackPanel ModelSummary(AccountModelUsage[] models, int prompts, bool weekly,
        PaginatorState pager, Func<AccountModelUsage, ModelQuotaHistory?>? history, bool chat)
    {
        const string title = "Modelos y esfuerzo";
        var hasQuota = history != null;
        var scope = hasQuota ? weekly ? "cuota semanal" : "cuota de 5 h" : chat ? "sin lecturas de cuota" : "últimos 30 días";
        var body = SummarySection(title, "IconModelGeo", source =>
        {
            var detail = new ActivityDetail();
            var table = new StackPanel();
            void Draw()
            {
                table.Children.Clear();
                AccountModels(table, models, pager, Draw, hasQuota, hasQuota ? null : scope, weekly, history);
            }
            Draw();
            detail.Add(table);
            if (models.Length == 0) detail.Note("Sin modelos registrados en este período.");
            detail.ShowModal(source, title, 760);
        });
        var context = SummaryText($"{CountLabel(prompts, "prompt")} · {scope}", muted: true);
        context.Margin = new Thickness(0, 7, 0, chat ? 6 : 10);
        body.Children.Add(context);
        if (models.Length == 0) body.Children.Add(SummaryText("Sin modelos registrados", muted: true));
        foreach (var model in models.Take(3))
        {
            var row = new DockPanel { MinHeight = 35 };
            var value = hasQuota ? ActivityPeriod.FormatTotal(model.MeasuredPp, model.Estimated) : CountLabel(model.Prompts, "prompt");
            var amount = LinkText(value, bold: true);
            DockPanel.SetDock(amount, Dock.Right);
            row.Children.Add(amount);
            row.Children.Add(AccountModelName(model));
            var line = new StackPanel { Children = { row } };
            if (!chat && hasQuota && (model.MeasuredPp.HasValue || model.Estimated > 0))
            {
                var offset = Ui.KnownModelMark(model.Model) is null ? 0 : 22;
                var track = new Grid { Height = 5, Margin = new Thickness(offset, 3, 0, 15) };
                var percent = Math.Clamp(model.MeasuredPp.GetValueOrDefault() + model.Estimated, 0, 100);
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(percent, GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - percent, GridUnitType.Star) });
                var background = new Border { CornerRadius = new CornerRadius(3) };
                background.SetResourceReference(Border.BackgroundProperty, "TrackBg");
                Grid.SetColumnSpan(background, 2);
                var fill = new Border { CornerRadius = new CornerRadius(3) };
                fill.SetResourceReference(Border.BackgroundProperty, "AccentPrimary");
                track.Children.Add(background);
                track.Children.Add(fill);
                line.Children.Add(track);
            }
            body.Children.Add(ModelLink(line, model, hasQuota, weekly, history));
        }
        body.Children.Add(EffortLink(null, !hasQuota || weekly));
        return body;
    }

    private static StackPanel SkillSummary(SkillHistory history, ActivityDirectoryState state,
        Action<string?> select, bool? project)
    {
        const string title = "Skills usadas";
        var chat = project is null;
        var selected = state.SelectedSkill;
        var (skills, used, total, _, _, _) = history;
        var body = SummarySection(title, "IconBoltGeo", OpenTable);
        void OpenTable(FrameworkElement source)
        {
            var detail = new ActivityDetail();
            var table = new StackPanel();
            ChatSkills(table, history, state.Skills, selected, OpenSkill, project);
            detail.Add(table);
            detail.ShowModal(source, title, 820);
        }
        void OpenSkill(Button source, SkillUsage skill)
        {
            var layer = ActivityDialogLayer.For(source);
            var fromList = layer.IsOpen;
            void Back()
            {
                if (fromList) layer.Back();
                else
                {
                    layer.Close();
                    // Live activity may have rebuilt the summary under the card.
                    OpenTable(layer.IsAncestorOf(source) ? source : layer);
                }
            }
            void Filter(string name)
            {
                layer.Close();
                select(name);
            }
            SkillCard.Open(layer, source, history, skill, selected, Back, Filter, chat);
        }
        var coverage = used == 0 ? "Sin activaciones en este período" : $"En {Number(used)} de {CountLabel(total, "prompt")}";
        if (!chat || skills.Length == 0)
        {
            var context = SummaryText(coverage, muted: true);
            context.Margin = new Thickness(0, 7, 0, 9);
            body.Children.Add(context);
        }
        void AddTrialLink() => body.Children.Add(BenchmarkAction("IconLabGeo", "Probar una skill", button =>
            button.RaiseEvent(new SkillTrialRequest(selected ?? skills.FirstOrDefault()?.Name))));
        if (skills.Length == 0)
        {
            AddTrialLink();
            return body;
        }
        Grid Row(string name, string manual, string agent, bool header)
        {
            var grid = new Grid { MinHeight = header ? 31 : 35 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            SetCell(grid, header ? SummaryText(name, muted: true) : LinkText(name, bold: true), 0);
            SetCell(grid, SummaryText(manual, muted: header || manual == "—"), 1, true);
            SetCell(grid, SummaryText(agent, muted: header || agent == "—"), 2, true);
            return grid;
        }
        var labels = Row(chat ? coverage : "Skill", "Manual", "Agente", true);
        var header = new Border { Child = labels, BorderThickness = new Thickness(0, 0, 0, chat ? 0 : 1) };
        header.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        body.Children.Add(header);
        static string Count(int count) => count > 0 ? Number(count) : "—";
        foreach (var skill in skills.Take(chat ? 3 : 4))
        {
            var row = Row(skill.Name, Count(skill.Manual), Count(skill.Agent), false);
            body.Children.Add(SkillLink(row, skill, selected, OpenSkill, project));
        }
        var unknown = skills.Sum(s => s.Unknown);
        if (unknown > 0)
            body.Children.Add(SummaryText(CountLabel(unknown, "carga sin origen definido", "cargas sin origen definido"), muted: true));
        AddTrialLink();
        return body;
    }
}

using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static partial class HierarchyRenderer
{
    private static void ChatSkills(StackPanel body, SkillHistory history,
        PaginatorState pager, string? selected, Action<Button, SkillUsage> open, bool? projectView)
    {
        var (skills, used, total, _, _, _) = history;
        body.Children.Clear();
        var directory = projectView.HasValue;
        var entity = projectView == true ? "chat" : "proyecto";
        var (page, _) = pager.Slice(skills);
        var title = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        AddPageButtons(tools, "skills", pager, skills.Length,
            () => ChatSkills(body, history, pager, selected, open, projectView));
        DockPanel.SetDock(tools, Dock.Right);
        title.Children.Add(tools);
        var suffix = directory && selected is not null ? " del período" : "";
        title.Children.Add(AccountText($"En {Number(used)} de {CountLabel(total, "prompt")}{suffix}", muted: true));
        body.Children.Add(title);
        if (skills.Length == 0)
        {
            body.Children.Add(Meta("Sin cargas de skills registradas en este período."));
            return;
        }
        var table = new StackPanel();
        body.Children.Add(table);
        var layout = -1;
        void Draw(double width)
        {
            var next = width < (directory ? 540 : 495) ? 0 : width < (directory ? 690 : 650) ? 1 : 2;
            if (layout == next) return;
            layout = next;
            table.Children.Clear();
            var compact = layout == 0;
            Grid Line()
            {
                var grid = new Grid { MinHeight = 34, Margin = new Thickness(6, 0, 6, 0) };
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = layout == 2 ? new GridLength(1, GridUnitType.Star) : new GridLength(0) });
                foreach (var size in compact ? new[] { 43, 40, 51, 40 }
                    : directory ? new[] { 73, 70, 70, 90, 78 } : new[] { 80, 80, 88, 105 })
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(size) });
                return grid;
            }
            var header = Line();
            SetCell(header, Meta("Skill"), 0);
            SetCell(header, Meta(compact ? "Total" : "Prompts ↓"), 2, true);
            void Label(int column, string text, string color, string hint)
            {
                var caption = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = hint };
                if (!compact)
                    caption.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2),
                        Margin = new Thickness(0, 0, 6, 0), Background = Ui.Theme(color) });
                caption.Children.Add(Meta(text));
                SetCell(header, caption, column, true);
            }
            Label(3, compact ? "Vos" : "Manual", "AccentPrimary", "Pedido explícito con carga registrada.");
            Label(4, "Agente", "AccentSecondary", "Origen inferido al detectar una carga sin pedido explícito.");
            Label(5, compact ? "S/d" : "Sin definir", "TextMuted", "Hay una carga registrada, pero falta información sobre el origen.");
            if (directory && !compact) SetCell(header, Meta(projectView == true ? "Chats" : "Proyectos"), 6, true);
            table.Children.Add(header);
            foreach (var skill in page)
            {
                var line = Line();
                var name = LinkText(skill.Name, bold: true);
                var reach = directory ? CountLabel(skill.Reach, entity) : "";
                if (directory && compact)
                {
                    var description = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
                    description.Children.Add(name);
                    description.Children.Add(Meta(reach));
                    SetCell(line, description, 0);
                }
                else SetCell(line, name, 0);
                if (layout == 2) SetCell(line, SkillBar(skill, skills[0].Total), 1);
                SetCell(line, AccountText(Number(skill.Total), bold: true), 2, true);
                void Count(int value, int column) =>
                    SetCell(line, AccountText(value == 0 ? "—" : Number(value), muted: value == 0), column, true);
                Count(skill.Manual, 3);
                Count(skill.Agent, 4);
                Count(skill.Unknown, 5);
                if (directory && !compact) Count(skill.Reach, 6);
                table.Children.Add(WindowLine(SkillLink(line, skill, selected, open, projectView)));
            }
        }
        Draw(body.ActualWidth);
        table.SizeChanged += (_, e) => { if (e.WidthChanged) Draw(e.NewSize.Width); };
        var note = Meta("Cada skill cuenta una vez por prompt. El origen «Agente» es inferido.");
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(6, 8, 0, 0);
        body.Children.Add(note);
    }

    private static Button SkillLink(FrameworkElement content, SkillUsage skill, string? selected,
        Action<Button, SkillUsage> open, bool? projectView)
    {
        var active = string.Equals(selected, skill.Name, StringComparison.OrdinalIgnoreCase);
        var label = $"Ver ficha de {skill.Name} · {CountLabel(skill.Total, "prompt")}";
        var reach = projectView.HasValue ? $" · {CountLabel(skill.Reach, projectView.Value ? "chat" : "proyecto")}" : "";
        var help = $"Manual {Number(skill.Manual)} · Agente {Number(skill.Agent)} · Sin definir {Number(skill.Unknown)}{reach}";
        var button = ActivityLink(content, label, button => open(button, skill));
        System.Windows.Automation.AutomationProperties.SetHelpText(button, help);
        if (active)
        {
            button.SetResourceReference(Control.BackgroundProperty, "BgSelected");
            button.SetResourceReference(Control.BorderBrushProperty, "AccentPrimary");
            button.BorderThickness = new Thickness(2, 0, 0, 0);
        }
        return button;
    }

    internal static Grid SkillBar(SkillUsage skill, int max)
    {
        var bar = new Grid { Height = 7, Margin = new Thickness(8, 0, 12, 0) };
        void Add(int count, string color)
        {
            if (count == 0) return;
            var segment = new Border { Background = Ui.Theme(color), CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 1, 0) };
            Grid.SetColumn(segment, bar.ColumnDefinitions.Count);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star) });
            bar.Children.Add(segment);
        }
        Add(skill.Manual, "AccentPrimary");
        Add(skill.Agent, "AccentSecondary");
        Add(skill.Unknown, "TextMuted");
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(max - skill.Total, GridUnitType.Star) });
        return bar;
    }
}

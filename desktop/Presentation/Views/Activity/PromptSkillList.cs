using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

public sealed class PromptSkillList : StackPanel
{
    public bool Technical { get; set; }
    internal event Action<string>? SkillRequested;
    private PromptSkill[] shown = [];
    private SkillDocumentView? document;
    private sealed record SkillRow(string Name, Button Toggle, Viewbox Arrow);
    private SkillRow? selected;
    private readonly List<SkillRow> rows = [];

    internal static (string Label, string Color) Origin(string origin) => origin switch
    {
        "manual" => ("Por vos", "AccentPrimary"),
        "agent" => ("Agente", "AccentSecondary"),
        _ => ("Sin definir", "TextMuted")
    };

    private static string Evidence(string evidence) => evidence switch
    {
        "read" => "Lectura de SKILL.md",
        "injected" => "Instrucciones cargadas por el proveedor",
        "invoked" => "Invocación confirmada",
        _ => "Carga registrada"
    };

    internal void Render(PromptSkill[] skills)
    {
        if (shown.SequenceEqual(skills)) return;
        var previous = selected?.Name;
        var previousDocument = document;
        ClearSelection();
        Children.Clear();
        rows.Clear();
        shown = skills;
        var includeDay = skills.Length > 1 && skills[0].At.LocalDateTime.Date != skills[^1].At.LocalDateTime.Date;
        foreach (var skill in skills)
        {
            var row = Row(skill, includeDay);
            rows.Add(row);
            Children.Add(row.Toggle);
            if (previousDocument != null && string.Equals(previous, row.Name, StringComparison.OrdinalIgnoreCase))
                Expand(row, previousDocument);
        }
    }

    private SkillRow Row(PromptSkill skill, bool includeDay)
    {
        var (origin, color) = Origin(skill.Origin);
        var inferred = skill.Origin == "agent";
        var evidence = Evidence(skill.Evidence);
        var at = skill.At.ToLocalTime();
        var clock = new TextBlock
        {
            Text = at.ToString(includeDay ? "dd/MM HH:mm:ss" : "HH:mm:ss", Locale), Style = Ui.FindStyle("Meta"),
            Width = includeDay ? 108 : Technical ? 78 : 62, VerticalAlignment = VerticalAlignment.Center
        };
        var source = new TextBlock
        {
            Text = Technical && inferred ? "Agente (inferido)" : origin,
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
        };
        source.SetResourceReference(TextBlock.ForegroundProperty, color);
        var arrow = Ui.Icon("IconChevronRightGeo", "TextMuted", 13, new Thickness(9, 0, 0, 0));
        DockPanel.SetDock(arrow, Dock.Right);
        DockPanel.SetDock(source, Dock.Right);
        var title = new StackPanel();
        title.Children.Add(new TextBlock { Text = skill.Name, TextWrapping = TextWrapping.Wrap,
            FontSize = Technical ? 13 : 12, FontWeight = Technical ? FontWeights.SemiBold : FontWeights.Normal });
        if (Technical)
            title.Children.Add(new TextBlock { Text = evidence, Style = Ui.FindStyle("Meta"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var line = new DockPanel { Children = { clock, arrow, source, title } };
        if (Technical) line.Children.Insert(1, Ui.Icon("IconBoltGeo", color, 15, new Thickness(0, 0, 9, 0)));
        var button = new Button { Style = Ui.FindStyle("ReadingLink"), Content = line,
            Padding = Technical ? new Thickness(3, 9, 2, 9) : new Thickness(0, 5, 2, 3) };
        AutomationProperties.SetName(button, $"{skill.Name} · {clock.Text} · {source.Text} · {evidence}");
        if (Technical)
        {
            button.SetResourceReference(Control.BorderBrushProperty, "BorderSubtle");
            button.BorderThickness = new Thickness(0, 0, 0, 1);
            button.Click += (_, _) => { if (selected?.Toggle == button) ClearSelection(); else ShowDocument(skill.Name); };
        }
        else button.Click += (_, _) => SkillRequested?.Invoke(skill.Name);
        return new(skill.Name, button, arrow);
    }

    internal void ShowDocument(string name)
    {
        var row = rows.Find(r => name.Equals(r.Name, StringComparison.OrdinalIgnoreCase));
        if (row is null) return;
        if (selected != row)
        {
            ClearSelection();
            var view = new SkillDocumentView { Margin = new Thickness(3, 10, 3, 10), MaxHeight = 280 };
            SkillCard.BindDocument(view, row.Name);
            Expand(row, view);
        }
        row.Toggle.Focus();
        row.Toggle.BringIntoView();
    }

    private void Expand(SkillRow row, SkillDocumentView view)
    {
        selected = row;
        document = view;
        SetOpen(row, true);
        Children.Insert(Children.IndexOf(row.Toggle) + 1, view);
    }

    internal void ClearSelection()
    {
        if (selected is not null) SetOpen(selected, false);
        if (document is not null) Children.Remove(document);
        selected = null;
        document = null;
    }

    private static void SetOpen(SkillRow row, bool open)
    {
        row.Arrow.RenderTransformOrigin = new Point(.5, .5);
        row.Arrow.RenderTransform = open ? new RotateTransform(90) : Transform.Identity;
        AutomationProperties.SetItemStatus(row.Toggle, open ? "Documento abierto" : "");
    }
}

using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Analytics;
using QuotaLab.Modules.Collection;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

internal static class SkillCard
{
    internal static void BindDocument(SkillDocumentView view, string name)
    {
        view.FileLabel.Text = name + "/SKILL.md";
        view.Loaded += ReadInstalled;
        async void ReadInstalled(object sender, RoutedEventArgs args)
        {
            view.Loaded -= ReadInstalled;
            var options = await Task.Run(() => InstalledSkill.Find(name));
            view.ShowDocuments(options.Select(s => (s.Source, s.Description, s.Content)).ToArray());
        }
    }

    internal static void Open(ActivityDialogLayer layer, Button source, SkillHistory history, SkillUsage skill,
        string? selected, Action back, Action filter, bool chat)
    {
        var view = new SkillCardView();
        var active = skill.Name.Equals(selected, StringComparison.OrdinalIgnoreCase);
        view.Configure(skill.Name, history.Scope, history.Period, active, back, layer.Close, filter, chat);
        BindDocument(view.DocumentBody, skill.Name);
        view.AddCount(CountLabel(skill.Total, "prompt"));
        view.AddCount(CountLabel(skill.Manual, "manual", "manuales"), "AccentPrimary");
        view.AddCount($"{Number(skill.Agent)} del agente", "AccentSecondary");
        if (skill.Unknown > 0) view.AddCount($"{Number(skill.Unknown)} sin definir", "TextMuted");
        var bar = HierarchyRenderer.SkillBar(skill, skill.Total);
        bar.Margin = new Thickness(0);
        bar.Height = 6;
        view.Distribution.Content = bar;
        var prompts = history.For(skill.Name);
        var pager = new PaginatorState(8);
        void Draw()
        {
            var (page, _) = pager.Slice(prompts);
            view.Pager.Children.Clear();
            HierarchyRenderer.AddPageButtons(view.Pager, "prompts de la skill", pager, prompts.Length, Draw);
            view.ShowPage(page);
        }

        layer.Open(source, skill.Name, 588, view);
        Draw();
    }
}

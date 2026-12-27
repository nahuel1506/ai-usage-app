using System.IO;
using System.Windows;
using System.Windows.Controls;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Benchmarks;

public partial class BenchmarkSkillsPanel : UserControl
{
    internal BenchmarkSkillsPanel() => InitializeComponent();

    internal void Update(string[]? paths, bool compare, bool hasSelection)
    {
        bool editing = paths is { Length: > 0 };
        Plus.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        ActionLabel.Text = editing ? "Editar" : "Elegir";
        ChooseSkills.Visibility = paths == null ? Visibility.Collapsed : Visibility.Visible;
        ChooseSkills.IsEnabled = hasSelection && paths != null;
        Summary.Text = paths switch
        {
            null => "Hay combinaciones distintas. Abrí «Personalizar por modelo» para editarlas.",
            [] => "Sin skills",
            _ => ShortList(paths.Select(SkillName).ToArray()) + (compare ? " · También sin skills" : ""),
        };
    }

    private static string SkillName(string path) => Path.GetFileName(path).Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)
        ? Path.GetFileName(Path.GetDirectoryName(path)) ?? path : Path.GetFileNameWithoutExtension(path);
}

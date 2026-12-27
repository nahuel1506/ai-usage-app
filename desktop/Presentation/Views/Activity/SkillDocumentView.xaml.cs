using System.Windows;
using System.Windows.Controls;

namespace QuotaLab.Presentation.Views.Activity;

// Each instance belongs to a single skill. A late read can only update its own document.
public partial class SkillDocumentView : UserControl
{
    public SkillDocumentView() => InitializeComponent();

    internal event Action<string?>? DescriptionChanged;

    internal void ShowDocuments((string Source, string? Description, string Content)[] options)
    {
        void Choose(int index)
        {
            if (index < 0 || index >= options.Length) return;
            var option = options[index];
            Markdown.Text = option.Content;
            Markdown.CaretIndex = 0;
            Markdown.ScrollToHome();
            Markdown.Visibility = Visibility.Visible;
            FileStatus.Visibility = Visibility.Collapsed;
            DescriptionChanged?.Invoke(option.Description);
        }

        if (options.Length == 1) Choose(0);
        else if (options.Length == 0)
            FileStatus.Text = "No se pudo leer el SKILL.md instalado. La actividad registrada sigue disponible.";
        else
        {
            Sources.Visibility = Visibility.Visible;
            Sources.ItemsSource = options.Select(o => o.Source).ToArray();
            FileStatus.Text = "Hay varias versiones instaladas. Elegí una para leerla.";
            Sources.SelectionChanged += (_, _) => Choose(Sources.SelectedIndex);
        }
    }
}

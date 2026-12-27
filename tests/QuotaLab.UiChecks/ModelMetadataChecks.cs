using System.Windows;
using System.Windows.Controls;
using QuotaLab.Presentation.Shared;
using Path = System.Windows.Shapes.Path;

internal static class ModelMetadataChecks
{
    internal static void Run()
    {
        var view = new ModelMetadata { Effort = "high", Duration = "3 min 45 s" };
        foreach (var (model, key) in new[] { ("gpt-6.3-astra", "OpenAiModelMark"), ("Gemini 4 Neon", "GeminiModelMark"),
                    ("Claude Sonnet", "ClaudeModelMark"), ("Modelo local", ""), ("Claude Sonnet, Gemini", "") })
        {
            view.Model = model;
            Program.Layout(view, 390, 32);
            var logo = Program.Descendants<Image>(view).SingleOrDefault();
            if (key.Length == 0 ? logo is not null : logo?.Source != view.FindResource(key))
                throw new Exception("Una fila reutilizada no debe mostrar la marca de otro modelo.");
            bool Icon(string geo, string color) => Program.Descendants<Path>(view).Any(p =>
                p.Data == view.FindResource(geo) && p.Stroke == view.FindResource(color));
            if (!Icon("IconEffortGeo", "AccentPurple") || !Icon("IconTimerGeo", "AccentSecondary") ||
                !Program.Descendants<TextBlock>(view).Any(t => t.Text == "Alto") ||
                !Program.Descendants<TextBlock>(view).Any(t => t.Text == "3 min 45 s"))
                throw new Exception("Faltan el esfuerzo y el cronómetro con sus textos.");
        }
        view.Model = "GPT-4";
        view.Duration = "6 min";
        Program.Layout(view, 215, 32);
        if (!Program.Descendants<TextBlock>(view).Any(t => t.Text == "Alto" && t.Visibility == Visibility.Visible))
            throw new Exception("Una fila con espacio para todos sus datos no debe ocultar el esfuerzo.");
        view.Model = "Gemini 4 Neon";
        view.Duration = "1 h 15 min 12 s";
        Program.Layout(view, 150, 95);
        var fields = Program.Descendants<TextBlock>(view).ToArray();
        if (view.DesiredSize.Height <= 25 || fields.Length != 3 ||
            fields.Any(t => t.ActualWidth == 0 || t.TranslatePoint(new Point(t.ActualWidth, 0), view).X > 151))
            throw new Exception("En una fila angosta, el modelo, el esfuerzo y la duración deben pasar de línea sin desbordar.");
        view.Effort = "unspecified";
        view.Duration = "—";
        Program.Layout(view, 140, 32);
        if (Program.Descendants<DockPanel>(view).Any(p => p.Visibility == Visibility.Visible && Program.Descendants<Path>(p).Any()))
            throw new Exception("No deben quedar símbolos sin un dato de esfuerzo o duración.");
    }
}

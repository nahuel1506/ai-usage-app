using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class LabComparisonChecks
{
    private const string Patch = "--- a/main\n+++ b/main\n@@ -2,4 +2,3 @@\n uno\n-viejo\n-sobra\n+nuevo\n tres\n@@ -14 +13 @@\n-final\n+fin";

    internal static void Run()
    {
        var rows = LabDiffLine.Parse(Patch);
        if (rows.Count != 6 || !rows[0].Before.Contains("uno") || !rows[1].Before.Contains("viejo")
            || !rows[1].After.Contains("nuevo") || !rows[2].Before.Contains("sobra") || rows[2].After.Length != 0
            || !rows[3].Before.Contains("tres") || !rows[3].After.Contains("tres")
            || !rows[5].Before.Contains("14") || !rows[5].After.Contains("13"))
            throw new Exception("Se desalinearon las líneas o los fragmentos del original y la propuesta.");
        var added = LabDiffLine.Parse("@@ -0,0 +1,2 @@\n+++inicio\n+segunda\n… Vista previa recortada.");
        if (added.Count != 3 || added[0].Before.Length != 0 || !added[0].After.Contains("++inicio")
            || !added[2].After.Contains("recortada") || !LabDiffLine.Parse("Archivo binario.")[0].After.Contains("binario"))
            throw new Exception("Se ocultó una adición o se perdió la advertencia sobre la vista parcial.");

        var view = new LabResultsView();
        var controller = new LabResultsController(view);
        var original = new LabResult { Slot = "Original" };
        var a = new LabResult { Slot = "A" };
        var b = new LabResult { Slot = "B", Files = [new("main", "modified", Patch)] };
        var experiment = new LabExperiment
        {
            Spec = new() { Blind = true, Preview = "demo" },
            Results = [original, a, b, new() { Slot = "C", Error = "Falló" }]
        };
        var service = new LabService(null!); // Selecting versions must not run collectors or a project.
        controller.ShowExperiment(service, experiment, _ => { }, () => { });
        if (view.OpenLeft.Content as string != "Solo A" || view.OpenRight.Content as string != "Solo B")
            throw new Exception("La comparación de dos propuestas perdió su selección inicial.");
        if (view.Proposals.Items.Count != 3 || view.TechnicalDetails.IsExpanded ||
            view.FileProposalPicker.Items.Count != 2 || !view.ChangesTab.IsSelected)
            throw new Exception("La vista principal debe mostrar las propuestas y abrir el detalle de archivos por separado.");
        view.TechnicalDetails.IsExpanded = true;
        Layout(view);
        var presenter = (ContentPresenter)VisualTreeHelper.GetChild(view.FileDiff, 0);
        var lines = (DataGrid)view.FileDiff.ContentTemplate.FindName("AlignedLines", presenter);
        if (lines.Visibility != Visibility.Visible || lines.Items.Count != 6 || lines.Columns.Count != 2)
            throw new Exception("La primera selección no presentó ambos fragmentos en una sola tabla.");
        var patch = (TextBox)view.FileDiff.ContentTemplate.FindName("Patch", presenter);
        var showPatch = (CheckBox)view.FileDiff.ContentTemplate.FindName("ShowPatch", presenter);
        showPatch.IsChecked = true;
        if (patch.Visibility != Visibility.Visible || patch.Text != Patch || lines.Visibility != Visibility.Collapsed)
            throw new Exception("No se conservó el acceso al parche de la propuesta.");
        showPatch.IsChecked = false;

        view.DetailTabs.SelectedItem = view.PreviewTab;
        var bitmap = BitmapSource.Create(390, 844, 96, 96, PixelFormats.Bgr32, null, new byte[390 * 844 * 4], 390 * 4);
        var shots = view.Captures;
        shots.ShowPair("Original", bitmap, "Propuesta B", bitmap);
        Layout(view);
        if (shots.Surface.Width != 780 || shots.Surface.Height != 844 || shots.Frames.ScrollableHeight <= 0)
            throw new Exception("Las imágenes deben tener una escala y un desplazamiento en común.");
        shots.LayoutMode.SelectedIndex = 1;
        shots.Split.Value = 25;
        if (shots.Surface.Width != 390 || shots.LeftImage.Clip is not RectangleGeometry clip || clip.Rect.Width != 97.5
            || shots.RightImage.Clip is not RectangleGeometry other || other.Rect.Left != 97.5 || other.Rect.Right != 390)
            throw new Exception("La superposición debe recortar sólo la parte visible de la referencia.");
        view.Viewport.SelectedIndex = 1;
        if (shots.Visibility != Visibility.Collapsed || shots.LeftImage.Source != null || shots.RightImage.Source != null)
            throw new Exception("Se conservaron capturas correspondientes a otro tamaño.");
        view.RightPicker.SelectedIndex = 2;
        if (view.CapturePair.IsEnabled || view.OpenPair.IsEnabled)
            throw new Exception("No se puede abrir una propuesta fallida.");
        controller.ShowExperiment(service, experiment with { Results = [original, b], Spec = new() }, _ => { }, () => { });
        if (view.OpenLeft.Content as string != "Solo Original" || view.OpenRight.Content as string != "Solo B"
            || view.PreviewBar.Visibility != Visibility.Collapsed)
            throw new Exception("Una única entrega debe compararse con la referencia, incluso sin servidor web.");
        Console.WriteLine("OK · Laboratorio, referencia, cambios alineados y comparación visual");
    }

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(1010, 780));
        element.Arrange(new Rect(0, 0, 1010, 780));
        element.UpdateLayout();
    }
}

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Views.Benchmarks;

internal static class LabRulesEditorChecks
{
    internal static void Run(string dataDir)
    {
        if (dataDir != AppConfig.Current.DataDir ||
            !Path.GetFullPath(dataDir).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new Exception("Las reglas se prueban solo en el directorio temporal.");
        var file = Path.Combine(dataDir, "laboratory", "rules.json");
        var previous = File.Exists(file) ? File.ReadAllBytes(file) : null;
        try
        {
            if (previous != null) File.Delete(file);
            CheckRules(dataDir, file);
        }
        finally
        {
            if (previous != null) File.WriteAllBytes(file, previous);
            else File.Delete(file);
        }
    }

    private static void CheckRules(string dataDir, string file)
    {
        var service = new LabService(null!);
        var source = Directory.CreateDirectory(Path.Combine(dataDir, "Rentora")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(dataDir, "Reservas")).FullName;
        service.SaveCommonRules(source, ["Conservá las pruebas."]);
        service.SaveProjectRules(source, ["Mantené la API."]);
        service.SaveProjectRules(other, ["Sin reservas dobles."]);
        service.SaveRuleTemplate(source, "Servicios", ["Mantené la API", "Conservá las pruebas", "Revisá los límites.", "Incluí ejemplos.", "Común"]);

        var layer = new ActivityDialogLayer();
        var panel = new LabRulesPanel { VerticalAlignment = VerticalAlignment.Top };
        layer.Children.Add(panel);
        panel.Initialize(service);
        panel.SetSource(source);
        LabRules Read() => new LabService(null!).Rules(source);
        LabSpec Spec() => panel.ApplyTo(new() { Source = panel.Source, Prompt = "Agregar filtro." });
        FrameworkElement Current() => layer.CurrentContent ?? panel;
        void Layout(int width = 720) => Program.Layout(layer, width, 560);
        T Find<T>(string name) where T : FrameworkElement => Program.Descendants<T>(Current()).Single(e =>
            AutomationProperties.GetName(e) == name || e is Button { Content: string caption } && caption == name);
        void Click(string name) => Program.ClickAndLayout(layer, Find<Button>(name));
        TextBox Input(string name) => Find<TextBox>(name);
        Point Position(string line) => Program.Descendants<TextBlock>(panel).Single(t => t.Text == line)
            .TranslatePoint(new Point(), panel);

        Layout();
        if (Position("Conservá las pruebas.").X >= Position("Mantené la API.").X ||
            Position("Conservá las pruebas.").Y != Position("Mantené la API.").Y)
            throw new Exception("Las listas comunes y del proyecto deben quedar visibles en dos columnas.");
        Layout(390);
        if (Position("Conservá las pruebas.").Y >= Position("Mantené la API.").Y)
            throw new Exception("Las dos listas deben apilarse en una ventana estrecha.");
        Click("Editar reglas de Rentora");
        Click("Agregar regla");
        Input("Regla 2").Text = "No guardar";
        Click("Cancelar");
        if (Read().Project is not ["Mantené la API."] || layer.IsOpen)
            throw new Exception("Cancelar modificó las reglas del proyecto.");
        Layout();
        Click("Editar reglas de Rentora");
        Click("Agregar regla");
        Input("Regla 2").Text = "Nueva\nNueva.";
        Click("Quitar regla 1");
        if (!Input("Regla 1").Text.StartsWith("Nueva")) throw new Exception("Se perdió el texto al renumerar.");
        Click("Guardar en Rentora");
        if (Read().Project is not ["Nueva"] || Spec().ProjectRules is not ["Nueva"] ||
            Spec().Prompt != "Agregar filtro." || Spec().CommonRules is not ["Conservá las pruebas."])
            throw new Exception("La prueba debe recibir las reglas visibles sin cambiar la consigna.");
        Click("Editar reglas para todos los proyectos");
        Input("Regla 1").Text = "Común.";
        Click("Guardar para todos");
        panel.SetSource(other);
        Layout();
        if (service.Rules(other).Common is not ["Común."] || Spec().ProjectRules is not ["Sin reservas dobles."])
            throw new Exception("Se mezclaron las reglas de dos carpetas.");
        panel.SetSource(source);
        Layout();
        Click("Traer reglas");
        Click("Reservas");
        Click("Agregar 1 regla");
        Click("Traer reglas");
        Click("Crear plantilla con las reglas de Rentora");
        Input("Nombre de la plantilla").Text = "Servicios";
        Click("Guardar plantilla");
        if (!layer.IsOpen || Read().Templates.Length != 1)
            throw new Exception("Una plantilla repetida debe conservar el borrador y evitar la sobrescritura.");
        Input("Nombre de la plantilla").Text = "Cobros";
        Click("Guardar plantilla");
        if (Read().Templates.Single(t => t.Name == "Cobros").Rules is not ["Nueva", "Sin reservas dobles."])
            throw new Exception("Crear una plantilla debe copiar solo las reglas de esta carpeta.");

        panel.SetSource(other);
        Layout();
        Click("Traer reglas");
        Click("Cobros");
        var included = Find<CheckBox>("Sin reservas dobles.");
        if (included.IsEnabled || included.IsChecked != true)
            throw new Exception("Las reglas ya incluidas deben quedar marcadas sin poder agregarse de nuevo.");
        var add = Find<CheckBox>("Nueva");
        add.IsChecked = false;
        if (Find<Button>("Agregar reglas").IsEnabled) throw new Exception("Una selección vacía no permite importar.");
        add.IsChecked = true;
        Click("Volver");
        Click("Servicios");
        if (Find<CheckBox>("Común").IsEnabled)
            throw new Exception("Una regla común no debe volver a agregarse como regla de la carpeta.");
        Find<CheckBox>("Incluí ejemplos.").IsChecked = false;
        Click("Agregar 3 reglas");
        if (service.Rules(other).Project is not ["Sin reservas dobles.", "Mantené la API", "Conservá las pruebas", "Revisá los límites."] ||
            Read().Project is not ["Nueva", "Sin reservas dobles."])
            throw new Exception("Se importaron reglas desmarcadas o cambió la carpeta de origen.");

        var destination = Path.Combine(dataDir, "Copias");
        panel.CopiesDestination = () => destination;
        panel.ChangeCopiesDestination = () => throw new InvalidOperationException("El destino se superpone al proyecto.");
        panel.ShowSettings();
        Layout();
        Input("Reglas comunes").Text = "Pendiente";
        Click("Cambiar carpeta para las copias");
        if (!layer.IsOpen || !Program.Descendants<TextBlock>(Current()).Any(t =>
            t.Visibility == Visibility.Visible && t.Text.Contains("se superpone al proyecto")))
            throw new Exception("Falta la explicación al elegir un destino no permitido.");
        panel.ChangeCopiesDestination = () => destination = Path.Combine(dataDir, "Nuevas copias");
        Click("Cambiar carpeta para las copias");
        if (Input("Reglas comunes").Text != "Pendiente" ||
            !Program.Descendants<TextBlock>(Current()).Any(t => t.Text == destination) ||
            Program.Descendants<TextBlock>(Current()).Any(t =>
                t.Visibility == Visibility.Visible && t.Text.Contains("se superpone al proyecto")))
            throw new Exception("Reintentar el destino debe actualizar la ruta y conservar los cambios de reglas.");
        Click("Cobros");
        Click("Eliminar");
        Click("Cancelar");
        if (Read().Templates.Length != 2 || Read().Common is not ["Común."])
            throw new Exception("Cancelar configuración debe descartar la eliminación y la edición de reglas.");
        panel.ShowSettings();
        Layout();
        Input("Reglas comunes").Text = "Compartida.";
        Click("Servicios");
        Input("Nombre de la plantilla").Text = "Backend";
        Click("Listo");
        Click("Cobros");
        Click("Eliminar");
        Click("Nueva");
        Input("Nombre de la plantilla").Text = "Frontend";
        Input("Reglas de la plantilla").Text = "Probar en móvil.";
        Click("Listo");
        Click("Guardar cambios");
        if (!Read().Templates.Select(t => t.Name).Order().SequenceEqual(["Backend", "Frontend"]) ||
            Spec().CommonRules is not ["Compartida."] || service.Rules(other).Project.Length != 4)
            throw new Exception("La edición de plantillas debe conservar las reglas ya copiadas.");

        panel.RestoreRules(new() { Source = source, CommonRules = ["Anterior"], ProjectRules = ["Local anterior"] });
        Layout();
        if (Spec().CommonRules is not ["Anterior"] || Spec().ProjectRules is not ["Local anterior"] ||
            Read().Common is not ["Compartida."] || Read().Project is not ["Nueva", "Sin reservas dobles."])
            throw new Exception("Repetir una prueba debe preservar sus instrucciones sin cambiar las guardadas.");
        Click("Usar reglas actuales");
        if (Spec().CommonRules is not ["Compartida."] || Spec().ProjectRules is not ["Nueva", "Sin reservas dobles."])
            throw new Exception("No se recuperaron las instrucciones de la carpeta.");

        var saved = File.ReadAllBytes(file);
        File.WriteAllText(file, "{");
        panel.SetSource(other);
        Layout();
        if (panel.CanApply || File.ReadAllText(file) != "{")
            throw new Exception("No debe iniciarse una prueba con reglas ilegibles.");
        File.WriteAllBytes(file, saved);
        Click("Reintentar");
        if (!panel.CanApply || Spec().ProjectRules.Length != 4)
            throw new Exception("Reintentar debe recargar la carpeta actual tras recuperar las reglas.");

        Click("Editar reglas de Reservas");
        Input("Regla 1").Text = "Reintento pendiente.";
        File.WriteAllText(file, "{");
        Click("Guardar en Reservas");
        if (panel.CanApply || !layer.IsOpen || Input("Regla 1").Text != "Reintento pendiente." ||
            File.ReadAllText(file) != "{")
            throw new Exception("Un fallo al guardar debe conservar el texto, el archivo y bloquear la ejecución.");
        File.WriteAllBytes(file, saved);
        Click("Guardar en Reservas");
        if (layer.IsOpen || !panel.CanApply || service.Rules(other).Project.First() != "Reintento pendiente.")
            throw new Exception("Tras recuperar el archivo debe poder reintentarse sin perder cambios.");
        panel.SetSource("");
        Layout();
        if (Spec().ProjectRules.Length != 0 || Spec().CommonRules is not ["Compartida."])
            throw new Exception("Sin carpeta solo deben quedar las reglas comunes.");
        Console.WriteLine("OK · Reglas visibles, edición, copia selectiva, plantillas y repetición de pruebas");
    }
}

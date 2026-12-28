using System.IO;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Execution;

internal static class LabRulesChecks
{
    internal static void Run()
    {
        var root = Path.GetFullPath(AppConfig.Current.DataDir);
        if (!root.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new Exception("Las pruebas de reglas requieren un directorio temporal.");
        var lab = Directory.CreateDirectory(Path.Combine(root, "laboratory")).FullName;
        var rules = Path.Combine(lab, "rules.json");
        var drafts = Path.Combine(lab, "templates.json");
        var prior = new[] { rules, drafts }.ToDictionary(path => path, path => File.Exists(path) ? File.ReadAllBytes(path) : null);
        try
        {
            foreach (var path in prior.Keys) File.Delete(path);
            CheckMessages(root);
            CheckSharedRules(root);
            CheckInterruptedWrite(rules);
            CheckInvalidData(rules);
        }
        finally
        {
            foreach (var (path, bytes) in prior)
                if (bytes is null) File.Delete(path);
                else File.WriteAllBytes(path, bytes);
        }
        Console.WriteLine("OK · Reglas comunes y por carpeta, plantillas y mensaje completo del Laboratorio");
    }

    private static void CheckMessages(string root)
    {
        var legacy = JsonSerializer.Deserialize<LabSpec>("""{"prompt":"Solo la consigna"}""", LabWorker.Json)!;
        if (legacy.CommonRules.Length != 0 || legacy.ProjectRules.Length != 0 || legacy.Message != "Solo la consigna")
            throw new Exception("Las pruebas anteriores deben mantener su consigna original.");
        var spec = new LabSpec
        {
            Name = "Pagos", Source = Path.Combine(root, "Privado", "Rentora") + "/",
            CommonRules = ["Conservá las pruebas.", "conservá  las pruebas"],
            ProjectRules = [" Mantené la API. ", "CONSERVÁ LAS PRUEBAS."],
            Prompt = "Agregá el filtro.\r\nNo cambies <section>."
        };
        var expected = "Reglas para todos los proyectos\n• Conservá las pruebas.\n\nReglas de Rentora\n• Mantené la API.\n\nConsigna\n" + spec.Prompt;
        if (spec.Message != expected ||
            (spec with { Source = spec.Source + "src/../" }).Message != expected ||
            (spec with { CommonRules = [], ProjectRules = ["Otra"] }).Message != "Reglas de Rentora\n• Otra\n\nConsigna\n" + spec.Prompt ||
            (spec with { ProjectRules = [] }).Message != "Reglas para todos los proyectos\n• Conservá las pruebas.\n\nConsigna\n" + spec.Prompt)
            throw new Exception("El mensaje debe respetar el orden, la privacidad y el contenido de cada sección.");
        var request = JsonSerializer.SerializeToElement(LabService.PrepareRequest(root, "test", spec, new()), LabWorker.Json);
        if (request.GetProperty("message").GetString() != expected ||
            request.GetProperty("spec").GetProperty("prompt").GetString() != spec.Prompt ||
            request.GetProperty("spec").TryGetProperty("message", out _))
            throw new Exception("El pedido al worker debe separar el mensaje completo de la consigna original.");
        var service = new LabService(null!);
        service.SaveTemplate(spec);
        var saved = new LabService(null!).Templates().Single();
        if (saved.Prompt != spec.Prompt || saved.Message != expected ||
            !saved.CommonRules.SequenceEqual(spec.CommonRules) || !saved.ProjectRules.SequenceEqual(spec.ProjectRules))
            throw new Exception("Al reabrir un borrador se perdieron o se duplicaron las instrucciones.");

        var id = Guid.NewGuid().ToString("N");
        var directory = Directory.CreateDirectory(Path.Combine(root, "laboratory", id));
        var record = Path.Combine(directory.FullName, "experiment.json");
        try
        {
            File.WriteAllText(record, JsonSerializer.Serialize(new LabExperiment { Id = id, Spec = spec }, LabWorker.Json));
            var history = new LabService(null!).FindExperiment(id)?.Spec;
            if (history?.Prompt != spec.Prompt || history.Message != expected)
                throw new Exception("El historial perdió las instrucciones de la prueba.");
            foreach (var badRules in new string?[]?[] { null, [null] })
            {
                File.WriteAllText(record, JsonSerializer.Serialize(new { id, spec = new { commonRules = badRules } }));
                if (service.FindExperiment(id) != null)
                    throw new Exception("Se aceptó una prueba con instrucciones dañadas.");
            }
        }
        finally
        {
            File.Delete(record);
            directory.Delete();
        }
    }

    private static void CheckSharedRules(string root)
    {
        var first = Path.Combine(root, "A", "Pagos");
        var second = Path.Combine(root, "B", "Pagos");
        var same = first.ToUpperInvariant().Replace('\\', '/') + "/pruebas/../";
        var service = new LabService(null!);
        service.SaveCommonRules("", [" • - Revisá la API.\r\n- Verificá el formato", "REVISÁ  LA API", " "]);
        service.SaveProjectRules(first, ["Revisá la API", "Conservá el menú.", "* Conservá el menú"]);
        service.SaveProjectRules(second, ["Probá los filtros"]);
        var loaded = new LabService(null!).Rules(same);
        if (loaded.Common is not ["Revisá la API.", "Verificá el formato"] || loaded.Project is not ["Conservá el menú."] ||
            loaded.OtherProjects is not [{ Name: "Pagos", Rules: ["Probá los filtros"] }] || loaded.OtherProjects[0].Source != second)
            throw new Exception("Las reglas se deben asociar a la ruta completa y separarse de las comunes.");
        service.SaveRuleTemplate(first, " Interfaz ", loaded.Project);
        service.SaveProjectRules(same, ["Conservá el menú.", "Agregá ayuda"]);
        var next = new LabService(null!).Rules(second);
        if (next.Templates is not [{ Name: "Interfaz", Rules: ["Conservá el menú."] }] ||
            next.OtherProjects is not [{ Rules: ["Conservá el menú.", "Agregá ayuda"] }])
            throw new Exception("El proyecto cambió una plantilla ya creada o se duplicó la carpeta.");
        Reject(() => service.SaveRuleTemplate(first, "INTERFAZ.", ["Duplicada"]));
        Reject(() => service.SaveRuleTemplate(first, "vacía", [" "]));
        Reject(() => service.SaveProjectRules("", ["Sin carpeta"]));
        Reject(() => service.SaveProjectRules(root, ["Superposición con el laboratorio"]));
        Reject(() => service.SaveRuleSettings("", ["Otra"], [new("X", ["a"]), new("x.", ["b"])]));
        if (new LabService(null!).Rules("").Common.Length != 2)
            throw new Exception("Guardar una configuración inválida cambió las reglas comunes.");
        service.SaveRuleSettings(first, ["Agregá ayuda"], [new("Accesibilidad", ["Probá el teclado"])]);
        var edited = new LabService(null!).Rules(first);
        if (edited.Common is not ["Agregá ayuda"] || edited.Project is not ["Conservá el menú."] ||
            edited.Templates is not [{ Name: "Accesibilidad", Rules: ["Probá el teclado"] }])
            throw new Exception("Editar las reglas y las plantillas debe conservar las reglas copiadas previamente.");
        service.SaveRuleSettings(first, [], []);
        service.SaveProjectRules(second, []);
        var remaining = new LabService(null!).Rules(first);
        if (remaining.Templates.Length != 0 || remaining.Common.Length != 0 || remaining.OtherProjects.Length != 0 ||
            remaining.Project is not ["Conservá el menú.", "Agregá ayuda"])
            throw new Exception("Quitar una plantilla o una regla común no debe borrar las reglas de otra carpeta.");
    }

    private static void CheckInterruptedWrite(string path)
    {
        var original = File.ReadAllBytes(path);
        using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try { new LabService(null!).SaveCommonRules("", ["No guardar"]); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!File.ReadAllBytes(path).SequenceEqual(original) ||
                Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "rules.json.*.tmp").Any())
                throw new Exception("Falló el guardado y se alteraron las reglas anteriores o quedaron archivos temporales.");
            return;
        }
        throw new Exception("La prueba esperaba un bloqueo de escritura.");
    }

    private static void CheckInvalidData(string path)
    {
        foreach (var invalid in new[]
        {
            "{", "{}", "null",
            """{"common":[null],"projects":{},"templates":{}}""",
            """{"common":[],"projects":null,"templates":{}}""",
            """{"common":[],"projects":{"relativa":["x"]},"templates":{}}""",
            """{"common":[],"projects":{},"templates":{"A":["x"],"a.":["y"]}}""",
            """{"common":[],"projects":{},"templates":{"A":["x"],"A":["y"]}}"""
        })
        {
            File.WriteAllText(path, invalid);
            var service = new LabService(null!);
            Reject(() => service.Rules(""));
            Reject(() => service.SaveCommonRules("", ["No reemplazar"]));
            if (File.ReadAllText(path) != invalid)
                throw new Exception("Se reemplazó el archivo de reglas dañado.");
        }
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return; }
        throw new Exception("Se aceptó una operación inválida de reglas.");
    }
}

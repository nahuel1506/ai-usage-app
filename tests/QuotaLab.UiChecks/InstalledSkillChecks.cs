using System.IO;
using System.Text;
using QuotaLab.Modules.Collection;

internal static class InstalledSkillChecks
{
    internal static void Run(string dataDir)
    {
        var home = Directory.CreateDirectory(Path.Combine(dataDir, "skills-test")).FullName;
        var codex = Path.Combine(home, "codex-test");
        var claude = Path.Combine(home, ".claude");
        var agy = Path.Combine(home, ".gemini", "antigravity");
        InstalledSkill[] Find(string name) => InstalledSkill.Find(name, home, codex, claude, agy);
        const string markdown = "---\r\nname: leer\r\ndescription: >-\r\n  Revisa el archivo\r\n  y compara.\r\n---\r\n# Guía\r\nTexto literal [solo texto](file:///C:/privado)";
        string Install(string dir, string content = markdown)
        {
            var folder = Directory.CreateDirectory(Path.Combine(home, dir));
            var file = Path.Combine(folder.FullName, "SKILL.md");
            File.WriteAllText(file, content, new UTF8Encoding(true));
            return file;
        }

        var path = Install(".agents/skills/leer");
        Install(".claude/skills/leer");
        if (Find("LEER") is not [{ Description: "Revisa el archivo y compara.", Content: markdown }])
            throw new Exception("Se perdió la descripción multilínea, el documento o la deduplicación de copias idénticas.");
        File.WriteAllText(path, "---\ndescription: \"Otra guía.\"\n---\nHola.");
        var options = Find("leer");
        if (options.Length != 2 || options.Select(s => s.Source).Distinct().Count() != 2 ||
            !options.Any(s => s.Description == "Otra guía."))
            throw new Exception("Dos archivos con contenido diferente necesitan una selección explícita de origen.");
        File.Delete(path);
        if (Find("leer") is not [{ Content: markdown }])
            throw new Exception("La consulta conservó una versión borrada.");
        Install("codex-test/skills/.system/interno");
        Install("codex-test/plugins/cache/bundled/tools/1.2.0/skills/dibujo");
        Install(".gemini/antigravity/global_skills/skills/repaso");
        Install(".claude/plugins/cache/local/utiles/1.0/skills/resumen");
        if (Find("interno").Length != 1 || Find("dibujo").Length != 1 || Find("repaso").Length != 1 ||
            Find("utiles:resumen").Length != 1 || Find("otro:resumen").Length != 0)
            throw new Exception("No se resolvió una instalación del sistema, agente o plugin correcto.");
        Install(".agents/skills/grande", new string('x', 256 * 1024 + 1));
        Install(".agents/skills/invalido", "---\ndescription: No está cerrado\n# Título");
        Install(".agents/privado");
        if (Find("invalido") is not [{ Description: null }] || Find("grande").Length > 0 ||
            Find("../privado").Length != 0 || Find(@"..\privado").Length != 0 ||
            Find("leer:..").Length > 0 || Find(path).Length > 0 || Find("ausente").Length > 0)
            throw new Exception("La lectura de la ficha salió del catálogo o interpretó archivos inválidos.");
        Console.WriteLine("OK · Documentos locales de skills, colisiones, límites y descripciones");
    }
}

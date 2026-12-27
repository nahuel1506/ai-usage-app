using System.Globalization;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record GuideTask(string Name, string Detail, string Difficulty, string Verification)
{
    internal static string Icon(string? category) => category switch
    {
        "Bases de datos" => "IconStorageGeo",
        "Sistemas distribuidos" => "IconLayersGeo",
        "Algoritmos" or "Algoritmos y optimización" or "Optimización avanzada" => "IconTargetGeo",
        "Lenguajes y compiladores" or "Terminal-Bench" or "Terminal-Bench · Docker" => "IconPromptGeo",
        string name when name.StartsWith("HARD-51", StringComparison.Ordinal) => "IconPromptGeo",
        _ => "IconTaskGeo"
    };

    internal string Summary => Verification switch
    {
        "Harbor" => "Docker · Harbor",
        "" => Detail,
        _ => $"{Detail} · {Verification} ocultas"
    };

    // Keep the technical criteria from the installed catalog available under the plain-language goal.
    internal static string? Goal(string? nativeTask) => nativeTask switch
    {
        "sql-engine-forensics" => "Corregí el motor SQL y comprobá que las consultas den el mismo resultado que en SQLite.",
        "paged-btree-aries" => "Recuperá las claves del índice después de una interrupción durante la escritura.",
        "mvcc-serializable-kv" => "Mantené las lecturas y escrituras consistentes entre transacciones simultáneas.",
        "fulfillment-replay-v1" => "Coordiná reservas y entregas con stock limitado, reintentos y vencimientos.",
        "raft-consensus-sim" => "Conservá el acuerdo entre réplicas ante fallas y cambios de líder.",
        "lossless-codec-frontier" => "Comprimí datos y recuperá el original sin perder un solo bit.",
        "exact-polygon-csg" => "Calculá uniones e intersecciones de polígonos, incluso cuando comparten bordes.",
        "cvrptw-exact-opt" => "Encontrá rutas cortas que respeten los horarios de entrega y usen pocos vehículos.",
        "cdcl-drat-maxsat" => "Buscá una asignación que satisfaga las restricciones de mayor peso.",
        "cycle-scheduler-v1" => "Ordená las instrucciones para usar menos ciclos sin violar sus dependencias.",
        "rail-network-v1" => "Construí una red de trenes que conecte a los pasajeros y genere ganancias.",
        "polyomino-layout-v1" => "Acomodá las piezas sin superponerlas para aprovechar el espacio disponible.",
        "reactive-spreadsheet-engine" => "Recalculá las fórmulas de una planilla cuando cambian las celdas relacionadas.",
        "mini-typechecker-hm" => "Inferí los tipos de las expresiones y detectá errores antes de ejecutar el programa.",
        "ssa-regalloc-compiler" => "Compilá programas para una máquina de seis registros con un límite de ciclos.",
        _ => null
    };

    internal static GuideTask Describe(TaskTemplate task)
    {
        var tech = task.RequiredRuntime.ToLowerInvariant() switch
        {
            "node" => "Node.js",
            "python" => "Python",
            "docker" => "Docker",
            _ => ""
        };
        var detail = task.IsCustom ? "Tests ocultos o evaluación visual" : task.Category;
        var difficulty = task.DifficultyLabel.Split('·', 2)[0].Trim();
        var verification = task.UsesDocker ? "Harbor" : "";
        // The catalog doesn't specify a count for every verifier. Only use an explicit count.
        var parts = task.Checks.TrimStart().Split(' ', 2);
        if (parts.Length == 2 && int.TryParse(parts[0], out var count) && count > 0 &&
            (parts[1].StartsWith("tests ocultos", StringComparison.OrdinalIgnoreCase)
             || parts[1].StartsWith("pruebas ocultas", StringComparison.OrdinalIgnoreCase)))
            verification = $"{count} pruebas";
        return new(task.QueueLabel ?? (task.IsCustom ? "Tarea personalizada" : task.Label),
            tech.Length == 0 ? detail : $"{tech} · {detail}", difficulty, verification);
    }

    internal static bool Matches(TaskTemplate task, string query)
    {
        bool Contains(string? value) => value != null && CultureInfo.CurrentCulture.CompareInfo.IndexOf(
            value, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        return query.Length == 0 || Contains(task.QueueLabel) || Contains(task.Category) || Contains(task.Label)
            || Contains(task.Id) || Contains(task.RequiredRuntime) || Contains(task.DifficultyLabel)
            || task.UsesDocker && Contains("Terminal-Bench");
    }
}

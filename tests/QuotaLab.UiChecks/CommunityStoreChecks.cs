using System.IO;
using System.Text.Json;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Benchmarks.Storage;

internal static class CommunityStoreChecks
{
    private static CommunityEntry Sample(string source, char id) => new(new string(id, 64), source,
        new("native/lossless-codec-frontier", "sha256:" + new string('a', 64), new string('b', 64),
            "Codex", "codex", "plus", "observed", "0.101.0", "agent", "native", 10, 600, null),
        "GPT-6.2-Sol", "medium", "gpt-6.2-sol", 10, true, 25000, new("observed", 1.5), new("unavailable", null));

    internal static void Run(string dataDir)
    {
        var root = Directory.CreateDirectory(Path.Combine(dataDir, "community-tests")).FullName;
        var local = new CommunityStore(root);
        var state = Path.Combine(root, "community.json");
        var personal = Path.Combine(root, "benchmarks.json");
        File.WriteAllText(personal, "privado");
        Require(local.Read().Length == 0 && !File.Exists(state), "La lectura inicial creó una identidad.");
        var id = local.Source;
        Require(id == new CommunityStore(root).Source && id.Length == 32 && id.All(char.IsAsciiHexDigitLower),
            "La identidad comunitaria cambió al reabrir.");
        var sender = new CommunityStore(Path.Combine(root, "sender"));
        var first = Sample(sender.Source, '1');
        var second = Sample(sender.Source, '2');
        var file = Path.Combine(root, "share.json");
        sender.Export(file, [first]);
        var json = File.ReadAllText(file);
        using var doc = JsonDocument.Parse(json);
        Require(doc.RootElement.GetProperty("schema").GetString() == "quotalab.community.v1"
            && doc.RootElement.GetProperty("source").GetString() == sender.Source
            && doc.RootElement.GetProperty("entries").GetArrayLength() == 1, "Formato de intercambio inesperado.");
        Reject(() => sender.Preview(file));
        Reject(() => local.Export(file, [first]));
        Reject(() => local.Export(personal, [Sample(id, '3')]));
        Reject(() => local.Export(state, [Sample(id, '3')]));
        var pending = local.Preview(file);
        Require(pending.Entries.Single() == first && local.Read().Length == 0, "La vista previa modificó los datos.");
        Reject(() => local.Import(pending with { Source = id }));
        Reject(() => local.Import(pending with { Source = new string('a', 32) }));
        Reject(() => local.Import(pending with { Entries = [first, first with { DurationMs = 28000 }] }));
        Reject(() => local.Import(pending with { Entries = [first with { DurationMs = -1 }] }));
        Require(local.Import(pending).Entries.Single() == first && new CommunityStore(root).Read().Single() == first,
            "No se conservó la importación.");
        Require(local.Import(pending) is { Entries.Length: 0, Duplicates: 1 } &&
            new CommunityStore(root).Preview(file) is { Entries.Length: 0, Duplicates: 1 }, "La reimportación sumó corridas.");
        sender.Export(file, [second, first with { DurationMs = 28000 }]);
        Reject(() => local.Preview(file));
        Require(local.Read().Single() == first, "El conflicto dejó cambios parciales.");

        foreach (var invalid in new[] {
            "[]", "null", "{}", json.Replace("community.v1", "community.v2"),
            json.Replace("\"schema\":", "\"schema\":\"otro\",\"schema\":"),
            json.Replace("\"task\":", "\"ta\\u0073k\":\"otra\",\"task\":"),
            json.Replace("\"task\":", "\"path\":\"privado\",\"task\":"),
            json.Replace("\"passed\":true,", ""), json.Replace("\"drop\":1.5", "\"drop\":1e900"),
            json.Replace(first.Model, new string('m', 4096)), json.Replace("\"entries\":[", "\"entries\":[null,"),
            json.Replace("\"source\":\"" + sender.Source + "\",\"entries\"", "\"source\":\"" + id + "\",\"entries\"") })
        {
            File.WriteAllText(file, invalid);
            Reject(() => local.Preview(file));
        }
        var rawEntry = doc.RootElement.GetProperty("entries")[0].GetRawText();
        File.WriteAllText(file, json.Replace(rawEntry, string.Join(",", Enumerable.Repeat(rawEntry, 5001))));
        Reject(() => local.Preview(file));
        File.WriteAllText(file, json.PadRight(8 * 1024 * 1024 + 1));
        Reject(() => local.Preview(file));
        sender.Export(file, [first, second]);
        var next = local.Preview(file);
        Require(next is { Duplicates: 1 } && next.Entries.Single() == second, "Vista previa incorrecta.");
        sender.Export(file, [second with { DurationMs = 29000 }]);
        var stale = local.Preview(file);
        var other = new CommunityStore(Path.Combine(root, "other"));
        var third = Sample(other.Source, '3');
        other.Export(file, [third]);
        var concurrent = local.Preview(file);
        Parallel.Invoke(() => local.Import(next), () => new CommunityStore(root).Import(concurrent));
        Reject(() => local.Import(stale));
        Require(local.Read().Length == 3 && local.Remove(sender.Source) == 2 && local.Read().Single() == third,
            "Se perdieron datos de otro origen.");
        // Simulate a catalog update after storage, without changing the live catalog.
        var retired = third with { Context = third.Context with { Task = "native/retired-codec-frontier" } };
        File.WriteAllText(state, File.ReadAllText(state).Replace(third.Context.Task, retired.Context.Task));
        var reopened = new CommunityStore(root);
        Require(reopened.Read().Single() == retired && reopened.Snapshot().Source == id,
            "Una tarea retirada bloqueó el historial comunitario.");
        File.WriteAllText(file, File.ReadAllText(file).Replace(third.Context.Task, retired.Context.Task));
        Reject(() => reopened.Preview(file));
        Reject(() => reopened.Import(new(other.Source, [retired], 0)));
        Reject(() => other.Export(file, [retired]));
        Require(local.Clear() == 1 && local.Read().Length == 0 && local.Source == id &&
            File.ReadAllText(personal) == "privado", "La limpieza alteró la identidad o el registro personal.");
        File.WriteAllText(state, "{}");
        Reject(() => _ = new CommunityStore(root).Source);
        Require(File.ReadAllText(state) == "{}", "Se reemplazó una identidad dañada.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Se aceptaron datos comunitarios inválidos.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

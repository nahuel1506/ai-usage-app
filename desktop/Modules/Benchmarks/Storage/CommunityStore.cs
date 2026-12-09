using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Modules.Benchmarks.Storage;

internal sealed record CommunityImport(string Source, CommunityEntry[] Entries, int Duplicates);

internal sealed class CommunityStore(string dataDir)
{
    private const string Exchange = "quotalab.community.v1";
    private const string Local = "quotalab.community.local.v1";
    private const int FileLimit = 8 * 1024 * 1024;
    internal const int RowLimit = 5000;
    private const int StoreLimit = 8 * FileLimit;
    private const int StoreRows = 8 * RowLimit;
    private readonly string statePath = Path.GetFullPath(Path.Combine(dataDir, "community.json"));
    private sealed record Document(string Schema, string Source, CommunityEntry[] Entries);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        IgnoreReadOnlyProperties = true,
        MaxDepth = 6
    };

    internal string Source
    {
        get
        {
            using var guard = Lock();
            return OpenOrCreate().Source;
        }
    }

    internal (string Source, CommunityEntry[] Entries) Snapshot()
    {
        using var guard = Lock();
        var state = OpenOrCreate();
        return (state.Source, state.Entries);
    }

    internal CommunityEntry[] Read()
    {
        using var guard = Lock();
        return Load()?.Entries ?? [];
    }

    internal void Export(string path, IEnumerable<CommunityEntry> entries)
    {
        var target = Path.GetFullPath(path);
        if (target.Equals(statePath, StringComparison.OrdinalIgnoreCase) ||
            target.Equals(Path.Combine(Path.GetDirectoryName(statePath)!, "benchmarks.json"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Elegí otro archivo para compartir.");
        var source = Source;
        var rows = entries.Take(RowLimit + 1).ToArray();
        if (rows.Length is 0 or > RowLimit)
            throw new InvalidDataException("Elegí de 1 a 5000 corridas.");
        var clean = Merge(source, rows, [], 0);
        Save(target, new(Exchange, source, clean.Entries), FileLimit);
    }

    internal CommunityImport Preview(string path)
    {
        var file = Parse(path, Exchange, FileLimit, RowLimit);
        if (file.Entries.Length == 0) throw new InvalidDataException("El archivo no contiene corridas.");
        using var guard = Lock();
        return Check(OpenOrCreate(), new(file.Source, file.Entries, 0));
    }

    internal CommunityImport Import(CommunityImport preview)
    {
        // Confirm the reviewed snapshot, never a replacement file at the same path.
        using var guard = Lock();
        var state = OpenOrCreate();
        var result = Check(state, preview);
        if (result.Entries.Length > 0)
        {
            if (state.Entries.Length + result.Entries.Length > StoreRows)
                throw new InvalidDataException("Se alcanzó el límite de corridas comunitarias.");
            Save(statePath, state with { Entries = [.. state.Entries, .. result.Entries] }, StoreLimit);
        }
        return result;
    }

    private static CommunityImport Check(Document state, CommunityImport preview)
    {
        if (preview.Source == state.Source)
            throw new InvalidDataException("Este archivo pertenece a tu instalación.");
        if (!ValidSource(preview.Source) || preview.Entries is null || preview.Duplicates is < 0 or > RowLimit ||
            preview.Entries.Length > RowLimit - preview.Duplicates)
            throw new InvalidDataException("Importación comunitaria inválida.");
        return Merge(preview.Source, preview.Entries, state.Entries, preview.Duplicates);
    }

    private static CommunityImport Merge(string source, CommunityEntry[] incoming, CommunityEntry[] existing, int duplicates)
    {
        var known = existing.ToDictionary(r => r.Id);
        var added = new List<CommunityEntry>();
        foreach (var entry in incoming)
        {
            if (!CommunityRanking.IsValid(entry) || entry.Source != source)
                throw new InvalidDataException("Corrida inválida o de otro origen.");
            if (known.TryAdd(entry.Id, entry)) added.Add(entry);
            else if (known[entry.Id] == entry) duplicates++;
            else throw new InvalidDataException("Hay corridas distintas con el mismo identificador.");
        }
        return new(source, [.. added], duplicates);
    }

    internal int Clear() => RemoveWhere(_ => true);
    internal int Remove(string source) => RemoveWhere(e => e.Source == source);

    private int RemoveWhere(Func<CommunityEntry, bool> match)
    {
        using var guard = Lock();
        if (Load() is not { } state) return 0;
        var kept = state.Entries.Where(entry => !match(entry)).ToArray();
        var removed = state.Entries.Length - kept.Length;
        if (removed > 0) Save(statePath, state with { Entries = kept }, StoreLimit);
        return removed;
    }

    private Document OpenOrCreate()
    {
        if (Load() is { } state) return state;
        var created = new Document(Local, Guid.NewGuid().ToString("N"), []);
        Save(statePath, created, StoreLimit);
        return created;
    }

    private Document? Load()
    {
        Document state;
        try { state = Parse(statePath, Local, StoreLimit, StoreRows); }
        catch (FileNotFoundException) { return null; }
        var ids = new HashSet<string>();
        foreach (var entry in state.Entries)
            if (!CommunityRanking.IsValid(entry, requireCatalog: false) || entry.Source == state.Source || !ids.Add(entry.Id))
                throw new InvalidDataException("El registro comunitario local está dañado.");
        return state;
    }

    private static bool ValidSource(string? source) => source is { Length: 32 } &&
        source.All(char.IsAsciiHexDigitLower) && source.Any(c => c != '0');

    private static Document Parse(string path, string schema, int maxBytes, int maxRows)
    {
        using var file = File.OpenRead(path);
        var length = file.Length;
        if (length <= 0 || length > maxBytes)
            throw new InvalidDataException($"El archivo está vacío o supera los {maxBytes / 1024 / 1024} MiB.");
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        try
        {
            using var doc = JsonDocument.Parse(bytes, new() { MaxDepth = Json.MaxDepth, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("entries", out var rows) ||
                rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > maxRows ||
                root.Deserialize<Document>(Json) is not { } result || result.Schema != schema || !ValidSource(result.Source))
                throw new InvalidDataException("Formato, versión o cantidad de corridas no admitidos.");
            return result;
        }
        catch (JsonException) { throw new InvalidDataException("El JSON comunitario es inválido."); }
    }

    private static void Save(string path, Document document, int limit)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, Json);
        if (bytes.Length > limit) throw new InvalidDataException("Los datos comunitarios superan el tamaño permitido.");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(statePath + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (attempt < 100) { Thread.Sleep(25); }
        }
    }
}

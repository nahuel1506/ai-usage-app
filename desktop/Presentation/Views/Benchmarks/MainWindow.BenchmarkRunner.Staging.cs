using System.IO;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Benchmarks.Execution;

namespace QuotaLab;

// A prepared task is shared for the whole batch. Give each concurrent writer a private copy.
internal sealed class LibraryAttemptStage : IAsyncDisposable
{
    internal BenchmarkAttemptContext Context { get; }
    private readonly string? directory;

    private LibraryAttemptStage(BenchmarkAttemptContext context, string? directory = null)
    {
        Context = context;
        this.directory = directory;
    }

    // Files created by hard51.stage(). Never copy other attempts, cache files or pause flags.
    private static readonly string[] Hard51Files =
        ["SHA256SUMS", "instruction.md", "config.json", "test.sh", "parser.py", "run_script.sh", "test_patch.patch"];

    internal static async Task<LibraryAttemptStage> PrepareAsync(BenchmarkAttemptContext attempt, bool parallel,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!parallel) return new(attempt);
        var root = Path.Combine(attempt.StagedRoot, $"attempt-{Guid.NewGuid():N}");
        if (!attempt.Template.UsesDocker && !attempt.Template.IsHard51)
        {
            if (attempt.Provider != ProviderKind.Codex || attempt.Agent.HostSkillsCache is null) return new(attempt);
            // Codex discovery writes a temporary sibling file before replacing the cache.
            var agents = new Dictionary<ProviderKind, BenchmarkAgentCli>(attempt.Prereqs.Agents);
            var cache = Path.Combine(root, "codex-host-skills.json");
            agents[attempt.Provider] = attempt.Agent with { HostSkillsCache = cache };
            return new(attempt with { Prereqs = attempt.Prereqs with { Agents = agents } }, root);
        }

        return await Task.Run(() =>
        {
            Directory.CreateDirectory(root);
            try
            {
                if (attempt.Template.IsHard51)
                {
                    foreach (var name in Hard51Files)
                        Copy(new FileInfo(Path.Combine(attempt.StagedRoot, name)), root, token);
                    return new LibraryAttemptStage(attempt with { StagedRoot = root }, root);
                }

                // Harbor rewrites instruction.md with the attempt's nonce. Compose and agent limits stay read-only.
                var source = new DirectoryInfo(attempt.Harbor.TaskDirectory);
                if (!string.Equals(source.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetFullPath(attempt.StagedRoot)),
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("La tarea de Harbor debe estar dentro de la carpeta de preparación.");
                Copy(source, root, token);
                var harbor = attempt.Harbor with { TaskDirectory = Path.Combine(root, source.Name) };
                return new LibraryAttemptStage(attempt with { Prereqs = attempt.Prereqs with { Harbor = harbor } }, root);
            }
            catch
            {
                Cleanup(root);
                throw;
            }
        }, token);
    }

    private static void Copy(FileSystemInfo source, string parent, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!source.Exists || (source.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"No se pudo aislar {source.Name}. Falta el archivo de la prueba o es un enlace.");
        var target = Path.Combine(parent, source.Name);
        if (source is DirectoryInfo folder)
        {
            Directory.CreateDirectory(target);
            foreach (var child in folder.EnumerateFileSystemInfos()) Copy(child, target, token);
        }
        else File.Copy(source.FullName, target);
    }

    public ValueTask DisposeAsync() => directory is null ? default : new(Task.Run(() => Cleanup(directory)));

    private static void Cleanup(string path)
    {
        // The outer queue also removes its entire temporary staging area at the end.
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

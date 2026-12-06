using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace QuotaLab.Core.Config;

internal sealed record StorageStats(
    int RecordingFiles,
    long RecordingBytes,
    int BenchmarkCount,
    long BenchmarkBytes,
    int ArtifactItems,
    long ArtifactBytes)
{
    internal long TotalBytes => RecordingBytes + BenchmarkBytes + ArtifactBytes;
}

internal static class DataStorageService
{
    private static readonly string[] DataSubDirs = ["poc", "benchmark-artifacts", "benchmark-attempts", "benchmark-jobs", "config"];
    private static readonly string[] DataRootFiles = ["settings.json", "benchmarks.json", "pricing-cache.json", "quota-scope.key", "project-folders.json"];

    internal static StorageStats ComputeStats(string dataDir)
    {
        var pocDir = Path.Combine(dataDir, "poc");
        var (recFiles, recBytes) = MeasureDirectory(pocDir);

        var bmFile = Path.Combine(dataDir, "benchmarks.json");
        var bmBytes = File.Exists(bmFile) ? new FileInfo(bmFile).Length : 0L;
        var bmCount = CountBenchmarkEntries(bmFile);

        var artDir = Path.Combine(dataDir, "benchmark-artifacts");
        var attDir = Path.Combine(dataDir, "benchmark-attempts");
        var jobDir = Path.Combine(dataDir, "benchmark-jobs");
        var (artFiles, artBytes) = MeasureDirectory(artDir);
        var (attFiles, attBytes) = MeasureDirectory(attDir);
        var (jobFiles, jobBytes) = MeasureDirectory(jobDir);

        return new StorageStats(recFiles, recBytes, bmCount, bmBytes, artFiles + attFiles + jobFiles, artBytes + attBytes + jobBytes);
    }

    internal static string FormatBytes(long bytes)
    {
        var loc = CultureInfo.GetCultureInfo("es-AR");
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024L) return $"{(bytes / 1024.0).ToString("0.#", loc)} KB";
        if (bytes < 1024L * 1024L * 1024L) return $"{(bytes / (1024.0 * 1024.0)).ToString("0.##", loc)} MB";
        return $"{(bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.##", loc)} GB";
    }

    internal static int ExportBackupZip(string dataDir, string destinationZip)
    {
        var tmpZip = destinationZip + ".tmp";
        if (File.Exists(tmpZip)) File.Delete(tmpZip);
        var added = 0;

        using (var archive = ZipFile.Open(tmpZip, ZipArchiveMode.Create))
        {
            foreach (var fileName in DataRootFiles)
            {
                var full = Path.Combine(dataDir, fileName);
                if (!File.Exists(full)) continue;
                archive.CreateEntryFromFile(full, fileName, CompressionLevel.Optimal);
                added++;
            }

            foreach (var sub in new[] { "poc", "config" })
            {
                var dir = Path.Combine(dataDir, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (file.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var rel = Path.GetRelativePath(dataDir, file).Replace('\\', '/');
                    archive.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
                    added++;
                }
            }
        }

        if (File.Exists(destinationZip)) File.Delete(destinationZip);
        File.Move(tmpZip, destinationZip);
        return added;
    }

    internal static int ClearRecordings(string dataDir)
    {
        var pocDir = Path.Combine(dataDir, "poc");
        if (!Directory.Exists(pocDir)) return 0;
        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(pocDir, "*.jsonl", SearchOption.AllDirectories))
        {
            try { File.Delete(file); deleted++; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return deleted;
    }

    internal static int ClearBenchmarkArtifacts(string dataDir)
    {
        var deleted = 0;
        foreach (var sub in new[] { "benchmark-artifacts", "benchmark-jobs" })
        {
            var dir = Path.Combine(dataDir, sub);
            if (!Directory.Exists(dir)) continue;
            foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
            {
                try
                {
                    if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                    else File.Delete(entry);
                    deleted++;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return deleted;
    }

    internal static void CopyDataContents(string sourceDir, string targetDir, bool overwriteExisting = true, bool preferSourceScopeKey = false)
    {
        if (string.Equals(Path.GetFullPath(sourceDir).TrimEnd('\\', '/'),
            Path.GetFullPath(targetDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return;

        Directory.CreateDirectory(targetDir);
        foreach (var fileName in DataRootFiles)
        {
            var src = Path.Combine(sourceDir, fileName);
            var dst = Path.Combine(targetDir, fileName);
            if (!File.Exists(src)) continue;
            var shouldOverwrite = overwriteExisting || (preferSourceScopeKey && fileName.Equals("quota-scope.key", StringComparison.OrdinalIgnoreCase));
            if (!shouldOverwrite && File.Exists(dst)) continue;
            try { File.Copy(src, dst, overwrite: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        foreach (var sub in DataSubDirs)
        {
            var srcSub = Path.Combine(sourceDir, sub);
            if (!Directory.Exists(srcSub)) continue;
            CopyDirectoryRecursive(srcSub, Path.Combine(targetDir, sub), overwriteExisting);
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir, bool overwriteExisting = true)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            if (file.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;
            var name = Path.GetFileName(file);
            var dst = Path.Combine(targetDir, name);
            if (!overwriteExisting && File.Exists(dst))
            {
                if (!name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) continue;
                var dash = name.IndexOf('-');
                var mergedName = dash > 0
                    ? name[..dash] + "-0000-" + name[(dash + 1)..]
                    : "0000-" + name;
                dst = Path.Combine(targetDir, mergedName);
                if (File.Exists(dst)) continue;
            }
            try { File.Copy(file, dst, overwrite: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
            CopyDirectoryRecursive(dir, Path.Combine(targetDir, Path.GetFileName(dir)), overwriteExisting);
    }

    private static (int Files, long Bytes) MeasureDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        var count = 0;
        var bytes = 0L;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    bytes += new FileInfo(file).Length;
                    count++;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return (count, bytes);
    }

    private static int CountBenchmarkEntries(string filePath)
    {
        if (!File.Exists(filePath)) return 0;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(filePath));
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array ? doc.RootElement.GetArrayLength() : 0;
        }
        catch { return 0; }
    }
}

using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuotaLab.Core.Config;
using QuotaLab.Core.Formatting;

namespace QuotaLab.Modules.Collection;

/// <summary>
/// Downloads, SHA-256 verifies, safely extracts, smoke-tests, and atomically installs
/// official portable runtimes (Python, Node.js, uv/uvx) into %LOCALAPPDATA%\QuotaLab-Runtimes.
/// All endpoints, version selectors, allowed hosts, and size caps come from config/app-config.json.
/// </summary>
internal static class PortableRuntimeInstaller
{
    private static AppConfig.RuntimeSettings Config => AppConfig.Current.Runtimes;
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("QuotaLab/1.0");
        return client;
    }

    internal static async Task InstallPythonAsync(IProgress<string>? progress, CancellationToken token)
    {
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";
        var series = Regex.Escape(Config.PythonSeries);
        progress?.Report($"Consultando Python {Config.PythonSeries} standalone oficial…");

        var releaseJson = await GetStringSafeAsync(new Uri(Config.PythonReleaseApi), token).ConfigureAwait(false);

        string? assetName = null;
        string? assetUrl = null;
        string? sumsUrl = null;
        using (var doc = JsonDocument.Parse(releaseJson))
        {
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                var strippedPattern = new Regex($@"^cpython-{series}\.\d+\+\d+-{arch}-pc-windows-msvc-install_only_stripped\.tar\.gz$", RegexOptions.IgnoreCase);
                var fullPattern = new Regex($@"^cpython-{series}\.\d+\+\d+-{arch}-pc-windows-msvc-install_only\.tar\.gz$", RegexOptions.IgnoreCase);
                string? fallbackName = null;
                string? fallbackUrl = null;

                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
                    if (name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase))
                        sumsUrl = url;
                    else if (strippedPattern.IsMatch(name))
                    {
                        assetName = name;
                        assetUrl = url;
                    }
                    else if (fullPattern.IsMatch(name) && fallbackName is null)
                    {
                        fallbackName = name;
                        fallbackUrl = url;
                    }
                }
                assetName ??= fallbackName;
                assetUrl ??= fallbackUrl;
            }
        }

        if (string.IsNullOrEmpty(assetName) || string.IsNullOrEmpty(assetUrl) || string.IsNullOrEmpty(sumsUrl))
            throw new InvalidDataException($"No se encontró un paquete oficial de Python {Config.PythonSeries} para Windows.");

        progress?.Report("Leyendo firmas SHA-256 oficiales…");
        var sumsText = await GetStringSafeAsync(new Uri(sumsUrl), token).ConfigureAwait(false);
        var expectedSha = ParseSha256Line(sumsText, assetName)
            ?? throw new InvalidDataException($"No se encontró el hash SHA-256 para {assetName}.");

        var root = AppConfig.ManagedRuntimesRoot();
        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, ".staging-python-" + Guid.NewGuid().ToString("N")[..8]);
        var archiveFile = Path.Combine(root, ".dl-python-" + Guid.NewGuid().ToString("N")[..8] + ".tar.gz");
        Directory.CreateDirectory(staging);

        try
        {
            await DownloadAndVerifySha256Async(new Uri(assetUrl), archiveFile, expectedSha, $"Python {Config.PythonSeries}", progress, token).ConfigureAwait(false);
            progress?.Report($"Extrayendo Python {Config.PythonSeries} portable…");
            ExtractTarGzSafe(archiveFile, staging);

            var extractedRoot = File.Exists(Path.Combine(staging, "python", "python.exe"))
                ? Path.Combine(staging, "python")
                : File.Exists(Path.Combine(staging, "python.exe")) ? staging : null;
            if (extractedRoot is null)
                throw new InvalidDataException("El archivo de Python no contiene python.exe en la ruta esperada.");

            var probeVer = RuntimeManager.ProbeVersion(Path.Combine(extractedRoot, "python.exe"), "-c", "import sys, unittest; print(f'Python {sys.version_info[0]}.{sys.version_info[1]}.{sys.version_info[2]}')");
            if (string.IsNullOrWhiteSpace(probeVer) || !probeVer.StartsWith("Python 3.", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("El Python descargado no respondió correctamente en la comprobación local.");

            progress?.Report($"Finalizando instalación de Python {Config.PythonSeries}…");
            ReplaceDirectoryAtomic(extractedRoot, Path.Combine(root, "python"));
        }
        finally
        {
            TryDeleteFile(archiveFile);
            TryDeleteDirectory(staging);
        }
    }

    internal static async Task InstallNodeAsync(IProgress<string>? progress, CancellationToken token)
    {
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        progress?.Report("Consultando versión oficial LTS de Node.js…");

        var indexJson = await GetStringSafeAsync(new Uri(Config.NodeIndexUrl), token).ConfigureAwait(false);
        string? versionTag = null;
        using (var doc = JsonDocument.Parse(indexJson))
        {
            string? fallbackLts = null;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("lts", out var lts) || lts.ValueKind != JsonValueKind.String) continue;
                var ver = item.TryGetProperty("version", out var v) ? v.GetString() : null;
                if (string.IsNullOrWhiteSpace(ver)) continue;
                fallbackLts ??= ver;
                if (ver.StartsWith(Config.NodePreferredMajor, StringComparison.OrdinalIgnoreCase))
                {
                    versionTag = ver;
                    break;
                }
            }
            versionTag ??= fallbackLts;
        }
        if (string.IsNullOrWhiteSpace(versionTag))
            throw new InvalidDataException("No se pudo determinar la última versión LTS de Node.js.");

        var zipName = $"node-{versionTag}-win-{arch}.zip";
        var baseUrl = $"{Config.NodeDistBaseUrl.TrimEnd('/')}/{versionTag}/";
        progress?.Report($"Leyendo firmas SHA-256 de Node.js {versionTag}…");
        var sumsText = await GetStringSafeAsync(new Uri(baseUrl + "SHASUMS256.txt"), token).ConfigureAwait(false);
        var expectedSha = ParseSha256Line(sumsText, zipName)
            ?? throw new InvalidDataException($"No se encontró el hash SHA-256 para {zipName}.");

        var root = AppConfig.ManagedRuntimesRoot();
        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, ".staging-node-" + Guid.NewGuid().ToString("N")[..8]);
        var archiveFile = Path.Combine(root, ".dl-node-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
        Directory.CreateDirectory(staging);

        try
        {
            await DownloadAndVerifySha256Async(new Uri(baseUrl + zipName), archiveFile, expectedSha, $"Node.js {versionTag}", progress, token).ConfigureAwait(false);
            progress?.Report($"Extrayendo Node.js {versionTag} portable…");
            ExtractZipSafe(archiveFile, staging);

            var extractedRoot = FindDirContaining(staging, "node.exe")
                ?? throw new InvalidDataException("El archivo de Node.js no contiene node.exe.");

            var probeVer = RuntimeManager.ProbeVersion(Path.Combine(extractedRoot, "node.exe"), "--version");
            if (string.IsNullOrWhiteSpace(probeVer) || !probeVer.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("El ejecutable de Node.js descargado no respondió correctamente.");

            progress?.Report($"Finalizando instalación de Node.js {versionTag}…");
            ReplaceDirectoryAtomic(extractedRoot, Path.Combine(root, "node"));
        }
        finally
        {
            TryDeleteFile(archiveFile);
            TryDeleteDirectory(staging);
        }
    }

    internal static async Task InstallUvAsync(IProgress<string>? progress, CancellationToken token)
    {
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";
        var targetName = $"uv-{arch}-pc-windows-msvc.zip";
        var shaName = targetName + ".sha256";
        progress?.Report("Consultando última versión oficial de uv / uvx…");

        var releaseJson = await GetStringSafeAsync(new Uri(Config.UvReleaseApi), token).ConfigureAwait(false);

        string? assetUrl = null;
        string? shaUrl = null;
        using (var doc = JsonDocument.Parse(releaseJson))
        {
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
                    if (name.Equals(targetName, StringComparison.OrdinalIgnoreCase)) assetUrl = url;
                    else if (name.Equals(shaName, StringComparison.OrdinalIgnoreCase)) shaUrl = url;
                }
            }
        }
        if (string.IsNullOrEmpty(assetUrl) || string.IsNullOrEmpty(shaUrl))
            throw new InvalidDataException("No se encontró el paquete oficial de uv para Windows.");

        progress?.Report("Leyendo firma SHA-256 de uv…");
        var shaText = await GetStringSafeAsync(new Uri(shaUrl), token).ConfigureAwait(false);
        var expectedSha = ParseSha256Line(shaText, targetName)
            ?? ParseFirstHex64(shaText)
            ?? throw new InvalidDataException("El archivo SHA-256 de uv no es válido.");

        var root = AppConfig.ManagedRuntimesRoot();
        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, ".staging-uv-" + Guid.NewGuid().ToString("N")[..8]);
        var archiveFile = Path.Combine(root, ".dl-uv-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
        Directory.CreateDirectory(staging);

        try
        {
            await DownloadAndVerifySha256Async(new Uri(assetUrl), archiveFile, expectedSha, "uv / uvx", progress, token).ConfigureAwait(false);
            progress?.Report("Extrayendo uv / uvx portable…");
            ExtractZipSafe(archiveFile, staging);

            var extractedRoot = FindDirContaining(staging, "uvx.exe")
                ?? throw new InvalidDataException("El archivo de uv no contiene uvx.exe.");

            var probeVer = RuntimeManager.ProbeVersion(Path.Combine(extractedRoot, "uvx.exe"), "--version");
            if (string.IsNullOrWhiteSpace(probeVer))
                throw new InvalidOperationException("El ejecutable de uvx descargado no respondió correctamente.");

            progress?.Report("Finalizando instalación de uv / uvx…");
            ReplaceDirectoryAtomic(extractedRoot, Path.Combine(root, "uv"));
        }
        finally
        {
            TryDeleteFile(archiveFile);
            TryDeleteDirectory(staging);
        }
    }

    private static void ValidateDownloadUri(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            throw new InvalidDataException($"URL de descarga no permitida: {uri}");
        var hostOk = Config.AllowedDownloadHosts.Any(h => uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase));
        if (!hostOk)
            throw new InvalidDataException($"Origen de descarga no autorizado: {uri.Host}");
    }

    private static async Task<HttpResponseMessage> SendWithAllowedRedirectsAsync(Uri uri, HttpCompletionOption completion, CancellationToken token)
    {
        var current = uri;
        for (var hops = 0; hops < 6; hops++)
        {
            ValidateDownloadUri(current);
            var response = await Http.GetAsync(current, completion, token).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } loc)
            {
                var next = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                response.Dispose();
                current = next;
                continue;
            }
            response.EnsureSuccessStatusCode();
            return response;
        }
        throw new InvalidDataException("Demasiadas redirecciones al descargar el entorno portable.");
    }

    private static async Task<string> GetStringSafeAsync(Uri uri, CancellationToken token)
    {
        using var response = await SendWithAllowedRedirectsAsync(uri, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    private static async Task DownloadAndVerifySha256Async(
        Uri uri,
        string destFile,
        string expectedSha256,
        string label,
        IProgress<string>? progress,
        CancellationToken token)
    {
        var maxArchive = Config.MaxArchiveBytes;
        using var response = await SendWithAllowedRedirectsAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        var expectedBytes = response.Content.Headers.ContentLength;
        if (expectedBytes.HasValue && expectedBytes.Value > maxArchive)
            throw new InvalidDataException($"El paquete de {label} supera el tamaño máximo permitido.");

        progress?.Report($"Descargando {label}…");
        await using var file = new FileStream(destFile, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true);
        await using var data = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[81920];
        var lastPct = -1;
        while (await data.ReadAsync(buffer, token).ConfigureAwait(false) is var count && count > 0)
        {
            if (file.Position + count > maxArchive)
                throw new InvalidDataException($"La descarga de {label} superó el tamaño máximo permitido.");
            await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (expectedBytes is > 0)
            {
                var pct = (int)Math.Clamp(file.Position * 100 / expectedBytes.Value, 0, 100);
                if (pct >= lastPct + 3 || pct == 100)
                {
                    lastPct = pct;
                    var mbDone = Formatters.Fixed(file.Position / (1024d * 1024d), "0.#");
                    var mbTotal = Formatters.Fixed(expectedBytes.Value / (1024d * 1024d), "0.#");
                    progress?.Report($"Descargando {label}… {pct} % ({mbDone}/{mbTotal} MB)");
                }
            }
        }

        progress?.Report($"Verificando firma SHA-256 de {label}…");
        file.Position = 0;
        var actualSha = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
        if (!actualSha.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"El hash SHA-256 de {label} no coincide con la publicación oficial.");
    }

    private static string? ParseSha256Line(string content, string fileName)
    {
        foreach (var raw in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            var m = Regex.Match(line, @"^([a-fA-F0-9]{64})\s+\*?(.+)$");
            if (!m.Success) continue;
            var name = m.Groups[2].Value.Trim();
            if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(name).Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return m.Groups[1].Value;
            }
        }
        return null;
    }

    private static string? ParseFirstHex64(string content)
    {
        var m = Regex.Match(content, @"\b([a-fA-F0-9]{64})\b");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static void ExtractTarGzSafe(string archivePath, string destDir)
    {
        var maxExtracted = Config.MaxExtractedBytes;
        var destRoot = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        long totalBytes = 0;
        using var fs = File.OpenRead(archivePath);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var reader = new TarReader(gz);
        while (reader.GetNextEntry() is { } entry)
        {
            var name = entry.Name.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(name)) continue;
            var target = Path.GetFullPath(Path.Combine(destRoot, name));
            if (!target.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Entrada tar fuera del destino: {entry.Name}");

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
            }
            else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                totalBytes += Math.Max(0, entry.Length);
                if (totalBytes > maxExtracted)
                    throw new InvalidDataException("El archivo comprimido supera el límite de extracción.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
        }
    }

    private static void ExtractZipSafe(string archivePath, string destDir)
    {
        var maxExtracted = Config.MaxExtractedBytes;
        var destRoot = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        long totalBytes = 0;
        using var zip = ZipFile.OpenRead(archivePath);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(name)) continue;
            var target = Path.GetFullPath(Path.Combine(destRoot, name));
            if (!target.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Entrada zip fuera del destino: {entry.FullName}");

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
            }
            else
            {
                totalBytes += Math.Max(0, entry.Length);
                if (totalBytes > maxExtracted)
                    throw new InvalidDataException("El archivo zip supera el límite de extracción.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
        }
    }

    private static string? FindDirContaining(string root, string fileName)
    {
        if (File.Exists(Path.Combine(root, fileName))) return root;
        foreach (var file in Directory.EnumerateFiles(root, fileName, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }))
            return Path.GetDirectoryName(file);
        return null;
    }

    private static void ReplaceDirectoryAtomic(string sourceDir, string targetDir)
    {
        var backup = targetDir + ".old-" + Guid.NewGuid().ToString("N")[..6];
        var hadOld = Directory.Exists(targetDir);
        if (hadOld) Directory.Move(targetDir, backup);
        try
        {
            Directory.Move(sourceDir, targetDir);
            if (hadOld) TryDeleteDirectory(backup);
        }
        catch
        {
            if (hadOld && Directory.Exists(backup) && !Directory.Exists(targetDir))
            {
                try { Directory.Move(backup, targetDir); } catch { }
            }
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}

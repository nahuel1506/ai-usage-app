using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using QuotaLab.Core.Config;
using QuotaLab.Core.Json;

namespace QuotaLab.Modules.Updates;

internal sealed record ReleaseAsset(
    Version Version,
    Uri Url,
    string Sha256,
    long Size,
    string? ReleaseNotes = null,
    Uri? ReleasePageUrl = null);
internal sealed record PreparedUpdate(ReleaseAsset Asset, string Path);
internal enum UpdateCheckStatus { UpToDate, UpdateAvailable, Error }
internal sealed record UpdateCheckResult(UpdateCheckStatus Status, ReleaseAsset? Asset = null, string? ErrorMessage = null);

internal static class AppUpdates
{
    internal const string ApplyArgument = "--apply-app-update";
    internal const string StartupSignalArgument = "--app-update-started";
    private const string StartupSignalPrefix = @"Local\QuotaLab-Update-";
    private static AppConfig.UpdateSettings Config => AppConfig.Current.Updates;
    private static string[] Repositories => Config.Repositories;
    private static long MaxPackageBytes => Config.MaxPackageBytes;
    private static readonly object EtagGate = new();
    private static string? cachedRepo;
    private static string? cachedEtag;
    private static ReleaseAsset? cachedRelease;
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(Math.Clamp(AppConfig.Current.Updates.ApiTimeoutSeconds, 5, 180)),
        MaxResponseContentBufferSize = 2 * 1024 * 1024,
    };

    internal static Version CurrentVersion { get; } =
        ThreePartVersion(typeof(AppUpdates).Assembly.GetName().Version ?? new Version(1, 0, 0));

    private static Version ThreePartVersion(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));
    private static string UpdatesFolder => Path.Combine(AppConfig.DefaultDataDir(), "updates");

    internal static async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellation)
    {
        foreach (var repo in Repositories)
        {
            string? etag;
            lock (EtagGate) etag = string.Equals(cachedRepo, repo, StringComparison.OrdinalIgnoreCase) ? cachedEtag : null;

            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
            request.Headers.UserAgent.ParseAdd($"QuotaLab/{CurrentVersion}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            if (!string.IsNullOrEmpty(etag))
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);

            try
            {
                using var response = await Http.SendAsync(request, cancellation);
                if (response.StatusCode == HttpStatusCode.NotModified)
                {
                    ReleaseAsset? cached;
                    lock (EtagGate) cached = cachedRelease;
                    return cached is not null && cached.Version > CurrentVersion
                        ? new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, cached)
                        : new UpdateCheckResult(UpdateCheckStatus.UpToDate);
                }
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    // Before the GitHub repository rename takes effect, fall back to the legacy slug.
                    continue;
                }
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                    return new UpdateCheckResult(UpdateCheckStatus.Error, ErrorMessage: "Límite de consultas de GitHub alcanzado. Reintentá en unos minutos.");
                if (!response.IsSuccessStatusCode)
                    return new UpdateCheckResult(UpdateCheckStatus.Error, ErrorMessage: $"GitHub respondió HTTP {(int)response.StatusCode}.");

                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation));
                var selected = SelectRelease(json.RootElement, CurrentVersion);
                var responseEtag = response.Headers.ETag?.ToString();
                lock (EtagGate)
                {
                    cachedRepo = repo;
                    cachedEtag = string.IsNullOrWhiteSpace(responseEtag) ? null : responseEtag;
                    cachedRelease = selected;
                }
                return selected is not null
                    ? new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, selected)
                    : new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, ErrorMessage: "Tiempo agotado al consultar GitHub.");
            }
            catch (HttpRequestException)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, ErrorMessage: "Sin conexión para comprobar actualizaciones.");
            }
            catch (JsonException)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, ErrorMessage: "Respuesta inválida al consultar actualizaciones.");
            }
        }

        lock (EtagGate) { cachedRepo = null; cachedEtag = null; cachedRelease = null; }
        return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
    }

    internal static ReleaseAsset? SelectRelease(JsonElement release, Version current)
    {
        var tag = release.Text("tag_name");
        if (tag is null || release.Get("draft").ValueKind != JsonValueKind.False ||
            release.Get("prerelease").ValueKind != JsonValueKind.False ||
            !Version.TryParse(tag.StartsWith('v') ? tag[1..] : tag, out var version) ||
            version.Build < 0 || version.Revision >= 0 || version <= ThreePartVersion(current))
            return null;

        var rawNotes = release.Text("body")?.Trim();
        if (rawNotes is { Length: > 12_000 }) rawNotes = rawNotes[..12_000].TrimEnd() + "\n…";
        Uri? pageUrl = null;
        if (release.Text("html_url") is { } rawHtml &&
            Uri.TryCreate(rawHtml, UriKind.Absolute, out var parsedHtml) &&
            parsedHtml.Scheme == Uri.UriSchemeHttps &&
            parsedHtml.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
            Repositories.Any(repo => parsedHtml.AbsolutePath.StartsWith($"/{repo}/releases/", StringComparison.OrdinalIgnoreCase)))
        {
            pageUrl = parsedHtml;
        }
        var preferArm64 = RuntimeInformation.OSArchitecture == Architecture.Arm64
            || RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        var rawCandidates = preferArm64
            ? new[] { Config.Arm64PackageName, Config.PackageName, Config.LegacyPackageName }
            : new[] { Config.PackageName, Config.LegacyPackageName };
        var candidates = rawCandidates
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var packageName in candidates)
        {
            foreach (var asset in release.Rows("assets"))
            {
                var downloadUrl = asset.Text("browser_download_url");
                if (asset.Text("name") != packageName || asset.Text("state") != "uploaded" ||
                    downloadUrl is null ||
                    !Repositories.Any(repo => string.Equals(downloadUrl, $"https://github.com/{repo}/releases/download/{tag}/{packageName}", StringComparison.OrdinalIgnoreCase)) ||
                    asset.Text("digest") is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                    !digest[7..].All(Uri.IsHexDigit) ||
                    asset.Count("size") is not long size || size <= 0 || size > MaxPackageBytes)
                    continue;
                return new ReleaseAsset(version, new Uri(downloadUrl), digest[7..].ToUpperInvariant(), size, rawNotes, pageUrl);
            }
        }
        return null;
    }

    internal static async Task<PreparedUpdate> PrepareAsync(ReleaseAsset asset, CancellationToken cancellation, IProgress<int>? progress = null)
    {
        var folder = UpdatesFolder;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, asset.Sha256 + ".exe");
        var pending = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromMinutes(Math.Clamp(Config.DownloadTimeoutMinutes, 1, 60)));
        var token = limit.Token;
        if (File.Exists(path) && await IsPackageValidAsync(path, asset.Size, asset.Sha256, token) &&
            FileVersion(path) == asset.Version)
        {
            progress?.Report(100);
            return new PreparedUpdate(asset, path);
        }

        try
        {
            using var download = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, token);
            download.EnsureSuccessStatusCode();
            if (download.RequestMessage?.RequestUri is not { Scheme: "https" } final ||
                !Config.AllowedDownloadHosts.Any(h => final.Host.Equals(h, StringComparison.OrdinalIgnoreCase)) ||
                (download.Content.Headers.ContentLength is { } length && length != asset.Size))
                throw new InvalidDataException("La descarga no coincide con el archivo de la versión.");

            await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await using (var response = await download.Content.ReadAsStreamAsync(token))
            {
                var buffer = new byte[81920];
                long received = 0;
                int lastPercent = -1;
                progress?.Report(0);
                while (await response.ReadAsync(buffer, token) is var count && count > 0)
                {
                    received += count;
                    if (received > asset.Size) throw new InvalidDataException("La actualización excede el tamaño informado.");
                    await file.WriteAsync(buffer.AsMemory(0, count), token);
                    if (asset.Size > 0)
                    {
                        var percent = (int)Math.Clamp(received * 100L / asset.Size, 0, 100);
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            progress?.Report(percent);
                        }
                    }
                }
            }
            if (!await IsPackageValidAsync(pending, asset.Size, asset.Sha256, token) ||
                FileVersion(pending) != asset.Version)
                throw new InvalidDataException("La actualización no coincide con su versión oficial.");
            File.Move(pending, path, overwrite: true);
            return new PreparedUpdate(asset, path);
        }
        finally
        {
            TryDelete(pending);
        }
    }

    internal static async Task LaunchInstallerAsync(PreparedUpdate update, CancellationToken cancellation)
    {
        var target = Environment.ProcessPath ?? throw new InvalidOperationException("No se encontró el ejecutable en uso.");
        var pending = Path.Combine(Path.GetDirectoryName(target)!, $".quotalab-update-{Guid.NewGuid():N}.exe");
        var helper = Path.Combine(UpdatesFolder, $"apply-{Guid.NewGuid():N}.exe");
        try
        {
            await Task.Run(() =>
            {
                File.Copy(update.Path, pending);
                File.Copy(target, helper);
            }, cancellation);
            if (!await IsPackageValidAsync(pending, update.Asset.Size, update.Asset.Sha256, cancellation))
                throw new InvalidDataException("La actualización preparada cambió.");
            var start = new ProcessStartInfo(helper) { UseShellExecute = false, CreateNoWindow = true };
            using var current = Process.GetCurrentProcess();
            foreach (var arg in new[] { ApplyArgument, Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), target, pending,
                update.Asset.Version.ToString(), update.Asset.Size.ToString(CultureInfo.InvariantCulture), update.Asset.Sha256 })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar la actualización.");
        }
        catch
        {
            TryDelete(helper);
            TryDelete(pending);
            throw;
        }
    }

    internal static async Task ApplyAsync(string[] args)
    {
        if (args.Length != 8 || !int.TryParse(args[1], out var parentId) || !long.TryParse(args[2], out var parentStart) ||
            !Path.IsPathFullyQualified(args[3]) || !Path.IsPathFullyQualified(args[4]) ||
            !Version.TryParse(args[5], out var version) || !long.TryParse(args[6], out var size) ||
            size <= 0 || size > MaxPackageBytes)
            throw new InvalidDataException("Datos de actualización incompletos.");

        var target = Path.GetFullPath(args[3]);
        var pending = Path.GetFullPath(args[4]);
        var dir = Path.GetDirectoryName(target);
        var pendingName = Path.GetFileName(pending);
        if (!string.Equals(dir, Path.GetDirectoryName(pending), StringComparison.OrdinalIgnoreCase) ||
            (!pendingName.StartsWith(".quotalab-update-", StringComparison.OrdinalIgnoreCase) &&
             !pendingName.StartsWith(".aiusage-update-", StringComparison.OrdinalIgnoreCase)) ||
            !await IsPackageValidAsync(pending, size, args[7], CancellationToken.None) || FileVersion(pending) != version)
            throw new InvalidDataException("El archivo preparado no es válido.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var parent = FindParent(parentId);
        if (parent is { HasExited: false } && parent.StartTime.ToUniversalTime().Ticks == parentStart)
        {
            if (!string.Equals(parent.MainModule?.FileName, target, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("La aplicación en ejecución cambió.");
            await parent.WaitForExitAsync(timeout.Token);
        }
        if (FileVersion(target) >= version) throw new InvalidDataException("La aplicación ya tiene esa versión o una posterior.");

        var backup = pending + ".previous.exe";
        var signal = StartupSignalPrefix + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, signal);
        try
        {
            File.Replace(pending, target, backup);
            try
            {
                using var updated = Restart(target, signal);
                // A successful Process.Start does not mean the runtime or main window loaded.
                var startup = Stopwatch.StartNew();
                while (!ready.WaitOne(0) && !updated.HasExited && startup.Elapsed < TimeSpan.FromSeconds(45))
                    await Task.Delay(250);
                if (ready.WaitOne(0))
                {
                    TryDelete(backup);
                    TryDelete(Path.Combine(UpdatesFolder, args[7].ToUpperInvariant() + ".exe"));
                }
                else if (updated.HasExited)
                {
                    throw new InvalidOperationException("La nueva versión se cerró antes de iniciar.");
                }
                // On timeout the older executable remains available for recovery.
            }
            catch
            {
                File.Replace(backup, target, null);
                throw;
            }
        }
        catch
        {
            using var restarted = Restart(target);
            throw;
        }
        finally
        {
            TryDelete(pending);
        }
    }

    internal static void SignalStarted(string? signal)
    {
        if (signal is null || !signal.StartsWith(StartupSignalPrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(signal[StartupSignalPrefix.Length..], "N", out _)) return;
        if (EventWaitHandle.TryOpenExisting(signal, out var ready))
        {
            using (ready) ready.Set();
        }
    }

    internal static void RemoveOldHelpers()
    {
        if (!Directory.Exists(UpdatesFolder)) return;
        // A currently running helper is held open by Windows and can be removed at a later start.
        foreach (var helper in Directory.EnumerateFiles(UpdatesFolder, "apply-*.exe"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(helper)[6..], "N", out _) &&
                File.GetCreationTimeUtc(helper) < DateTime.UtcNow.AddMinutes(-5))
                TryDelete(helper);
    }

    private static Process? FindParent(int pid)
    {
        try { return Process.GetProcessById(pid); }
        catch (ArgumentException) { return null; }
    }

    private static async Task<bool> IsPackageValidAsync(string path, long size, string checksum, CancellationToken cancellation)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return stream.Length == size && Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellation))
            .Equals(checksum, StringComparison.OrdinalIgnoreCase);
    }

    private static Version FileVersion(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }

    private static Process Restart(string target, string? signal = null)
    {
        var start = new ProcessStartInfo(target)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(target)!,
        };
        if (signal is not null)
        {
            start.ArgumentList.Add(StartupSignalArgument);
            start.ArgumentList.Add(signal);
        }
        return Process.Start(start) ?? throw new InvalidOperationException("No se pudo volver a abrir la aplicación.");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

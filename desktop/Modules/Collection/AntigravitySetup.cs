using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using AIUsage.Core.Config;

namespace AIUsage.Modules.Collection;

internal static class AntigravitySetup
{
    private const string ManifestRoot = "https://antigravity-cli-auto-updater-974169037036.us-central1.run.app/manifests/";
    private const long MaxCliBytes = 256 * 1024 * 1024;
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(3),
        MaxResponseContentBufferSize = 64 * 1024,
    };

    internal static string? FindDesktop()
    {
        foreach (var name in new[] { "Antigravity", "Antigravity IDE" })
        {
            var exe = name + ".exe";
            var paths = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", name, exe),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), name, exe),
                AppConfig.FindOnPath(exe),
            };
            if (Array.Find(paths, File.Exists) is { } path) return path;
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.MainModule?.FileName is { } running && File.Exists(running)) return running;
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
        }
        return null;
    }

    internal static async Task InstallCliAsync(CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        var token = limit.Token;
        var architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
        var manifest = await Http.GetStringAsync($"{ManifestRoot}windows_{architecture}.json", token);
        using var json = JsonDocument.Parse(manifest);
        var root = json.RootElement;
        if (!root.TryGetProperty("url", out var url) ||
            !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host != "storage.googleapis.com" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            !uri.AbsolutePath.StartsWith("/antigravity-public/antigravity-cli/", StringComparison.Ordinal) ||
            !root.TryGetProperty("sha512", out var checksum) || checksum.GetString() is not { Length: 128 } expected)
            throw new InvalidDataException("El manifiesto de Antigravity no es válido.");

        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin");
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "agy.exe");
        var pending = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is <= 0 or > MaxCliBytes)
                throw new InvalidDataException("El archivo de Antigravity tiene un tamaño inesperado.");
            await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true))
            await using (var data = await response.Content.ReadAsStreamAsync(token))
            {
                var buffer = new byte[81920];
                while (await data.ReadAsync(buffer, token) is var count && count > 0)
                {
                    if (file.Position + count > MaxCliBytes)
                        throw new InvalidDataException("El archivo de Antigravity supera el tamaño permitido.");
                    await file.WriteAsync(buffer.AsMemory(0, count), token);
                }
                file.Position = 0;
                var actual = Convert.ToHexString(await SHA512.HashDataAsync(file, token));
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("La descarga de Antigravity no coincide con su versión oficial.");
            }
            await VerifyPublisherAsync(pending, token);
            try { File.Move(pending, target); }
            catch (IOException) when (File.Exists(target)) { }
        }
        finally
        {
            if (File.Exists(pending)) File.Delete(pending);
        }
    }

    private static async Task VerifyPublisherAsync(string path, CancellationToken cancellation)
    {
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var start = new ProcessStartInfo(shell) { CreateNoWindow = true, UseShellExecute = false };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("""
            $signature = Get-AuthenticodeSignature -LiteralPath $env:AIUSAGE_AGY_VERIFY
            if ($signature.Status -ne 'Valid' -or
                $signature.SignerCertificate.GetNameInfo('SimpleName', $false) -cne 'Google LLC') { exit 1 }
            """);
        start.Environment["AIUSAGE_AGY_VERIFY"] = path;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo verificar la firma de Antigravity.");
        try { await process.WaitForExitAsync(cancellation); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            throw;
        }
        if (process.ExitCode != 0) throw new InvalidDataException("La firma del ejecutable de Antigravity no es válida.");
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using QuotaLab.Core.Config;

namespace QuotaLab.Modules.Collection;

internal static class AntigravitySetup
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(10),
        MaxResponseContentBufferSize = 256 * 1024,
    };

    internal static async Task InstallCliAsync(CancellationToken cancellation, IProgress<string>? progress = null)
    {
        var toolCfg = AppConfig.Current.Tools;
        var manifestRoot = toolCfg.AgyManifestRoot.TrimEnd('/') + "/";
        var allowedHost = toolCfg.AgyAllowedHost;
        var allowedPrefix = toolCfg.AgyAllowedPathPrefix;
        var expectedPublisher = toolCfg.AgyExpectedPublisher;
        var maxCliBytes = Math.Max(512L * 1024 * 1024, toolCfg.AgyMaxDownloadBytes);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        var token = limit.Token;

        progress?.Report("Consultando versión oficial de Antigravity…");
        var architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
        var manifest = await Http.GetStringAsync($"{manifestRoot}windows_{architecture}.json", token);
        using var json = JsonDocument.Parse(manifest);
        var root = json.RootElement;
        if (!root.TryGetProperty("url", out var url) ||
            !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals(allowedHost, StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            !uri.AbsolutePath.StartsWith(allowedPrefix, StringComparison.Ordinal) ||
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
            var expectedBytes = response.Content.Headers.ContentLength;
            if (expectedBytes is <= 0 || expectedBytes > maxCliBytes)
                throw new InvalidDataException("El archivo de Antigravity tiene un tamaño inesperado.");

            progress?.Report("Descargando la herramienta oficial de Google…");
            await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true))
            await using (var data = await response.Content.ReadAsStreamAsync(token))
            {
                var buffer = new byte[81920];
                var lastPct = -1;
                while (await data.ReadAsync(buffer, token) is var count && count > 0)
                {
                    if (file.Position + count > maxCliBytes)
                        throw new InvalidDataException("El archivo de Antigravity supera el tamaño permitido.");
                    await file.WriteAsync(buffer.AsMemory(0, count), token);
                    if (expectedBytes is > 0)
                    {
                        var pct = (int)Math.Clamp(file.Position * 100 / expectedBytes.Value, 0, 100);
                        if (pct >= lastPct + 2 || pct == 100)
                        {
                            lastPct = pct;
                            var mbDone = file.Position / (1024d * 1024d);
                            var mbTotal = expectedBytes.Value / (1024d * 1024d);
                            progress?.Report($"Descargando herramienta oficial… {pct} % ({mbDone:0}/{mbTotal:0} MB)");
                        }
                    }
                }
                progress?.Report("Verificando integridad (SHA-512)…");
                file.Position = 0;
                var actual = Convert.ToHexString(await SHA512.HashDataAsync(file, token));
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("La descarga de Antigravity no coincide con su versión oficial.");
            }
            progress?.Report("Verificando firma digital de Google…");
            await VerifyPublisherAsync(pending, expectedPublisher, token);
            try { File.Move(pending, target, overwrite: true); }
            catch (IOException) when (File.Exists(target)) { }
        }
        finally
        {
            if (File.Exists(pending)) File.Delete(pending);
        }
    }

    private static async Task VerifyPublisherAsync(string path, string expectedPublisher, CancellationToken cancellation)
    {
        var winPs = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var shell = File.Exists(winPs) ? winPs : (AppConfig.FindOnPath("pwsh.exe") ?? "powershell.exe");
        var start = new ProcessStartInfo(shell) { CreateNoWindow = true, UseShellExecute = false };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-ExecutionPolicy");
        start.ArgumentList.Add("Bypass");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("""
            $signature = Get-AuthenticodeSignature -LiteralPath $env:QUOTALAB_AGY_VERIFY
            if ($signature.Status -ne 'Valid' -or
                $signature.SignerCertificate.GetNameInfo('SimpleName', $false) -cne $env:QUOTALAB_AGY_PUBLISHER) { exit 1 }
            """);
        start.Environment["QUOTALAB_AGY_VERIFY"] = path;
        start.Environment["QUOTALAB_AGY_PUBLISHER"] = expectedPublisher;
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

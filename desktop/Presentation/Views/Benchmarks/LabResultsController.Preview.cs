using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using QuotaLab.Modules.Benchmarks.Execution;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabResultsController
{
    private readonly List<(LabPreview Session, Process Browser)> previews = [];
    private CancellationTokenSource? previewCancellation;

    private void LeaveView(object sender, RoutedEventArgs e) => StopPreviews();
    private void StopClicked(object sender, RoutedEventArgs e) => StopPreviews();

    internal void StopPreviews()
    {
        var pending = previewCancellation;
        previewCancellation = null;
        pending?.Cancel();
        pending?.Dispose();
        foreach (var (session, browser) in previews)
        {
            try { if (!browser.HasExited) browser.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            session.Dispose();
        }
        previews.Clear();
        view.Captures.Clear();
        view.Stop.Content = "Detener";
        view.Stop.IsEnabled = false;
        view.PreviewState.Text = "Cada versión se inicia en una copia nueva. Para capturar, la imagen necesita Firefox o Chromium.";
    }

    private void RefreshPreviewActions()
    {
        var left = view.LeftPicker.SelectedItem as Proposal;
        var right = view.RightPicker.SelectedItem as Proposal;
        view.OpenLeft.Content = $"Solo {left?.Slot}";
        view.OpenRight.Content = $"Solo {right?.Slot}";
        view.OpenLeft.IsEnabled = left is { Failed: false };
        view.OpenRight.IsEnabled = right is { Failed: false };
        view.OpenRight.Visibility = right == null ? Visibility.Collapsed : Visibility.Visible;
        view.CapturePair.IsEnabled = view.OpenPair.IsEnabled = view.OpenLeft.IsEnabled && view.OpenRight.IsEnabled;
    }

    private async void StartPreview(object sender, RoutedEventArgs e)
    {
        var selected = new[] { sender == view.OpenRight ? null : view.LeftPicker.SelectedItem,
            sender == view.OpenLeft ? null : view.RightPicker.SelectedItem }.OfType<Proposal>().Where(p => !p.Failed).ToArray();
        bool capture = sender == view.CapturePair;
        if (selected.Length == 0 || capture && selected.Length != 2) return;
        StopPreviews();
        var cancellation = previewCancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        view.Stop.IsEnabled = true;
        var id = current.Id;
        var source = current.Spec.Source;
        var size = view.Viewport.SelectedIndex;
        try
        {
            if (capture)
            {
                await CapturePairAsync(id, selected, size, token);
                return;
            }
            for (int i = 0; i < selected.Length; i++)
            {
                var slot = selected[i].Slot;
                view.PreviewState.Text = $"Preparando {slot} en un entorno independiente…";
                var session = await service.PreviewAsync(id, slot, token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var browser = LabExternalWindows.Preview(session.Url, size, i, selected.Length, source,
                        () => view.Dispatcher.InvokeAsync(() => BrowserClosed(session)));
                    previews.Add((session, browser));
                    view.Stop.IsEnabled = true;
                }
                catch
                {
                    session.Dispose();
                    throw;
                }
            }
            view.PreviewState.Text = $"En Edge · {string.Join("   |   ", selected.Select(p => p.Label))}. Volvé a abrir para reiniciar las copias.";
        }
        catch (Exception error)
        {
            if (previewCancellation != cancellation) return;
            StopPreviews();
            view.PreviewState.Text = !Blind ? error.Message : capture
                ? "Falló la captura. Revisá el inicio, el puerto y el navegador de la imagen, o usá Comparar en Edge."
                : "No se pudo iniciar la vista previa. Verificá el comando de inicio, el puerto y la disponibilidad de Edge.";
        }
    }

    private async Task CapturePairAsync(string id, Proposal[] selected, int size, CancellationToken token)
    {
        var images = new List<BitmapSource>();
        foreach (var proposal in selected)
        {
            view.PreviewState.Text = $"Capturando {proposal.Label} en una copia aislada…";
            var png = await service.CaptureAsync(id, proposal.Slot, size, token);
            token.ThrowIfCancellationRequested();
            if (png is null)
            {
                StopPreviews();
                view.PreviewState.Text = "La imagen de este experimento necesita Firefox o Chromium para capturar. Podés comparar en Edge.";
                return;
            }
            using var stream = new MemoryStream(png, writable: false);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            images.Add(decoder.Frames[0]);
        }
        var left = images[0];
        view.Captures.ShowPair(selected[0].Label, left, selected[1].Label, images[1]);
        view.Stop.Content = "Cerrar capturas";
        view.PreviewState.Text = $"Página inicial · {left.PixelWidth} × {left.PixelHeight} px · Desplazamiento compartido";
    }

    private void BrowserClosed(LabPreview session)
    {
        var index = previews.FindIndex(item => ReferenceEquals(item.Session, session));
        if (index < 0) return;
        previews.RemoveAt(index);
        session.Dispose();
        view.PreviewState.Text = previews.Count == 0 ? "Vista previa cerrada." : "Queda una vista abierta en Edge.";
        view.Stop.IsEnabled = previews.Count > 0;
    }
}

// The source tree is never the working directory. Both viewers start with fresh,
// independent profiles and a trusted executable path rather than a project command.
internal static class LabExternalWindows
{
    // /d disables cmd's AutoRun. No text from the project or the model goes on the command line.
    internal static ProcessStartInfo CopyTerminal(string folder)
    {
        if (folder.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException("Para abrir una terminal, guardá las copias en una unidad con letra.");
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = true, WorkingDirectory = folder, Arguments = "/d"
        };
    }

    internal static Process Preview(Uri url, int viewport, int side, int count, string source, Action onExit)
    {
        if (!url.IsAbsoluteUri || url.Scheme != "http" || url.Host != "127.0.0.1" || url.Port < 1024
            || !string.IsNullOrEmpty(url.UserInfo))
            throw new InvalidOperationException("La dirección de vista previa no es local.");
        var edge = Installed("Microsoft", "Edge", "Application", "msedge.exe");
        var area = SystemParameters.WorkArea;
        int maxWidth = (int)area.Width / count;
        int width = Math.Min(viewport switch { 1 => 768, 2 => 390, _ => maxWidth }, maxWidth);
        int height = Math.Min(viewport switch { 1 => 1024, 2 => 844, _ => (int)area.Height }, (int)area.Height);
        int x = (int)area.Left + side * maxWidth + (maxWidth - width) / 2;
        int y = (int)area.Top + ((int)area.Height - height) / 2;
        return Launch(edge, source, false, [
            "--no-first-run", "--no-default-browser-check", "--disable-sync", "--disable-background-networking",
            "--disable-notifications", "--disable-component-update", "--disable-default-apps",
            "--disable-background-mode", "--disable-quic", "--no-pings", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
            "--proxy-server=http://127.0.0.1:1", $"--proxy-bypass-list=<-loopback>;127.0.0.1:{url.Port}",
            $"--window-size={width},{height}", $"--window-position={x},{y}", $"--app={url.AbsoluteUri}"
        ], onExit);
    }

    internal static void OpenCopyPage(string file, string source)
    {
        var url = new Uri(file);
        if (!url.IsFile) throw new InvalidOperationException("La página de la copia debe estar en este equipo.");
        var edge = Installed("Microsoft", "Edge", "Application", "msedge.exe");
        Launch(edge, source, false, [
            "--no-first-run", "--no-default-browser-check", "--disable-sync", "--disable-background-networking",
            "--disable-notifications", "--disable-background-mode", "--disable-quic", "--no-pings",
            "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
            "--proxy-server=http://127.0.0.1:1", "--proxy-bypass-list=<-loopback>", $"--app={url.AbsoluteUri}"
        ]);
    }

    internal static void Inspect(string dest, string source)
    {
        var code = Installed("Microsoft VS Code", "Code.exe");
        Launch(code, source, true, ["--new-window", dest]);
    }

    private static string Installed(params string[] parts)
    {
        string[] locations = [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
        ];
        return locations.Where(Path.IsPathFullyQualified).Select(root => Path.Combine(root, Path.Combine(parts)))
            .FirstOrDefault(File.Exists) ?? throw new FileNotFoundException($"No se encontró {parts[^1]} en las ubicaciones de instalación habituales.");
    }

    private static Process Launch(string exe, string source, bool editor, string[] args, Action? onExit = null)
    {
        var parent = Path.GetFullPath(Path.GetTempPath());
        var root = Path.GetFullPath(source);
        var relative = Path.GetRelativePath(root, parent);
        if (!Path.IsPathFullyQualified(relative) && relative != ".." && !relative.StartsWith("..\\", StringComparison.Ordinal))
            throw new InvalidOperationException("El directorio de perfiles temporales está dentro del proyecto.");
        for (var p = new DirectoryInfo(parent); p != null; p = p.Parent)
            if ((p.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("La carpeta temporal contiene un enlace. No se puede crear un perfil seguro.");
        var profile = Directory.CreateTempSubdirectory("QuotaLab-view-");
        try
        {
            if (editor)
            {
                profile.CreateSubdirectory("User");
                File.WriteAllText(Path.Combine(profile.FullName, "User", "settings.json"), """
                    {
                      "security.workspace.trust.enabled": true,
                      "security.workspace.trust.startupPrompt": "never",
                      "security.workspace.trust.untrustedFiles": "newWindow",
                      "security.workspace.trust.emptyWindow": false,
                      "task.allowAutomaticTasks": "off",
                      "git.enabled": false,
                      "extensions.autoUpdate": false
                    }
                    """);
            }
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = profile.FullName };
            start.ArgumentList.Add("--user-data-dir=" + profile.FullName);
            start.ArgumentList.Add("--disable-extensions");
            foreach (var arg in args) start.ArgumentList.Add(arg);
            var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el visor.");
            _ = ReleaseAfterExit(process, profile, onExit);
            return process;
        }
        catch { RemoveProfile(profile); throw; }
    }

    private static async Task ReleaseAfterExit(Process process, DirectoryInfo profile, Action? onExit)
    {
        try { await process.WaitForExitAsync().ConfigureAwait(false); }
        finally { process.Dispose(); RemoveProfile(profile); onExit?.Invoke(); }
    }

    private static void RemoveProfile(DirectoryInfo profile)
    {
        try
        {
            if (profile.Exists && (profile.Attributes & FileAttributes.ReparsePoint) == 0)
                profile.Delete(recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using QuotaLab;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Overview;
using QuotaLab.Presentation.Views.Settings;
using QuotaLab.Presentation.Views.Shell;

internal static class ClaudeReadingChecks
{
    internal static void Run(string dataDir)
    {
        CheckDesktopCli(dataDir);
        CheckMonitor();
        CheckBridge(dataDir);
        Console.WriteLine("OK · Claude Code, lectura pasiva, reinicios y captura de statusLine");
    }

    private static void CheckDesktopCli(string dataDir)
    {
        var local = Path.Combine(dataDir, "Local");
        var roaming = Path.Combine(dataDir, "Roaming");
        string Install(string root, string version)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "claude-code", version));
            var path = Path.Combine(folder.FullName, "claude.exe");
            File.WriteAllText(path, "");
            return path;
        }
        var store = Path.Combine(local, "Claude-Data", "claude_pzs8sxrjxfjjc");
        Install(Path.Combine(local, "Claude-Data", "claude_unknown"), "9.9.9");
        Install(store, "unrelated");
        if (ClaudeLocator.FindDesktopCli(local, roaming) is not null)
            throw new Exception("El descubrimiento de Claude aceptó una ruta ajena al paquete o la versión.");
        var previous = Install(Path.Combine(roaming, "Claude"), "2.1.90");
        if (ClaudeLocator.FindDesktopCli(local, roaming) != previous)
            throw new Exception("Se perdió la compatibilidad con la instalación anterior de Claude.");
        Install(store, "2.1.99");
        var current = Install(store, "2.1.310");
        if (ClaudeLocator.FindDesktopCli(local, roaming) != current)
            throw new Exception("No se encontró la CLI más reciente de Desktop cuando Claude estaba cerrado.");
    }

    private static void CheckMonitor()
    {
        var window = new MainWindow();
        try
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var states = (Dictionary<ProviderKind, ProviderState>)typeof(MainWindow).GetField("providers", flags)!.GetValue(window)!;
            var receive = typeof(MainWindow).GetMethod("ReceiveMonitorEvent", flags)!;
            var now = DateTimeOffset.UtcNow;
            var reset = now.AddHours(1);
            void Observe(ProviderState state, DateTimeOffset at, string source, bool accountComparable = true)
            {
                state.AccountScope = "demo";
                state.Detected = state.WatchProcess = state.Recording = true;
                var body = JsonSerializer.SerializeToElement(new
                {
                    type = "sample", accountScope = "demo", accountComparable,
                    quota = new { observedAt = at, source, validUntil = source == "claude-desktop" ? reset : (DateTimeOffset?)null,
                        windows = new[] { new { pool = state.Kind.DefaultPool(), minutes = 300, usedPercent = 27,
                            resetsAt = source == "claude-desktop" ? (DateTimeOffset?)null : reset } } }
                });
                var message = new MonitorEvent("sample", state.QuotaRevision + 1, body);
                ((Task)receive.Invoke(window, [state, true, message])!).GetAwaiter().GetResult();
            }

            var claude = states[ProviderKind.ClaudeCode];
            Observe(claude, now, "claude-statusline");
            if (!claude.HasFreshReading(now) || claude.FreshBalance(300, "claude", now) != 73)
                throw new Exception("El monitor clasificó una lectura en vivo como recuperada del disco.");
            Observe(claude, now, "claude-statusline", accountComparable: false);
            if (claude.FreshBalance(300, "claude", now) is not null || MiniViewData.For(claude, "claude", "Claude Code", now).Fresh)
                throw new Exception("Un informe sin identidad de cuenta habilitó un pronóstico de saldo.");
            var earlier = now.AddMinutes(-10);
            foreach (var source in new[] { "claude-statusline", "claude-jsonl", "claude-cache", "claude-desktop" })
            {
                var desktop = source == "claude-desktop";
                Observe(claude, earlier, source, accountComparable: !desktop);
                var mini = MiniViewData.For(claude, "claude", "Claude Code", now);
                var settings = AgentSourceRow.For(claude, now);
                if (claude.LatestSample?.At != earlier || claude.FreshBalance(300, "claude", now) != null ||
                    mini.Fresh || !mini.Reading.StartsWith("Último informe · ") || mini.Short?.Available != 73 ||
                    window.SelectedOverviewBalance?.ReadingLabel.StartsWith("Último informe · ") != true ||
                    settings.Quota.Label != "Último informe" || !settings.Message.Contains(desktop ? "Claude Desktop" : "Claude Code"))
                    throw new Exception($"La captura pasiva de {source} se confundió con un error o un saldo en vivo.");
                if (desktop && (mini.Short.HasReset || !MainWindow.DescribeSource(claude).Contains("Claude Desktop") ||
                    claude.AccountBalance!.Left(300, "claude", reset) is not null || claude.AccountBalance.HasActiveWindow(reset)))
                    throw new Exception("Se interpretó el vencimiento del informe de Desktop como un reinicio del plan.");
                if (claude.NextBalanceExpiry("claude", now) != reset)
                    throw new Exception("El saldo pasivo de Claude no se iba a actualizar al reiniciar.");
                if (MiniViewData.For(claude, "claude", "Claude Code", reset).Short?.Measured == true ||
                    BalanceCell.From(claude, "claude", 300, reset).Measured ||
                    AgentSourceRow.For(claude, reset).Quota.Label == "Último informe")
                    throw new Exception("La captura de Claude continuó vigente después del reinicio.");
            }
            claude.Recording = false;
            if (!MiniViewData.For(claude, "claude", "Claude Code", now).Reading.StartsWith("Lectura anterior"))
                throw new Exception("La pausa del monitor pasó inadvertida.");
            claude.Recording = true;
            claude.LatestSucceeded = false;
            if (AgentSourceRow.For(claude, now).Quota.Label != "Anterior")
                throw new Exception("Un fallo de lectura pasó inadvertido.");
            claude.QuotaFailure = "claude-desktop-stale";
            if (!AgentSourceRow.For(claude, now).Message.Contains("Claude Desktop"))
                throw new Exception("La lectura vencida de Desktop no identifica la fuente que hay que actualizar.");
            var codex = states[ProviderKind.Codex];
            Observe(codex, earlier, "codex");
            if (!MiniViewData.For(codex, null, "Codex", now).Reading.StartsWith("Lectura anterior"))
                throw new Exception("Una consulta antigua de Codex se trató como captura pasiva.");
        }
        finally { window.Close(); }
    }

    private static void CheckBridge(string dataDir)
    {
        if (AppConfig.Current.DataDir != dataDir) throw new Exception("El puente debe ejecutarse en la carpeta de prueba.");
        var home = Path.Combine(dataDir, "claude-demo");
        var path = Path.Combine(dataDir, "claude-statusline-bridge.mjs");
        var capture = Path.Combine(dataDir, "claude-statusline-quota.json");
        Directory.CreateDirectory(home);
        var settingsPath = Path.Combine(home, "settings.json");
        File.WriteAllText(settingsPath, """{"statusLine":{"type":"command","command":"node old/claude-statusline-bridge.mjs","padding":2}}""");
        ClaudeSetup.RefreshStatusLineBridgeIfStale(home);
        var settings = JsonNode.Parse(File.ReadAllText(settingsPath))!;
        if (!ClaudeSetup.IsStatusLineBridgeInstalled(home) || settings["statusLine"]?["padding"]?.GetValue<int>() != 2)
            throw new Exception("La actualización del lector perdió la configuración de la barra de Claude.");
        void Send(object payload)
        {
            var start = new ProcessStartInfo(AppConfig.Current.ResolveNode())
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, ArgumentList = { path }
            };
            using var node = Process.Start(start)!;
            node.StandardInput.Write(JsonSerializer.Serialize(payload));
            node.StandardInput.Close();
            if (!node.WaitForExit(10000) || node.ExitCode != 0) throw new Exception("Falló el puente de Claude.");
        }
        var reset = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
        Send(new { rate_limits = new { five_hour = new { used_percentage = 0, resets_at = reset, other = "extra" }, unrelated = "extra" } });
        var valid = File.ReadAllText(capture);
        Send(new { rate_limits = new { } });
        Send(new { rate_limits = new { five_hour = new { used_percentage = 99, resets_at = reset - 4000 } } });
        if (File.ReadAllText(capture) != valid || valid.Contains("extra") || !valid.Contains("\"used_percentage\":0"))
            throw new Exception("El puente descartó un cero válido o guardó datos ajenos a la cuota.");
        File.WriteAllText(path, "// versión anterior");
        ClaudeSetup.RefreshStatusLineBridgeIfStale(home);
        Send(new { rate_limits = new { seven_day = new { used_percentage = 58, resets_at = reset } } });
        if (!File.ReadAllText(capture).Contains("\"used_percentage\":58"))
            throw new Exception("El puente instalado no se actualizó.");
    }
}

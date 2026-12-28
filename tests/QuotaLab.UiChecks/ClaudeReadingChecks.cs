using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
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
        var report = Path.Combine(store, "plan-usage-history.json");
        if (ClaudeLocator.HasDesktopReport(local, roaming))
            throw new Exception("Una carpeta sin capturas no confirma un informe de Claude Desktop.");
        File.WriteAllText(report, """{"samples":[]}""");
        if (!ClaudeLocator.HasDesktopReport(local, roaming) || ClaudeLocator.HasClaudeData(store))
            throw new Exception("El informe de Desktop debe detectarse sin confundir su ruta con el perfil de la terminal.");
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
            var afterTest = new ProviderState(ProviderKind.ClaudeCode) { AccountScope = "demo" };
            afterTest.RecordReaderResult(false, "claude-desktop-stale", now.AddHours(-4));
            if (!afterTest.AcceptBenchmarkBalance(claude.LatestSample!, now) ||
                afterTest.LastReportAt != now || afterTest.QuotaFailure is not null)
                throw new Exception("El cierre de una prueba dejó el aviso y la hora de un informe vencido.");
            if (!claude.HasFreshReading(now) || claude.FreshBalance(300, "claude", now) != 73)
                throw new Exception("El monitor clasificó una lectura en vivo como recuperada del disco.");
            Observe(claude, now, "claude-statusline", accountComparable: false);
            if (claude.FreshBalance(300, "claude", now) is not null || MiniViewData.For(claude, "claude", "Claude Code", now).Fresh)
                throw new Exception("Un informe sin identidad de cuenta habilitó un pronóstico de saldo.");
            var earlier = now.AddMinutes(-10);
            foreach (var source in new[] { "claude-statusline", "claude-jsonl", "claude-cache", "claude-usage", "claude-desktop" })
            {
                var desktop = source == "claude-desktop";
                Observe(claude, earlier, source, accountComparable: !desktop);
                var mini = MiniViewData.For(claude, "claude", "Claude Code", now);
                var settings = AgentSourceRow.For(claude, now);
                if (source == "claude-usage" &&
                    (!MainWindow.DescribeSource(claude).Contains("/usage") || !window.AgentDiagnostic(claude).Contains("/usage")))
                    throw new Exception("No se distingue la cuota consultada por la CLI de una lectura local.");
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
            void Failed(string reason, string expected, ProviderStatusLevel level, DateTimeOffset? lastReportAt = null,
                string? usageStatus = null)
            {
                var body = JsonSerializer.SerializeToElement(new { type = "collection-error", reason, accountScope = "demo", lastReportAt, usageStatus });
                var message = new MonitorEvent("collection-error", claude.QuotaRevision + 1, body);
                ((Task)receive.Invoke(window, [claude, true, message])!).GetAwaiter().GetResult();
                Program.Layout(window.TitleBar, 540, 40);
                if (window.TitleBar.Status.Text != expected || claude.StatusLevel != level || claude.LatestSucceeded ||
                    claude.HasFreshReading(now) || claude.HasPassiveReading(now))
                    throw new Exception($"Estado de Claude con {reason}: {window.TitleBar.Status.Text}, {claude.StatusLevel}.");
            }
            Failed("claude-desktop-waiting", "Esperando cuota", ProviderStatusLevel.Neutral);
            claude.LatestSample = null;
            var previous = now.AddHours(-3);
            Failed("claude-desktop-stale", "Informe anterior", ProviderStatusLevel.Neutral, previous);
            var oldReport = AgentSourceRow.For(claude, now);
            Program.Layout(window.TitleBar, 900, 40);
            if (oldReport.Quota.Complete is not null || !window.TitleBar.Status.Text.Contains(oldReport.LastRead) ||
                !oldReport.Message.Contains("Configuración") || !oldReport.Message.Contains("Consultar cuota"))
                throw new Exception("La barra y Configuración deben mostrar el mismo informe pasivo e indicar cómo actualizarlo.");
            if (oldReport.LastRead == "—" || oldReport.Quota.Label != "Anterior" || claude.AccountBalance != null ||
                !window.AgentDiagnostic(claude).Contains(previous.LocalDateTime.ToString("dd/MM/yyyy HH:mm")))
                throw new Exception("Al abrir sin saldo, la hora del informe vencido debe seguir disponible en el diagnóstico.");
            Failed("claude-account-changed", "Esperando cuota", ProviderStatusLevel.Neutral);
            if (AgentSourceRow.For(claude, now).LastRead != "—")
                throw new Exception("Una cuenta nueva heredó la hora del informe anterior.");
            Observe(claude, earlier, "claude-desktop", accountComparable: false);
            Failed("claude-sign-in-required", "Iniciá sesión", ProviderStatusLevel.Warning);
            Failed("claude-desktop-unreadable", "Informe inválido", ProviderStatusLevel.Warning);
            Failed("claude-account-mismatch", "Otra cuenta", ProviderStatusLevel.Warning);
            if (window.TitleBar.FindName("MonitorStatus") is not Button status)
                throw new Exception("Falta el acceso al diagnóstico de cuota.");
            status.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.SettingsOverlay.Child is not SettingsView { AgentsTab.IsSelected: true } settingsView ||
                settingsView.AgentInfo.Selected?.Provider != ProviderKind.ClaudeCode ||
                !settingsView.AgentInfo.Selected.Message.Contains("otra cuenta"))
                throw new Exception("La barra no abrió el diagnóstico de la cuenta afectada.");
            var actions = settingsView.AgentInfo;
            if (actions.FindName("AutoClaudeUsage") is not CheckBox { IsChecked: false } automatic ||
                actions.FindName("ClaudeUsageOptions") is not FrameworkElement { Visibility: Visibility.Visible } options)
                throw new Exception("La consulta automática de Claude debe ofrecerse desactivada.");
            claude.Recording = false;
            automatic.IsChecked = true;
            automatic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            actions.Sources.SelectedValue = ProviderKind.Codex;
            if (options.Visibility != Visibility.Collapsed)
                throw new Exception("Se ofreció la consulta de Claude al seleccionar otro proveedor.");
            using (var saved = JsonDocument.Parse(File.ReadAllText(AppSettings.FilePath)))
                if (!saved.RootElement.GetProperty("ClaudeAutoUsage").GetBoolean() || claude.Recording)
                    throw new Exception("Activar la consulta debe guardar la preferencia y respetar la pausa.");
            actions.Sources.SelectedValue = ProviderKind.ClaudeCode;
            if (automatic.IsChecked != true || !window.AgentDiagnostic(claude).Contains("Automática"))
                throw new Exception("Se perdió el estado de la consulta de cuota de Claude.");
            if (actions.FindName("ClaudeUsageHint") is not TextBlock hint || !hint.Text.Contains("monitoreo"))
                throw new Exception("La consulta automática no explica que quedó en pausa.");
            claude.Recording = true;
            Failed("claude-desktop-stale", "Iniciá sesión", ProviderStatusLevel.Warning, previous, "login");
            if (!AgentSourceRow.For(claude, now).Message.Contains("iniciá sesión") ||
                hint.Text.Contains("misma cuenta") || !automatic.Content.ToString()!.Contains("5 minutos"))
                throw new Exception("El diagnóstico de inicio de sesión debe ser claro y no duplicarse.");
            Failed("claude-statusline-required", "Esperando cuota", ProviderStatusLevel.Neutral, usageStatus: "unavailable");
            if (!window.AgentDiagnostic(claude).Contains("5 minutos"))
                throw new Exception("Un fallo de /usage no debe pedir que se instale statusLine.");
            Failed("claude-desktop-stale", "Falta la CLI", ProviderStatusLevel.Warning, previous, "missing");
            if (!AgentSourceRow.For(claude, now).Message.Contains("ejecutable"))
                throw new Exception("Falta la indicación para ubicar la CLI.");
            Failed("claude-account-mismatch", "Otra cuenta", ProviderStatusLevel.Warning);
            automatic.IsChecked = false;
            automatic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using (var saved = JsonDocument.Parse(File.ReadAllText(AppSettings.FilePath)))
                if (saved.RootElement.TryGetProperty("ClaudeAutoUsage", out var setting) && setting.GetBoolean())
                    throw new Exception("La consulta de cuota de Claude siguió habilitada.");
            claude.Recording = true;
            if (actions.FindName("RefreshQuota") is not Button { IsEnabled: true } consult ||
                actions.FindName("CopyDiagnostic") is not Button ||
                consult == actions.RefreshPricing)
                throw new Exception("El diagnóstico debe separar la consulta del saldo de la actualización de tarifas.");
            claude.ManualRefreshPending = true;
            typeof(MainWindow).GetMethod("RefreshSourceCards", flags)!.Invoke(window, null);
            if (consult.IsEnabled) throw new Exception("Se puede pedir una consulta duplicada.");
            claude.ManualRefreshPending = false;
            claude.SetCliPath(@"C:\Users\private-name\Claude.exe");
            claude.StatusMessage = "private-message";
            var diagnostic = window.AgentDiagnostic(claude);
            if (!diagnostic.Contains("Otra cuenta") || !diagnostic.Contains("Claude Desktop") ||
                !diagnostic.Contains("QuotaLab v") || diagnostic.Contains("private-") || diagnostic.Contains("demo"))
                throw new Exception("El diagnóstico de Claude perdió la causa o expuso datos privados.");
            Observe(claude, earlier, "claude-desktop", accountComparable: false);
            if (window.TitleBar.Status.Text != "Último informe" || !claude.HasPassiveReading(now) || claude.QuotaFailure != null)
                throw new Exception("Un informe local recuperado se sigue mostrando como error o como cuota en vivo.");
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

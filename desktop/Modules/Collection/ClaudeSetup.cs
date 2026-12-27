using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using QuotaLab.Core.Config;

namespace QuotaLab.Modules.Collection;

/// <summary>
/// Manages opt-in installation of the official credential-free Claude Code <c>statusLine</c>
/// telemetry bridge (mirrors <see cref="AntigravitySetup"/> for Claude Code).
/// </summary>
internal static class ClaudeSetup
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private const string BridgeFileName = "claude-statusline-bridge.mjs";
    private const string ChainFileName = "claude-statusline-chain.json";
    private const string QuotaFileName = "claude-statusline-quota.json";

    internal static bool IsStatusLineBridgeInstalled(string? claudeHome = null)
    {
        var home = claudeHome ?? ClaudeLocator.FindClaudeHome() ?? AppConfig.Current.ResolveClaudeHome();
        var settingsPath = Path.Combine(home, "settings.json");
        if (!File.Exists(settingsPath)) return false;
        try
        {
            var settings = JsonNode.Parse(File.ReadAllText(settingsPath));
            return settings?["statusLine"]?["command"]?.GetValue<string>()
                .Contains(BridgeFileName, StringComparison.OrdinalIgnoreCase) == true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Installs a credential-free passive Claude Code <c>statusLine</c> bridge script under
    /// <c>DataDir</c> and registers it in <c>~/.claude/settings.json</c>.
    /// Preserves and chains any pre-existing custom <c>statusLine</c> command.
    /// </summary>
    internal static void InstallStatusLineBridge(string? claudeHome = null)
    {
        var dataDir = AppConfig.Current.DataDir;
        Directory.CreateDirectory(dataDir);

        var home = claudeHome ?? ClaudeLocator.FindClaudeHome() ?? AppConfig.Current.ResolveClaudeHome();
        Directory.CreateDirectory(home);
        var settingsPath = Path.Combine(home, "settings.json");

        JsonObject settingsObj;
        if (File.Exists(settingsPath))
        {
            var raw = File.ReadAllText(settingsPath);
            settingsObj = JsonNode.Parse(raw) as JsonObject ?? new JsonObject();
        }
        else
        {
            settingsObj = new JsonObject();
        }

        if (settingsObj["statusLine"] is not JsonObject statusLine)
        {
            statusLine = new JsonObject();
            settingsObj["statusLine"] = statusLine;
        }
        if (statusLine["command"]?.GetValue<string>() is { Length: > 0 } prevCmd &&
            !prevCmd.Contains(BridgeFileName, StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(Path.Combine(dataDir, ChainFileName), JsonSerializer.Serialize(new { command = prevCmd }), Utf8NoBom);
        }

        EnsureBridgeScript(dataDir);

        statusLine["type"] = "command";
        statusLine["command"] = BridgeCommand(dataDir);

        var tmpSettings = settingsPath + ".tmp";
        File.WriteAllText(tmpSettings, settingsObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Utf8NoBom);
        File.Move(tmpSettings, settingsPath, overwrite: true);
    }

    private static string BridgeCommand(string dataDir)
    {
        var node = AppConfig.Current.ResolveNode().Replace('\\', '/');
        var script = Path.Combine(dataDir, BridgeFileName).Replace('\\', '/');
        return $"\"{node}\" \"{script}\"";
    }

    private static void EnsureBridgeScript(string dataDir)
    {
        var bridgePath = Path.Combine(dataDir, BridgeFileName);
        var quotaPath = Path.Combine(dataDir, QuotaFileName);
        var chainPath = Path.Combine(dataDir, ChainFileName);
        var bridgeScript = $$"""
            // Passive official Claude Code statusLine telemetry bridge for QuotaLab.
            // Saves ONLY numeric rate_limits percentages & reset timestamps (zero prompts, zero credentials).
            import { readFileSync, writeFileSync, renameSync, existsSync, rmSync } from 'node:fs';
            import { spawnSync } from 'node:child_process';

            const QUOTA_PATH = {{JsonSerializer.Serialize(quotaPath)}};
            const CHAIN_PATH = {{JsonSerializer.Serialize(chainPath)}};

            let raw = '';
            try { raw = readFileSync(0, 'utf8'); } catch {}
            try {
              const limits = JSON.parse(raw)?.rate_limits;
              const now = Date.now();
              const rate_limits = {};
              for (const key of ['five_hour', 'seven_day']) {
                const { used_percentage, resets_at } = limits?.[key] ?? {};
                if (!Number.isFinite(used_percentage) || used_percentage < 0 || used_percentage > 100 ||
                    !Number.isFinite(resets_at) || resets_at * 1000 <= now || resets_at * 1000 > 8.64e15) continue;
                rate_limits[key] = { used_percentage, resets_at };
              }
              if (Object.keys(rate_limits).length) {
                const out = { source: 'claude-statusline', observedAt: new Date(now).toISOString(), rate_limits };
                const tmp = QUOTA_PATH + '.' + process.pid + '.tmp';
                try {
                  writeFileSync(tmp, JSON.stringify(out), 'utf8');
                  renameSync(tmp, QUOTA_PATH);
                } finally {
                  rmSync(tmp, { force: true });
                }
              }
            } catch {}

            if (existsSync(CHAIN_PATH)) {
              try {
                const chain = JSON.parse(readFileSync(CHAIN_PATH, 'utf8'));
                if (typeof chain?.command === 'string' && chain.command.trim()) {
                  const res = spawnSync(chain.command, { input: raw, shell: true, encoding: 'utf8', timeout: 4000, windowsHide: true });
                  if (res.stdout) process.stdout.write(res.stdout);
                }
              } catch {}
            }
            """;
        if (!File.Exists(bridgePath) || File.ReadAllText(bridgePath) != bridgeScript)
            File.WriteAllText(bridgePath, bridgeScript, Utf8NoBom);
    }

    /// <summary>
    /// Keeps the installed statusLine bridge pointing to the current portable Node.js path
    /// (and forward-slash quoting safe for Git Bash on Windows) after QuotaLab updates.
    /// </summary>
    internal static void RefreshStatusLineBridgeIfStale(string? claudeHome = null)
    {
        var home = claudeHome ?? ClaudeLocator.FindClaudeHome() ?? AppConfig.Current.ResolveClaudeHome();
        var settingsPath = Path.Combine(home, "settings.json");
        if (!File.Exists(settingsPath)) return;
        try
        {
            var raw = File.ReadAllText(settingsPath);
            var settingsObj = JsonNode.Parse(raw) as JsonObject;
            var currentCommand = settingsObj?["statusLine"]?["command"]?.GetValue<string>();
            if (currentCommand?.Contains(BridgeFileName, StringComparison.OrdinalIgnoreCase) != true) return;
            if (string.Equals(currentCommand, BridgeCommand(AppConfig.Current.DataDir), StringComparison.Ordinal))
                EnsureBridgeScript(AppConfig.Current.DataDir);
            else
                InstallStatusLineBridge(home);
        }
        catch { }
    }
}

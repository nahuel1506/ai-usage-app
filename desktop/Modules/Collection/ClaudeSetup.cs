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
            var text = File.ReadAllText(settingsPath);
            return text.Contains(BridgeFileName, StringComparison.OrdinalIgnoreCase);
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
        var bridgePath = Path.Combine(dataDir, BridgeFileName);
        var chainPath = Path.Combine(dataDir, ChainFileName);
        var quotaPath = Path.Combine(dataDir, QuotaFileName);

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

        if (settingsObj["statusLine"] is JsonObject existing &&
            existing["command"]?.GetValue<string>() is { Length: > 0 } prevCmd &&
            !prevCmd.Contains(BridgeFileName, StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(chainPath, JsonSerializer.Serialize(new { command = prevCmd }), Utf8NoBom);
        }

        var bridgeScript = $$"""
            // Passive official Claude Code statusLine telemetry bridge for QuotaLab.
            // Saves ONLY numeric rate_limits percentages & reset timestamps (zero prompts, zero credentials).
            import { readFileSync, writeFileSync, renameSync, existsSync } from 'node:fs';
            import { spawnSync } from 'node:child_process';

            const QUOTA_PATH = {{JsonSerializer.Serialize(quotaPath)}};
            const CHAIN_PATH = {{JsonSerializer.Serialize(chainPath)}};

            let raw = '';
            try { raw = readFileSync(0, 'utf8'); } catch {}
            try {
              const payload = JSON.parse(raw);
              if (payload && typeof payload === 'object' && payload.rate_limits && typeof payload.rate_limits === 'object') {
                const out = {
                  source: 'claude-statusline',
                  observedAt: new Date().toISOString(),
                  rate_limits: payload.rate_limits,
                };
                const tmp = QUOTA_PATH + '.tmp';
                writeFileSync(tmp, JSON.stringify(out), 'utf8');
                renameSync(tmp, QUOTA_PATH);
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
        File.WriteAllText(bridgePath, bridgeScript, Utf8NoBom);

        var nodeExe = AppConfig.Current.ResolveNode().Replace('\\', '/');
        var bridgeArg = bridgePath.Replace('\\', '/');
        var command = $"\"{nodeExe}\" \"{bridgeArg}\"";
        settingsObj["statusLine"] = new JsonObject
        {
            ["type"] = "command",
            ["command"] = command,
        };

        var tmpSettings = settingsPath + ".tmp";
        File.WriteAllText(tmpSettings, settingsObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Utf8NoBom);
        File.Move(tmpSettings, settingsPath, overwrite: true);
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
            if (!raw.Contains(BridgeFileName, StringComparison.OrdinalIgnoreCase)) return;
            var expectedNode = AppConfig.Current.ResolveNode().Replace('\\', '/');
            var expectedBridge = Path.Combine(AppConfig.Current.DataDir, BridgeFileName).Replace('\\', '/');
            var expectedCommand = $"\"{expectedNode}\" \"{expectedBridge}\"";
            var settingsObj = JsonNode.Parse(raw) as JsonObject;
            var currentCommand = settingsObj?["statusLine"]?["command"]?.GetValue<string>();
            if (!string.Equals(currentCommand, expectedCommand, StringComparison.Ordinal) ||
                !File.Exists(Path.Combine(AppConfig.Current.DataDir, BridgeFileName)))
            {
                InstallStatusLineBridge(home);
            }
        }
        catch { }
    }
}

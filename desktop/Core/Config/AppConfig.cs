using System.Globalization;
using System.IO;
using System.Text.Json;

namespace QuotaLab.Core.Config;

/// <summary>
/// Externalized runtime configuration and tool/environment resolver.
/// Resolution order: Environment variables (QUOTALAB_* / AIUSAGE_*) -> User override (%LOCALAPPDATA%\QuotaLab\config\app-config.json)
/// -> Bundled config/app-config.json -> Built-in safe defaults.
/// </summary>
internal sealed class AppConfig
{
    private static readonly Lazy<AppConfig> Loaded = new(Load);

    internal static AppConfig Current => Loaded.Value;

    internal string DataDir { get; private set; } = DefaultDataDir();
    internal CollectorSettings Collector { get; } = new();
    internal PricingSettings Pricing { get; } = new();
    internal UpdateSettings Updates { get; } = new();
    internal RuntimeSettings Runtimes { get; } = new();
    internal PlanSettings Plans { get; } = new();
    internal BenchmarkSettings Benchmarks { get; } = new();
    internal ToolSettings Tools { get; } = new();

    internal sealed class PricingSettings
    {
        public string CatalogUrl { get; set; } = "https://raw.githubusercontent.com/BerriAI/litellm/main/model_prices_and_context_window.json";
        public int SyncIntervalHours { get; set; } = 24;
        public int FetchTimeoutMs { get; set; } = 8000;
        public long MaxResponseBytes { get; set; } = 15L * 1024L * 1024L;
    }

    internal sealed class UpdateSettings
    {
        public string[] Repositories { get; set; } = ["nahuel1506/quotalab", "nahuel1506/ai-usage-app"];
        public string PackageName { get; set; } = "QuotaLab-win-x64.exe";
        public string Arm64PackageName { get; set; } = "QuotaLab-win-arm64.exe";
        public string LegacyPackageName { get; set; } = "AI-Usage-Intelligence-win-x64.exe";
        public long MaxPackageBytes { get; set; } = 512L * 1024L * 1024L;
        public string[] AllowedDownloadHosts { get; set; } =
        [
            "github.com",
            "release-assets.githubusercontent.com",
            "objects.githubusercontent.com",
        ];
        public int ApiTimeoutSeconds { get; set; } = 30;
        public int DownloadTimeoutMinutes { get; set; } = 10;
        public int AutoCheckIntervalMinutes { get; set; } = 30;
    }

    internal sealed class RuntimeSettings
    {
        public string PythonReleaseApi { get; set; } = "https://api.github.com/repos/astral-sh/python-build-standalone/releases/latest";
        public string PythonSeries { get; set; } = "3.12";
        public string NodeIndexUrl { get; set; } = "https://nodejs.org/dist/index.json";
        public string NodeDistBaseUrl { get; set; } = "https://nodejs.org/dist/";
        public string NodePreferredMajor { get; set; } = "v24.";
        public string UvReleaseApi { get; set; } = "https://api.github.com/repos/astral-sh/uv/releases/latest";
        public string[] AllowedDownloadHosts { get; set; } =
        [
            "api.github.com",
            "github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com",
            "nodejs.org",
        ];
        public long MaxArchiveBytes { get; set; } = 140L * 1024L * 1024L;
        public long MaxExtractedBytes { get; set; } = 512L * 1024L * 1024L;
        public int CacheTtlSeconds { get; set; } = 45;
        public int ProbeTimeoutMs { get; set; } = 4000;
    }

    internal sealed class CollectorSettings
    {
        public int IntervalSeconds { get; set; } = 30;
        public int MaxJsonLineBytes { get; set; } = 16 * 1024 * 1024;
        public int MaxSavedFiles { get; set; } = 64;
        public int MaxTailBytes { get; set; } = 512 * 1024;
        public int StopTimeoutSeconds { get; set; } = 8;
        public int ProbeTimeoutSeconds { get; set; } = 20;
        public int[] ReconnectBackoffSeconds { get; set; } = [5, 15, 30];
    }

    internal sealed class PlanSettings
    {
        public double CodexDefaultUsd { get; set; } = 20;
        public double AntigravityPaidUsd { get; set; } = 20;
        public double AntigravityWeeklyOnlyUsd { get; set; }
        public double ClaudeDefaultUsd { get; set; } = 20;
        public Dictionary<string, double> CodexMonthlyUsd { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["free"] = 0,
            ["go"] = 8,
            ["plus"] = 20,
            ["prolite"] = 100,
            ["pro100"] = 100,
            ["prostandard"] = 100,
            ["team"] = 30,
            ["business"] = 30,
            ["pro"] = 200,
        };
        public Dictionary<string, double> ClaudeMonthlyUsd { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["free"] = 0,
            ["pro"] = 20,
            ["max"] = 100,
            ["max5x"] = 100,
            ["max20x"] = 200,
            ["team"] = 30,
            ["enterprise"] = 30,
            ["api"] = 0,
        };
    }

    internal sealed class BenchmarkSettings
    {
        public string HarborPackage { get; set; } = "harbor==0.27.0";
        public string HarborTerminalBenchVersion { get; set; } = "4.1.0";
        public string HarborTerminalBenchCommit { get; set; } = "4070d6cef56a7d20cb5dc98d5e10ada88a6b9440";
        public string[] HarborAllowedRefs { get; set; } = ["4.1.0", "v4.1.0"];
        public string DockerContext { get; set; } = "desktop-linux";
        public string MinAgyVersion { get; set; } = "1.5.19";
        public int NativeAgentTimeoutSeconds { get; set; } = 3600;
        public int NativeAttemptTimeoutSeconds { get; set; } = 3900;
        public int HarborAttemptTimeoutSeconds { get; set; } = 7200;
        public int HarborPrepareTimeoutSeconds { get; set; } = 180;
        public int CliVersionTimeoutSeconds { get; set; } = 15;
        public int QuotaSettleNativeSeconds { get; set; } = 6;
        public int QuotaSettleHarborSeconds { get; set; } = 8;
        public int QuotaRetryDelaySeconds { get; set; } = 5;
        public string[] StrippedEnvVars { get; set; } =
        [
            "OPENAI_API_KEY", "CODEX_API_KEY", "OPENAI_BASE_URL",
            "CODEX_AUTH_JSON_PATH", "CODEX_FORCE_AUTH_JSON",
            "ANTHROPIC_API_KEY", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX",
            "DOCKER_HOST", "DOCKER_CONTEXT",
        ];

        internal TimeSpan NativeAttemptTimeout => TimeSpan.FromSeconds(Math.Max(60, NativeAttemptTimeoutSeconds));
        internal TimeSpan HarborAttemptTimeout => TimeSpan.FromSeconds(Math.Max(300, HarborAttemptTimeoutSeconds));
        internal TimeSpan HarborPrepareTimeout => TimeSpan.FromSeconds(Math.Max(30, HarborPrepareTimeoutSeconds));
    }

    internal sealed class ToolSettings
    {
        public string NodeEnvVar { get; set; } = "QUOTALAB_NODE_BIN";
        public string[] NodeCandidates { get; set; } = [@"%ProgramFiles%\nodejs\node.exe"];
        public string NodeFallback { get; set; } = "node.exe";

        public string PythonEnvVar { get; set; } = "QUOTALAB_PYTHON_BIN";
        public string[] PythonCandidates { get; set; } = [];
        public string PythonFallback { get; set; } = "python";

        public string CodexEnvVar { get; set; } = "QUOTALAB_CODEX_BIN";
        public string CodexHomeEnvVar { get; set; } = "CODEX_HOME";
        public string CodexDefaultHomeDir { get; set; } = ".codex";
        public string CodexAppxPackageName { get; set; } = "OpenAI.Codex";

        public string AntigravityHomeEnvVar { get; set; } = "ANTIGRAVITY_HOME";
        public string AntigravityDefaultHomeDir { get; set; } = ".gemini/antigravity";

        public string AgyEnvVar { get; set; } = "QUOTALAB_AGY_BIN";
        public string[] AgyCandidates { get; set; } =
        [
            @"%LOCALAPPDATA%\agy\bin\agy.exe",
            @"%USERPROFILE%\.local\bin\agy.exe",
        ];
        public string AgyFallback { get; set; } = "agy.exe";
        public string AgyManifestRoot { get; set; } = "https://antigravity-cli-auto-updater-974169037036.us-central1.run.app/manifests/";
        public string AgyAllowedHost { get; set; } = "storage.googleapis.com";
        public string AgyAllowedPathPrefix { get; set; } = "/antigravity-public/antigravity-cli/";
        public string AgyExpectedPublisher { get; set; } = "Google LLC";
        public long AgyMaxDownloadBytes { get; set; } = 1024L * 1024L * 1024L;

        public string ClaudeEnvVar { get; set; } = "QUOTALAB_CLAUDE_BIN";
        public string ClaudeHomeEnvVar { get; set; } = "CLAUDE_CONFIG_DIR";
        public string ClaudeDefaultHomeDir { get; set; } = ".claude";
        public string[] ClaudeCandidates { get; set; } =
        [
            @"%USERPROFILE%\.local\bin\claude.exe",
            @"%LOCALAPPDATA%\Programs\claude-code\claude.exe",
            @"%APPDATA%\npm\claude.cmd",
        ];
        public string ClaudeFallback { get; set; } = "claude.exe";

        public string DockerEnvVar { get; set; } = "QUOTALAB_DOCKER_BIN";
        public string[] DockerCandidates { get; set; } = [@"%ProgramFiles%\Docker\Docker\resources\bin\docker.exe"];
        public string DockerFallback { get; set; } = "docker.exe";

        public string UvxEnvVar { get; set; } = "QUOTALAB_UVX_BIN";
        public string[] UvxCandidates { get; set; } = [@"%USERPROFILE%\.local\bin\uvx.exe"];
        public string UvxFallback { get; set; } = "uvx.exe";
    }

    internal static string CanonicalDefaultDataDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaLab");

    /// <summary>
    /// Isolated per-user directory for QuotaLab-managed portable runtimes (Python, Node.js, uv).
    /// Placed directly under %LOCALAPPDATA% (outside %LOCALAPPDATA%\QuotaLab) so isolated benchmark
    /// agents never see QuotaLab data AND Windows automatically inherits CodexSandboxUsers RX ACLs.
    /// </summary>
    internal static string ManagedRuntimesRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaLab-Runtimes");

    internal static string ManagedPythonPath() => Path.Combine(ManagedRuntimesRoot(), "python", "python.exe");
    internal static string ManagedNodePath() => Path.Combine(ManagedRuntimesRoot(), "node", "node.exe");
    internal static string ManagedUvxPath() => Path.Combine(ManagedRuntimesRoot(), "uv", "uvx.exe");

    internal static string DataLocationPointerPath() =>
        Path.Combine(CanonicalDefaultDataDir(), "data-location.txt");

    internal static bool HasCustomDataDirOverride()
    {
        if (!string.IsNullOrWhiteSpace(GetEnv("QUOTALAB_DATA_DIR", "AIUSAGE_DATA_DIR"))) return true;
        var pointer = DataLocationPointerPath();
        return File.Exists(pointer) && !string.IsNullOrWhiteSpace(ReadPointerSafe(pointer));
    }

    internal static void SaveCustomDataDir(string? folderPath)
    {
        var pointer = DataLocationPointerPath();
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            if (File.Exists(pointer)) File.Delete(pointer);
            return;
        }
        var full = Path.GetFullPath(folderPath.Trim());
        if (string.Equals(full.TrimEnd('\\', '/'), CanonicalDefaultDataDir().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(pointer)) File.Delete(pointer);
            return;
        }
        Directory.CreateDirectory(CanonicalDefaultDataDir());
        File.WriteAllText(pointer, full + Environment.NewLine);
    }

    private static string? GetEnv(string primary, string legacy) =>
        Environment.GetEnvironmentVariable(primary) is { Length: > 0 } p ? p
        : Environment.GetEnvironmentVariable(legacy) is { Length: > 0 } l ? l : null;

    private static string? ReadPointerSafe(string pointerPath)
    {
        try
        {
            if (!File.Exists(pointerPath)) return null;
            var raw = File.ReadAllText(pointerPath).Trim();
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(raw));
        }
        catch { return null; }
    }

    private static void MigrateLegacyDataDirIfNeeded(string targetDir)
    {
        try
        {
            var legacyDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AIUsageIntelligence");
            if (!Directory.Exists(legacyDir)) return;
            var sentinel = Path.Combine(targetDir, ".legacy-migrated");
            if (File.Exists(sentinel)) return;

            Directory.CreateDirectory(targetDir);
            // Non-destructive merge copy: preserves any existing QuotaLab settings.json while
            // restoring the original quota-scope.key, benchmarks.json, benchmark-attempts/artifacts,
            // project-folders.json, and all historical poc/*.jsonl recordings so HMAC hashes stay intact.
            DataStorageService.CopyDataContents(legacyDir, targetDir, overwriteExisting: false, preferSourceScopeKey: true);
            File.WriteAllText(sentinel, DateTimeOffset.UtcNow.ToString("O"));
        }
        catch { /* best-effort one-time migration */ }
    }

    internal static string DefaultDataDir()
    {
        var env = GetEnv("QUOTALAB_DATA_DIR", "AIUSAGE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env))
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(env.Trim()));

        var canonical = CanonicalDefaultDataDir();
        MigrateLegacyDataDirIfNeeded(canonical);

        if (ReadPointerSafe(DataLocationPointerPath()) is { } custom)
            return custom;
        return canonical;
    }

    internal static string? FindConfigFile(string fileName)
    {
        var envDir = GetEnv("QUOTALAB_CONFIG_DIR", "AIUSAGE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            var direct = Path.Combine(Environment.ExpandEnvironmentVariables(envDir.Trim()), fileName);
            if (File.Exists(direct)) return direct;
        }
        var userOverride = Path.Combine(DefaultDataDir(), "config", fileName);
        if (File.Exists(userOverride)) return userOverride;

        return FindBundledFile("config", fileName);
    }

    internal static string? FindBundledFile(string subFolder, string fileName)
    {
        if (PortableRuntime.Root is { } root)
        {
            var bundled = Path.Combine(root, subFolder, fileName);
            return File.Exists(bundled) ? bundled : null;
        }
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, subFolder, fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    internal string ResolveNode()
    {
        var saved = AppSettings.Load().NodeExecutablePath;
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(saved)) list.Add(saved);
        list.Add(ManagedNodePath());
        if (PortableRuntime.Root is { } root) list.Add(Path.Combine(root, "runtime", "node.exe"));
        list.AddRange(Tools.NodeCandidates);
        return ResolveExecutable(Tools.NodeEnvVar, [.. list], Tools.NodeFallback, requireExists: false)!;
    }

    internal string ResolvePython()
    {
        var saved = AppSettings.Load().PythonExecutablePath;
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(saved)) list.Add(saved);
        list.Add(ManagedPythonPath());
        list.AddRange(Tools.PythonCandidates);
        return ResolveExecutable(Tools.PythonEnvVar, [.. list], Tools.PythonFallback, requireExists: false)!;
    }

    internal string? ResolveAgy(bool requireExists = true) =>
        ResolveExecutable(Tools.AgyEnvVar, Tools.AgyCandidates, Tools.AgyFallback, requireExists, "AGY_BIN");
    internal string? ResolveClaude(bool requireExists = true) =>
        ResolveExecutable(Tools.ClaudeEnvVar, Tools.ClaudeCandidates, Tools.ClaudeFallback, requireExists, "CLAUDE_BIN");

    internal string? ResolveDocker(bool requireExists = true)
    {
        var saved = AppSettings.Load().DockerExecutablePath;
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(saved)) list.Add(saved);
        list.AddRange(Tools.DockerCandidates);
        return ResolveExecutable(Tools.DockerEnvVar, [.. list], Tools.DockerFallback, requireExists);
    }

    internal string ResolveUvx()
    {
        var saved = AppSettings.Load().UvxExecutablePath;
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(saved)) list.Add(saved);
        list.Add(ManagedUvxPath());
        list.AddRange(Tools.UvxCandidates);
        return ResolveExecutable(Tools.UvxEnvVar, [.. list], Tools.UvxFallback, requireExists: false)!;
    }

    internal string ResolveCodexHome()
    {
        var home = Environment.GetEnvironmentVariable(Tools.CodexHomeEnvVar);
        if (string.IsNullOrWhiteSpace(home))
        {
            var relParts = Tools.CodexDefaultHomeDir.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            home = Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. relParts]);
        }
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(home.Trim()));
    }

    internal string ResolveAntigravityHome()
    {
        var home = Environment.GetEnvironmentVariable(Tools.AntigravityHomeEnvVar);
        if (string.IsNullOrWhiteSpace(home))
        {
            var relParts = Tools.AntigravityDefaultHomeDir.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            home = Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. relParts]);
        }
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(home.Trim()));
    }

    internal string ResolveClaudeHome()
    {
        var home = Environment.GetEnvironmentVariable(Tools.ClaudeHomeEnvVar);
        if (string.IsNullOrWhiteSpace(home))
        {
            var relParts = Tools.ClaudeDefaultHomeDir.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            home = Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. relParts]);
        }
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(home.Trim()));
    }

    internal string? ResolveCodexOverride() =>
        ResolveFirstEnvFile(Tools.CodexEnvVar, "AIUSAGE_CODEX_BIN");

    internal string? ResolveAgyOverride() =>
        ResolveFirstEnvFile(Tools.AgyEnvVar, "AIUSAGE_AGY_BIN", "AGY_BIN");

    internal string? ResolveClaudeOverride() =>
        ResolveFirstEnvFile(Tools.ClaudeEnvVar, "AIUSAGE_CLAUDE_BIN", "CLAUDE_BIN");

    private static string? ResolveFirstEnvFile(params string?[] envVars)
    {
        foreach (var name in envVars)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            var env = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(env)) continue;
            var expanded = Environment.ExpandEnvironmentVariables(env.Trim());
            if (File.Exists(expanded)) return expanded;
        }
        return null;
    }

    internal int ReconnectDelaySeconds(int attemptIndex)
    {
        var list = Collector.ReconnectBackoffSeconds;
        if (list.Length == 0) return 15;
        return list[Math.Clamp(attemptIndex, 0, list.Length - 1)];
    }

    private static string? ResolveExecutable(
        string envVar,
        string[] candidates,
        string fallback,
        bool requireExists,
        string? secondaryEnvVar = null)
    {
        var legacyEnvVar = envVar.StartsWith("QUOTALAB_", StringComparison.Ordinal)
            ? "AIUSAGE_" + envVar["QUOTALAB_".Length..]
            : null;
        foreach (var varName in new[] { envVar, legacyEnvVar, secondaryEnvVar })
        {
            if (string.IsNullOrWhiteSpace(varName)) continue;
            var raw = Environment.GetEnvironmentVariable(varName);
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
            if (File.Exists(expanded)) return expanded;
        }

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var expanded = Environment.ExpandEnvironmentVariables(candidate.Trim());
            if (File.Exists(expanded)) return expanded;
        }

        var onPath = FindOnPath(fallback);
        if (onPath is not null) return onPath;
        return requireExists ? null : fallback;
    }

    internal static bool IsWindowsStoreStub(string path)
    {
        try
        {
            if (!path.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return false;
            var info = new FileInfo(path);
            return info.Exists && info.Length == 0;
        }
        catch { return false; }
    }

    internal static string? FindOnPath(string fileName) =>
        FindAllOnPath(fileName).FirstOrDefault();

    internal static IEnumerable<string> FindAllOnPath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) yield break;
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) yield break;
        var exts = Path.HasExtension(fileName) ? [""] : new[] { ".exe", ".cmd", ".bat", "" };
        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            if (string.IsNullOrEmpty(dir)) continue;
            foreach (var ext in exts)
            {
                string full;
                try { full = Path.Combine(dir, fileName + ext); }
                catch (ArgumentException) { continue; }
                if (File.Exists(full) && !IsWindowsStoreStub(full)) yield return full;
            }
        }
    }

    private static AppConfig Load()
    {
        var cfg = new AppConfig();
        // Layer 1: bundled repo config/app-config.json
        if (FindBundledFile("config", "app-config.json") is { } bundled)
            ApplyJsonFile(cfg, bundled);
        // Layer 2: optional user override in %LOCALAPPDATA%\QuotaLab\config\app-config.json
        var userOverride = Path.Combine(cfg.DataDir, "config", "app-config.json");
        if (File.Exists(userOverride))
            ApplyJsonFile(cfg, userOverride);
        // Layer 3: optional explicit QUOTALAB_CONFIG_DIR / AIUSAGE_CONFIG_DIR override
        var envDir = GetEnv("QUOTALAB_CONFIG_DIR", "AIUSAGE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            var envFile = Path.Combine(Environment.ExpandEnvironmentVariables(envDir.Trim()), "app-config.json");
            if (File.Exists(envFile)) ApplyJsonFile(cfg, envFile);
        }
        // Layer 4: targeted environment variable overrides
        ApplyEnvOverrides(cfg);
        return cfg;
    }

    private static void ApplyJsonFile(AppConfig cfg, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (root.TryGetProperty("collector", out var col) && col.ValueKind == JsonValueKind.Object)
            {
                if (TryInt(col, "intervalSeconds", 5, 3600, out var iv)) cfg.Collector.IntervalSeconds = iv;
                if (TryInt(col, "maxJsonLineBytes", 1024 * 64, 128 * 1024 * 1024, out var ml)) cfg.Collector.MaxJsonLineBytes = ml;
                if (TryInt(col, "maxSavedFiles", 1, 512, out var mf)) cfg.Collector.MaxSavedFiles = mf;
                if (TryInt(col, "maxTailBytes", 4096, 16 * 1024 * 1024, out var mt)) cfg.Collector.MaxTailBytes = mt;
                if (TryInt(col, "stopTimeoutSeconds", 1, 60, out var st)) cfg.Collector.StopTimeoutSeconds = st;
                if (TryInt(col, "probeTimeoutSeconds", 5, 120, out var pt)) cfg.Collector.ProbeTimeoutSeconds = pt;
                if (col.TryGetProperty("reconnectBackoffSeconds", out var rb) && rb.ValueKind == JsonValueKind.Array)
                {
                    var arr = rb.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var v) && v is >= 1 and <= 300)
                        .Select(e => e.GetInt32()).ToArray();
                    if (arr.Length > 0) cfg.Collector.ReconnectBackoffSeconds = arr;
                }
            }

            if (root.TryGetProperty("pricing", out var pricing) && pricing.ValueKind == JsonValueKind.Object)
            {
                if (TryStr(pricing, "catalogUrl", out var cu)) cfg.Pricing.CatalogUrl = cu;
                if (TryInt(pricing, "syncIntervalHours", 1, 168, out var sih)) cfg.Pricing.SyncIntervalHours = sih;
                if (TryInt(pricing, "fetchTimeoutMs", 1000, 60000, out var ftm)) cfg.Pricing.FetchTimeoutMs = ftm;
                if (TryLong(pricing, "maxResponseBytes", 64L * 1024, 64L * 1024 * 1024, out var mrb)) cfg.Pricing.MaxResponseBytes = mrb;
            }

            if (root.TryGetProperty("updates", out var upd) && upd.ValueKind == JsonValueKind.Object)
            {
                if (TryStrArray(upd, "repositories", out var repos) && repos.Length > 0) cfg.Updates.Repositories = repos;
                if (TryStr(upd, "packageName", out var pkg)) cfg.Updates.PackageName = pkg;
                if (TryStr(upd, "arm64PackageName", out var armPkg)) cfg.Updates.Arm64PackageName = armPkg;
                if (TryStr(upd, "legacyPackageName", out var lpkg)) cfg.Updates.LegacyPackageName = lpkg;
                if (TryLong(upd, "maxPackageBytes", 10L * 1024 * 1024, 2L * 1024 * 1024 * 1024, out var mpb)) cfg.Updates.MaxPackageBytes = mpb;
                if (TryStrArray(upd, "allowedDownloadHosts", out var adh) && adh.Length > 0) cfg.Updates.AllowedDownloadHosts = adh;
                if (TryInt(upd, "apiTimeoutSeconds", 5, 180, out var ats)) cfg.Updates.ApiTimeoutSeconds = ats;
                if (TryInt(upd, "downloadTimeoutMinutes", 1, 60, out var dtm)) cfg.Updates.DownloadTimeoutMinutes = dtm;
                if (TryInt(upd, "autoCheckIntervalMinutes", 5, 1440, out var acm)) cfg.Updates.AutoCheckIntervalMinutes = acm;
            }

            if (root.TryGetProperty("runtimes", out var rt) && rt.ValueKind == JsonValueKind.Object)
            {
                if (TryStr(rt, "pythonReleaseApi", out var pra)) cfg.Runtimes.PythonReleaseApi = pra;
                if (TryStr(rt, "pythonSeries", out var ps)) cfg.Runtimes.PythonSeries = ps;
                if (TryStr(rt, "nodeIndexUrl", out var niu)) cfg.Runtimes.NodeIndexUrl = niu;
                if (TryStr(rt, "nodeDistBaseUrl", out var ndb)) cfg.Runtimes.NodeDistBaseUrl = ndb;
                if (TryStr(rt, "nodePreferredMajor", out var npm)) cfg.Runtimes.NodePreferredMajor = npm;
                if (TryStr(rt, "uvReleaseApi", out var ura)) cfg.Runtimes.UvReleaseApi = ura;
                if (TryStrArray(rt, "allowedDownloadHosts", out var rdh) && rdh.Length > 0) cfg.Runtimes.AllowedDownloadHosts = rdh;
                if (TryLong(rt, "maxArchiveBytes", 10L * 1024 * 1024, 1024L * 1024 * 1024, out var mab)) cfg.Runtimes.MaxArchiveBytes = mab;
                if (TryLong(rt, "maxExtractedBytes", 32L * 1024 * 1024, 2L * 1024 * 1024 * 1024, out var meb)) cfg.Runtimes.MaxExtractedBytes = meb;
                if (TryInt(rt, "cacheTtlSeconds", 5, 600, out var cts)) cfg.Runtimes.CacheTtlSeconds = cts;
                if (TryInt(rt, "probeTimeoutMs", 1000, 30000, out var ptm)) cfg.Runtimes.ProbeTimeoutMs = ptm;
            }

            if (root.TryGetProperty("plans", out var plans) && plans.ValueKind == JsonValueKind.Object)
            {
                if (TryDouble(plans, "codexDefaultUsd", 0, 10000, out var cd)) cfg.Plans.CodexDefaultUsd = cd;
                if (TryDouble(plans, "antigravityPaidUsd", 0, 10000, out var ap)) cfg.Plans.AntigravityPaidUsd = ap;
                if (TryDouble(plans, "antigravityWeeklyOnlyUsd", 0, 10000, out var aw)) cfg.Plans.AntigravityWeeklyOnlyUsd = aw;
                if (TryDouble(plans, "claudeDefaultUsd", 0, 10000, out var cld)) cfg.Plans.ClaudeDefaultUsd = cld;
                if (plans.TryGetProperty("codexMonthlyUsd", out var map) && map.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in map.EnumerateObject())
                        if (p.Value.TryGetDouble(out var v) && double.IsFinite(v) && v is >= 0 and <= 10000)
                            cfg.Plans.CodexMonthlyUsd[p.Name] = v;
                }
                if (plans.TryGetProperty("claudeMonthlyUsd", out var cmap) && cmap.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in cmap.EnumerateObject())
                        if (p.Value.TryGetDouble(out var v) && double.IsFinite(v) && v is >= 0 and <= 10000)
                            cfg.Plans.ClaudeMonthlyUsd[p.Name] = v;
                }
            }

            if (root.TryGetProperty("benchmarks", out var bm) && bm.ValueKind == JsonValueKind.Object)
            {
                if (TryStr(bm, "harborPackage", out var hp)) cfg.Benchmarks.HarborPackage = hp;
                if (TryStr(bm, "harborTerminalBenchVersion", out var hv)) cfg.Benchmarks.HarborTerminalBenchVersion = hv;
                if (TryStr(bm, "harborTerminalBenchCommit", out var hc)) cfg.Benchmarks.HarborTerminalBenchCommit = hc;
                if (TryStrArray(bm, "harborAllowedRefs", out var hr)) cfg.Benchmarks.HarborAllowedRefs = hr;
                if (TryStr(bm, "dockerContext", out var dc)) cfg.Benchmarks.DockerContext = dc;
                if (TryStr(bm, "minAgyVersion", out var mav)) cfg.Benchmarks.MinAgyVersion = mav;
                if (TryInt(bm, "nativeAgentTimeoutSeconds", 60, 14400, out var nat)) cfg.Benchmarks.NativeAgentTimeoutSeconds = nat;
                if (TryInt(bm, "nativeAttemptTimeoutSeconds", 60, 14400, out var natt)) cfg.Benchmarks.NativeAttemptTimeoutSeconds = natt;
                if (TryInt(bm, "harborAttemptTimeoutSeconds", 300, 28800, out var hat)) cfg.Benchmarks.HarborAttemptTimeoutSeconds = hat;
                if (TryInt(bm, "harborPrepareTimeoutSeconds", 30, 1800, out var hpt)) cfg.Benchmarks.HarborPrepareTimeoutSeconds = hpt;
                if (TryInt(bm, "cliVersionTimeoutSeconds", 5, 120, out var cvt)) cfg.Benchmarks.CliVersionTimeoutSeconds = cvt;
                if (TryInt(bm, "quotaSettleNativeSeconds", 1, 60, out var qsn)) cfg.Benchmarks.QuotaSettleNativeSeconds = qsn;
                if (TryInt(bm, "quotaSettleHarborSeconds", 1, 60, out var qsh)) cfg.Benchmarks.QuotaSettleHarborSeconds = qsh;
                if (TryInt(bm, "quotaRetryDelaySeconds", 1, 60, out var qrd)) cfg.Benchmarks.QuotaRetryDelaySeconds = qrd;
                if (TryStrArray(bm, "strippedEnvVars", out var sev)) cfg.Benchmarks.StrippedEnvVars = sev;
            }

            if (root.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Object)
            {
                if (TryStr(tools, "nodeEnvVar", out var nev)) cfg.Tools.NodeEnvVar = nev;
                if (TryStrArray(tools, "nodeCandidates", out var nc)) cfg.Tools.NodeCandidates = nc;
                if (TryStr(tools, "nodeFallback", out var nf)) cfg.Tools.NodeFallback = nf;
                if (TryStr(tools, "pythonEnvVar", out var pev)) cfg.Tools.PythonEnvVar = pev;
                if (TryStrArray(tools, "pythonCandidates", out var pc)) cfg.Tools.PythonCandidates = pc;
                if (TryStr(tools, "pythonFallback", out var pf)) cfg.Tools.PythonFallback = pf;
                if (TryStr(tools, "codexEnvVar", out var cev)) cfg.Tools.CodexEnvVar = cev;
                if (TryStr(tools, "codexHomeEnvVar", out var chev)) cfg.Tools.CodexHomeEnvVar = chev;
                if (TryStr(tools, "codexDefaultHomeDir", out var cdhd)) cfg.Tools.CodexDefaultHomeDir = cdhd;
                if (TryStr(tools, "codexAppxPackageName", out var capx)) cfg.Tools.CodexAppxPackageName = capx;
                if (TryStr(tools, "antigravityHomeEnvVar", out var ahev)) cfg.Tools.AntigravityHomeEnvVar = ahev;
                if (TryStr(tools, "antigravityDefaultHomeDir", out var adhd)) cfg.Tools.AntigravityDefaultHomeDir = adhd;
                if (TryStr(tools, "agyEnvVar", out var aev)) cfg.Tools.AgyEnvVar = aev;
                if (TryStrArray(tools, "agyCandidates", out var ac)) cfg.Tools.AgyCandidates = ac;
                if (TryStr(tools, "agyFallback", out var af)) cfg.Tools.AgyFallback = af;
                if (TryStr(tools, "agyManifestRoot", out var amr)) cfg.Tools.AgyManifestRoot = amr;
                if (TryStr(tools, "agyAllowedHost", out var aah)) cfg.Tools.AgyAllowedHost = aah;
                if (TryStr(tools, "agyAllowedPathPrefix", out var aap)) cfg.Tools.AgyAllowedPathPrefix = aap;
                if (TryStr(tools, "agyExpectedPublisher", out var aep)) cfg.Tools.AgyExpectedPublisher = aep;
                if (TryLong(tools, "agyMaxDownloadBytes", 64L * 1024 * 1024, 4L * 1024 * 1024 * 1024, out var amdb)) cfg.Tools.AgyMaxDownloadBytes = amdb;
                if (TryStr(tools, "claudeEnvVar", out var clev)) cfg.Tools.ClaudeEnvVar = clev;
                if (TryStr(tools, "claudeHomeEnvVar", out var clhev)) cfg.Tools.ClaudeHomeEnvVar = clhev;
                if (TryStr(tools, "claudeDefaultHomeDir", out var cldhd)) cfg.Tools.ClaudeDefaultHomeDir = cldhd;
                if (TryStrArray(tools, "claudeCandidates", out var clc)) cfg.Tools.ClaudeCandidates = clc;
                if (TryStr(tools, "claudeFallback", out var clf)) cfg.Tools.ClaudeFallback = clf;
                if (TryStr(tools, "dockerEnvVar", out var dev)) cfg.Tools.DockerEnvVar = dev;
                if (TryStrArray(tools, "dockerCandidates", out var dcs)) cfg.Tools.DockerCandidates = dcs;
                if (TryStr(tools, "dockerFallback", out var df)) cfg.Tools.DockerFallback = df;
                if (TryStr(tools, "uvxEnvVar", out var uev)) cfg.Tools.UvxEnvVar = uev;
                if (TryStrArray(tools, "uvxCandidates", out var uc)) cfg.Tools.UvxCandidates = uc;
                if (TryStr(tools, "uvxFallback", out var uf)) cfg.Tools.UvxFallback = uf;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
    }

    private static void ApplyEnvOverrides(AppConfig cfg)
    {
        if (int.TryParse(GetEnv("QUOTALAB_INTERVAL_SECONDS", "AIUSAGE_INTERVAL_SECONDS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv) && iv is >= 5 and <= 3600)
            cfg.Collector.IntervalSeconds = iv;
        if (GetEnv("QUOTALAB_DOCKER_CONTEXT", "AIUSAGE_DOCKER_CONTEXT") is { Length: > 0 } ctx)
            cfg.Benchmarks.DockerContext = ctx.Trim();
        if (GetEnv("QUOTALAB_HARBOR_PACKAGE", "AIUSAGE_HARBOR_PACKAGE") is { Length: > 0 } pkg)
            cfg.Benchmarks.HarborPackage = pkg.Trim();
    }

    private static bool TryStr(JsonElement obj, string key, out string value)
    {
        value = "";
        if (!obj.TryGetProperty(key, out var prop) || prop.ValueKind != JsonValueKind.String) return false;
        var s = prop.GetString()?.Trim();
        if (string.IsNullOrEmpty(s)) return false;
        value = s;
        return true;
    }

    private static bool TryStrArray(JsonElement obj, string key, out string[] values)
    {
        values = [];
        if (!obj.TryGetProperty(key, out var prop) || prop.ValueKind != JsonValueKind.Array) return false;
        values = prop.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString()))
            .Select(e => e.GetString()!.Trim())
            .ToArray();
        return true;
    }

    private static bool TryInt(JsonElement obj, string key, int min, int max, out int value)
    {
        value = 0;
        return obj.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out value) && value >= min && value <= max;
    }

    private static bool TryLong(JsonElement obj, string key, long min, long max, out long value)
    {
        value = 0;
        return obj.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt64(out value) && value >= min && value <= max;
    }

    private static bool TryDouble(JsonElement obj, string key, double min, double max, out double value)
    {
        value = 0;
        return obj.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetDouble(out value) && double.IsFinite(value) && value >= min && value <= max;
    }
}

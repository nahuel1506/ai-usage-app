using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AIUsage.Core.Config;

/// <summary>
/// Externalized runtime configuration and tool/environment resolver.
/// Resolution order: Environment variables (AIUSAGE_*) -> User override (%LOCALAPPDATA%\AIUsageIntelligence\config\app-config.json)
/// -> Bundled config/app-config.json -> Built-in safe defaults.
/// </summary>
internal sealed class AppConfig
{
    private static readonly Lazy<AppConfig> Loaded = new(Load);

    internal static AppConfig Current => Loaded.Value;

    internal string DataDir { get; private set; } = DefaultDataDir();
    internal CollectorSettings Collector { get; } = new();
    internal PlanSettings Plans { get; } = new();
    internal BenchmarkSettings Benchmarks { get; } = new();
    internal ToolSettings Tools { get; } = new();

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
        public Dictionary<string, double> CodexMonthlyUsd { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["free"] = 0,
            ["go"] = 8,
            ["plus"] = 20,
            ["prolite"] = 100,
            ["pro100"] = 100,
            ["team"] = 30,
            ["business"] = 30,
            ["pro"] = 200,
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
        public int NativeAgentTimeoutSeconds { get; set; } = 1500;
        public int NativeEvalTimeoutSeconds { get; set; } = 180;
        public int NativeAttemptTimeoutSeconds { get; set; } = 1800;
        public int HarborAttemptTimeoutSeconds { get; set; } = 7200;
        public int HarborPrepareTimeoutSeconds { get; set; } = 180;
        public int CliVersionTimeoutSeconds { get; set; } = 15;
        public int QuotaSettleNativeSeconds { get; set; } = 6;
        public int QuotaSettleHarborSeconds { get; set; } = 8;
        public int QuotaRetryDelaySeconds { get; set; } = 5;
        public string[] StrippedEnvVars { get; set; } =
        [
            "OPENAI_API_KEY", "CODEX_API_KEY", "OPENAI_BASE_URL",
            "CODEX_AUTH_JSON_PATH", "CODEX_FORCE_AUTH_JSON", "DOCKER_HOST", "DOCKER_CONTEXT",
        ];

        internal TimeSpan NativeAttemptTimeout => TimeSpan.FromSeconds(Math.Max(60, NativeAttemptTimeoutSeconds));
        internal TimeSpan HarborAttemptTimeout => TimeSpan.FromSeconds(Math.Max(300, HarborAttemptTimeoutSeconds));
        internal TimeSpan HarborPrepareTimeout => TimeSpan.FromSeconds(Math.Max(30, HarborPrepareTimeoutSeconds));
    }

    internal sealed class ToolSettings
    {
        public string NodeEnvVar { get; set; } = "AIUSAGE_NODE_BIN";
        public string[] NodeCandidates { get; set; } = [@"%ProgramFiles%\nodejs\node.exe"];
        public string NodeFallback { get; set; } = "node.exe";

        public string PythonEnvVar { get; set; } = "AIUSAGE_PYTHON_BIN";
        public string[] PythonCandidates { get; set; } = [];
        public string PythonFallback { get; set; } = "python";

        public string CodexEnvVar { get; set; } = "AIUSAGE_CODEX_BIN";
        public string CodexHomeEnvVar { get; set; } = "CODEX_HOME";
        public string CodexDefaultHomeDir { get; set; } = ".codex";
        public string CodexAppxPackageName { get; set; } = "OpenAI.Codex";

        public string AgyEnvVar { get; set; } = "AIUSAGE_AGY_BIN";
        public string[] AgyCandidates { get; set; } =
        [
            @"%LOCALAPPDATA%\agy\bin\agy.exe",
            @"%USERPROFILE%\.local\bin\agy.exe",
        ];
        public string AgyFallback { get; set; } = "agy.exe";
        public string AgyManifestRoot { get; set; } = "https://antigravity-cli-auto-updater-974169037036.us-central1.run.app/manifests/";
        public long AgyMaxDownloadBytes { get; set; } = 1024L * 1024L * 1024L;

        public string DockerEnvVar { get; set; } = "AIUSAGE_DOCKER_BIN";
        public string[] DockerCandidates { get; set; } = [@"%ProgramFiles%\Docker\Docker\resources\bin\docker.exe"];
        public string DockerFallback { get; set; } = "docker.exe";

        public string UvxEnvVar { get; set; } = "AIUSAGE_UVX_BIN";
        public string[] UvxCandidates { get; set; } = [@"%USERPROFILE%\.local\bin\uvx.exe"];
        public string UvxFallback { get; set; } = "uvx.exe";
    }

    internal static string DefaultDataDir()
    {
        var env = Environment.GetEnvironmentVariable("AIUSAGE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env))
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(env.Trim()));
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AIUsageIntelligence");
    }

    internal static string? FindConfigFile(string fileName)
    {
        var envDir = Environment.GetEnvironmentVariable("AIUSAGE_CONFIG_DIR");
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
        string[] candidates = PortableRuntime.Root is { } root
            ? [Path.Combine(root, "runtime", "node.exe"), .. Tools.NodeCandidates]
            : Tools.NodeCandidates;
        return ResolveExecutable(Tools.NodeEnvVar, candidates, Tools.NodeFallback, requireExists: false)!;
    }
    internal string ResolvePython() => ResolveExecutable(Tools.PythonEnvVar, Tools.PythonCandidates, Tools.PythonFallback, requireExists: false)!;
    internal string? ResolveAgy(bool requireExists = true) =>
        ResolveExecutable(Tools.AgyEnvVar, Tools.AgyCandidates, Tools.AgyFallback, requireExists, "AGY_BIN");
    internal string? ResolveDocker(bool requireExists = true) =>
        ResolveExecutable(Tools.DockerEnvVar, Tools.DockerCandidates, Tools.DockerFallback, requireExists);
    internal string ResolveUvx() => ResolveExecutable(Tools.UvxEnvVar, Tools.UvxCandidates, Tools.UvxFallback, requireExists: false)!;

    internal string ResolveCodexAuthPath()
    {
        var home = Environment.GetEnvironmentVariable(Tools.CodexHomeEnvVar);
        if (string.IsNullOrWhiteSpace(home))
        {
            var relParts = Tools.CodexDefaultHomeDir.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            home = Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. relParts]);
        }
        return Path.GetFullPath(Path.Combine(Environment.ExpandEnvironmentVariables(home.Trim()), "auth.json"));
    }

    internal string? ResolveCodexOverride()
    {
        var env = Environment.GetEnvironmentVariable(Tools.CodexEnvVar);
        if (string.IsNullOrWhiteSpace(env)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(env.Trim());
        return File.Exists(expanded) ? expanded : null;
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
        foreach (var varName in new[] { envVar, secondaryEnvVar })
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

    internal static string? FindOnPath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;
        var exts = Path.HasExtension(fileName) ? [""] : new[] { ".exe", ".cmd", ".bat", "" };
        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            if (string.IsNullOrEmpty(dir)) continue;
            foreach (var ext in exts)
            {
                try
                {
                    var full = Path.Combine(dir, fileName + ext);
                    if (File.Exists(full)) return full;
                }
                catch (ArgumentException) { }
            }
        }
        return null;
    }

    private static AppConfig Load()
    {
        var cfg = new AppConfig();
        // Layer 1: bundled repo config/app-config.json
        if (FindBundledFile("config", "app-config.json") is { } bundled)
            ApplyJsonFile(cfg, bundled);
        // Layer 2: optional user override in %LOCALAPPDATA%\AIUsageIntelligence\config\app-config.json
        var userOverride = Path.Combine(cfg.DataDir, "config", "app-config.json");
        if (File.Exists(userOverride))
            ApplyJsonFile(cfg, userOverride);
        // Layer 3: optional explicit AIUSAGE_CONFIG_DIR override
        var envDir = Environment.GetEnvironmentVariable("AIUSAGE_CONFIG_DIR");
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

            if (root.TryGetProperty("plans", out var plans) && plans.ValueKind == JsonValueKind.Object)
            {
                if (TryDouble(plans, "codexDefaultUsd", 0, 10000, out var cd)) cfg.Plans.CodexDefaultUsd = cd;
                if (TryDouble(plans, "antigravityPaidUsd", 0, 10000, out var ap)) cfg.Plans.AntigravityPaidUsd = ap;
                if (TryDouble(plans, "antigravityWeeklyOnlyUsd", 0, 10000, out var aw)) cfg.Plans.AntigravityWeeklyOnlyUsd = aw;
                if (plans.TryGetProperty("codexMonthlyUsd", out var map) && map.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in map.EnumerateObject())
                        if (p.Value.TryGetDouble(out var v) && double.IsFinite(v) && v is >= 0 and <= 10000)
                            cfg.Plans.CodexMonthlyUsd[p.Name] = v;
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
                if (TryInt(bm, "nativeEvalTimeoutSeconds", 15, 3600, out var net)) cfg.Benchmarks.NativeEvalTimeoutSeconds = net;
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
                if (TryStr(tools, "agyEnvVar", out var aev)) cfg.Tools.AgyEnvVar = aev;
                if (TryStrArray(tools, "agyCandidates", out var ac)) cfg.Tools.AgyCandidates = ac;
                if (TryStr(tools, "agyFallback", out var af)) cfg.Tools.AgyFallback = af;
                if (TryStr(tools, "agyManifestRoot", out var amr)) cfg.Tools.AgyManifestRoot = amr;
                if (TryLong(tools, "agyMaxDownloadBytes", 64L * 1024 * 1024, 4L * 1024 * 1024 * 1024, out var amdb)) cfg.Tools.AgyMaxDownloadBytes = amdb;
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
        if (int.TryParse(Environment.GetEnvironmentVariable("AIUSAGE_INTERVAL_SECONDS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv) && iv is >= 5 and <= 3600)
            cfg.Collector.IntervalSeconds = iv;
        if (Environment.GetEnvironmentVariable("AIUSAGE_DOCKER_CONTEXT") is { Length: > 0 } ctx)
            cfg.Benchmarks.DockerContext = ctx.Trim();
        if (Environment.GetEnvironmentVariable("AIUSAGE_HARBOR_PACKAGE") is { Length: > 0 } pkg)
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

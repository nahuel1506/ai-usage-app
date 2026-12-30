using System.IO;
using System.Text.Json;
using QuotaLab.Core.Models;

namespace QuotaLab.Core.Config;

/// <summary>
/// Persists user preferences (theme preset, light/dark mode, provider path overrides,
/// tray/notification behavior, monthly subscription fees, and benchmark UI state)
/// atomically in %LOCALAPPDATA%\QuotaLab\settings.json with in-memory mtime caching
/// and corrupt-file resilience.
/// </summary>
internal static class AppSettings
{
    private static readonly object Sync = new();
    internal static readonly string FilePath = Path.Combine(AppConfig.Current.DataDir, "settings.json");

    private static State? cachedState;
    private static bool cachedFileExisted;
    private static DateTime cachedWriteUtc;
    private static long cachedLength;

    internal sealed record MiniViewSizes(int Width, int Height, int CompactWidth, int CompactHeight);

    internal sealed record SavedVersusSlot(
        string Provider,
        string ModelId,
        string EffortRaw,
        int? SkillMode = null,
        string[]? SkillPaths = null);

    internal sealed class BenchmarkPreferences
    {
        public string? LastTaskId { get; set; }
        public string[]? QueuedTaskIds { get; set; }
        public string? SkillsFolder { get; set; }
        public int? NativeTimeoutSeconds { get; set; }
        public int? Rounds { get; set; }
        public int Parallelism { get; set; } = 1;
        public bool QuotaPauseEnabled { get; set; }
        public int QuotaPauseThresholdPct { get; set; } = 15;
        public SavedVersusSlot[]? VersusSlots { get; set; }
        public string? LeaderboardTask { get; set; }
        public int? LeaderboardSkillIndex { get; set; }
        public int? LeaderboardMinRunsIndex { get; set; }
        public string? LeaderboardAxis { get; set; }
        public bool? LeaderboardPareto { get; set; }
        public string? LastLabCopiesDir { get; set; }

        internal BenchmarkPreferences Clone() => new()
        {
            LastTaskId = LastTaskId,
            QueuedTaskIds = QueuedTaskIds is null ? null : [.. QueuedTaskIds],
            NativeTimeoutSeconds = NativeTimeoutSeconds,
            Rounds = Rounds,
            Parallelism = Parallelism,
            QuotaPauseEnabled = QuotaPauseEnabled,
            QuotaPauseThresholdPct = QuotaPauseThresholdPct,
            SkillsFolder = SkillsFolder,
            VersusSlots = VersusSlots?.Select(slot => slot with { SkillPaths = slot.SkillPaths?.ToArray() }).ToArray(),
            LeaderboardTask = LeaderboardTask,
            LeaderboardSkillIndex = LeaderboardSkillIndex,
            LeaderboardMinRunsIndex = LeaderboardMinRunsIndex,
            LeaderboardAxis = LeaderboardAxis,
            LeaderboardPareto = LeaderboardPareto,
            LastLabCopiesDir = LastLabCopiesDir,
        };
    }

    internal sealed class State
    {
        public bool? DarkTheme { get; set; }
        public string? ThemeId { get; set; }
        public bool SidebarCollapsed { get; set; }
        public MiniViewSizes? MiniView { get; set; }
        public HashSet<string> ExplorerPins { get; private init; } = new(StringComparer.Ordinal);
        public HashSet<string> ExplorerFolders { get; private init; } = new(StringComparer.Ordinal);
        public string? CodexExecutablePath { get; set; }
        public string? AgyExecutablePath { get; set; }
        public string? ClaudeExecutablePath { get; set; }
        public bool ClaudeAutoUsage { get; set; }
        public string? PythonExecutablePath { get; set; }
        public string? NodeExecutablePath { get; set; }
        public string? UvxExecutablePath { get; set; }
        public string? DockerExecutablePath { get; set; }
        public string? CodexHomePath { get; set; }
        public string? AntigravityHomePath { get; set; }
        public string? ClaudeHomePath { get; set; }
        public bool MinimizeToTray { get; set; } = true;
        public bool StartWithWindows { get; set; }
        public bool TrayCloseHintShown { get; set; }
        public bool NotifyLowQuota { get; set; } = true;
        public int LowQuotaThresholdPct { get; set; } = 15;
        public bool NotifyQuotaReset { get; set; } = true;
        public bool NotifyBenchmarkDone { get; set; } = true;
        public Dictionary<string, double> MonthlyPlanPrices { get; } = new(StringComparer.OrdinalIgnoreCase);
        public BenchmarkPreferences Benchmarks { get; private init; } = new();

        internal State Clone()
        {
            var copy = new State
            {
                DarkTheme = DarkTheme,
                ThemeId = ThemeId,
                SidebarCollapsed = SidebarCollapsed,
                MiniView = MiniView,
                ExplorerPins = new(ExplorerPins, StringComparer.Ordinal),
                ExplorerFolders = new(ExplorerFolders, StringComparer.Ordinal),
                CodexExecutablePath = CodexExecutablePath,
                AgyExecutablePath = AgyExecutablePath,
                ClaudeExecutablePath = ClaudeExecutablePath,
                ClaudeAutoUsage = ClaudeAutoUsage,
                PythonExecutablePath = PythonExecutablePath,
                NodeExecutablePath = NodeExecutablePath,
                UvxExecutablePath = UvxExecutablePath,
                DockerExecutablePath = DockerExecutablePath,
                CodexHomePath = CodexHomePath,
                AntigravityHomePath = AntigravityHomePath,
                ClaudeHomePath = ClaudeHomePath,
                MinimizeToTray = MinimizeToTray,
                StartWithWindows = StartWithWindows,
                TrayCloseHintShown = TrayCloseHintShown,
                NotifyLowQuota = NotifyLowQuota,
                LowQuotaThresholdPct = LowQuotaThresholdPct,
                NotifyQuotaReset = NotifyQuotaReset,
                NotifyBenchmarkDone = NotifyBenchmarkDone,
                Benchmarks = Benchmarks.Clone(),
            };
            foreach (var kv in MonthlyPlanPrices) copy.MonthlyPlanPrices[kv.Key] = kv.Value;
            return copy;
        }
    }

    internal static double DefaultMonthlyUsd(ProviderKind provider, string? rawPlan, bool weeklyOnly)
    {
        var plans = AppConfig.Current.Plans;
        if (provider == ProviderKind.Antigravity)
            return weeklyOnly ? plans.AntigravityWeeklyOnlyUsd : plans.AntigravityPaidUsd;
        var norm = (rawPlan ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
        if (provider == ProviderKind.ClaudeCode)
        {
            if (!string.IsNullOrEmpty(norm) && plans.ClaudeMonthlyUsd.TryGetValue(norm, out var clMapped))
                return clMapped;
            return plans.ClaudeDefaultUsd;
        }
        if (!string.IsNullOrEmpty(norm) && plans.CodexMonthlyUsd.TryGetValue(norm, out var mapped))
            return mapped;
        return plans.CodexDefaultUsd;
    }

    private static string[] ReadStrings(JsonElement array) => array.EnumerateArray()
        .Where(item => item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
        .Select(item => item.GetString()!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static State Load()
    {
        lock (Sync)
            return LoadLocked().Clone();
    }

    private static State LoadLocked()
    {
        try
        {
            var info = new FileInfo(FilePath);
            var exists = info.Exists;
            var writeUtc = exists ? info.LastWriteTimeUtc : default;
            var length = exists ? info.Length : -1L;

            if (cachedState is not null &&
                cachedFileExisted == exists &&
                cachedWriteUtc == writeUtc &&
                cachedLength == length)
            {
                return cachedState;
            }

            var state = new State();
            if (exists)
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (TryBool(root, "DarkTheme", out var dark)) state.DarkTheme = dark;
                    if (TryBool(root, "SidebarCollapsed", out var collapsed)) state.SidebarCollapsed = collapsed;
                    if (root.TryGetProperty("MiniView", out var mini) && mini.ValueKind == JsonValueKind.Object &&
                        TryInt(mini, "Width", 1, int.MaxValue, out var width) &&
                        TryInt(mini, "Height", 1, int.MaxValue, out var height) &&
                        TryInt(mini, "CompactWidth", 1, int.MaxValue, out var compactWidth) &&
                        TryInt(mini, "CompactHeight", 1, int.MaxValue, out var compactHeight))
                        state.MiniView = new(width, height, compactWidth, compactHeight);
                    foreach (var (key, target) in new[] { ("ExplorerPins", state.ExplorerPins), ("ExplorerFolders", state.ExplorerFolders) })
                        if (root.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array)
                            foreach (var entry in list.EnumerateArray())
                                if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } id)
                                    target.Add(id);
                    if (TryString(root, "ThemeId", out var themeId)) state.ThemeId = themeId;
                    if (TryString(root, "CodexExecutablePath", out var codexBin)) state.CodexExecutablePath = codexBin;
                    if (TryString(root, "AgyExecutablePath", out var agyBin)) state.AgyExecutablePath = agyBin;
                    if (TryString(root, "ClaudeExecutablePath", out var claudeBin)) state.ClaudeExecutablePath = claudeBin;
                    if (TryBool(root, "ClaudeAutoUsage", out var autoUsage)) state.ClaudeAutoUsage = autoUsage;
                    if (TryString(root, "PythonExecutablePath", out var pyBin)) state.PythonExecutablePath = pyBin;
                    if (TryString(root, "NodeExecutablePath", out var nodeBin)) state.NodeExecutablePath = nodeBin;
                    if (TryString(root, "UvxExecutablePath", out var uvxBin)) state.UvxExecutablePath = uvxBin;
                    if (TryString(root, "DockerExecutablePath", out var dockerBin)) state.DockerExecutablePath = dockerBin;
                    if (TryString(root, "CodexHomePath", out var codexHome)) state.CodexHomePath = codexHome;
                    if (TryString(root, "AntigravityHomePath", out var agHome)) state.AntigravityHomePath = agHome;
                    if (TryString(root, "ClaudeHomePath", out var claudeHome)) state.ClaudeHomePath = claudeHome;

                    if (TryBool(root, "MinimizeToTray", out var minTray)) state.MinimizeToTray = minTray;
                    if (TryBool(root, "StartWithWindows", out var startWin)) state.StartWithWindows = startWin;
                    if (TryBool(root, "TrayCloseHintShown", out var hintShown)) state.TrayCloseHintShown = hintShown;
                    if (TryBool(root, "NotifyLowQuota", out var nLow)) state.NotifyLowQuota = nLow;
                    if (TryInt(root, "LowQuotaThresholdPct", 5, 50, out var lowPct)) state.LowQuotaThresholdPct = lowPct;
                    if (TryBool(root, "NotifyQuotaReset", out var nReset)) state.NotifyQuotaReset = nReset;
                    if (TryBool(root, "NotifyBenchmarkDone", out var nBench)) state.NotifyBenchmarkDone = nBench;

                    if (root.TryGetProperty("CodexMonthlyUsd", out var codex) && codex.TryGetDouble(out var cv) && double.IsFinite(cv) && cv >= 0)
                        state.MonthlyPlanPrices["Codex"] = cv;
                    if (root.TryGetProperty("AntigravityMonthlyUsd", out var ag) && ag.TryGetDouble(out var av) && double.IsFinite(av) && av >= 0)
                        state.MonthlyPlanPrices["Antigravity"] = av;
                    if (root.TryGetProperty("ClaudeMonthlyUsd", out var cl) && cl.TryGetDouble(out var clv) && double.IsFinite(clv) && clv >= 0)
                        state.MonthlyPlanPrices["ClaudeCode"] = clv;
                    if (root.TryGetProperty("PlanPrices", out var map) && map.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in map.EnumerateObject())
                            if (prop.Value.TryGetDouble(out var pv) && double.IsFinite(pv) && pv >= 0)
                                state.MonthlyPlanPrices[prop.Name] = pv;
                    }

                    if (root.TryGetProperty("Benchmarks", out var bm) && bm.ValueKind == JsonValueKind.Object)
                    {
                        if (TryString(bm, "LastTaskId", out var taskId)) state.Benchmarks.LastTaskId = taskId;
                        if (bm.TryGetProperty("QueuedTaskIds", out var qArr) && qArr.ValueKind == JsonValueKind.Array)
                        {
                            state.Benchmarks.QueuedTaskIds = ReadStrings(qArr);
                        }
                        if (TryInt(bm, "NativeTimeoutSeconds", 0, 21600, out var tSec) && (tSec == 0 || tSec >= 30)) state.Benchmarks.NativeTimeoutSeconds = tSec;
                        if (TryInt(bm, "Rounds", 1, int.MaxValue, out var rounds)) state.Benchmarks.Rounds = rounds;
                        if (TryInt(bm, "Parallelism", 0, int.MaxValue, out var parallelism)) state.Benchmarks.Parallelism = parallelism;
                        if (TryBool(bm, "QuotaPauseEnabled", out var qp)) state.Benchmarks.QuotaPauseEnabled = qp;
                        if (TryInt(bm, "QuotaPauseThresholdPct", 5, 50, out var qpt)) state.Benchmarks.QuotaPauseThresholdPct = qpt;
                        if (TryString(bm, "SkillsFolder", out var skillsRoot) && Path.IsPathFullyQualified(skillsRoot))
                            state.Benchmarks.SkillsFolder = skillsRoot;
                        if (bm.TryGetProperty("VersusSlots", out var slots) && slots.ValueKind == JsonValueKind.Array)
                        {
                            var parsed = new List<SavedVersusSlot>();
                            foreach (var item in slots.EnumerateArray())
                            {
                                if (item.ValueKind != JsonValueKind.Object) continue;
                                if (TryString(item, "Provider", out var sp) && TryString(item, "ModelId", out var smId))
                                {
                                    TryString(item, "EffortRaw", out var eff);
                                    int? slotSkill = TryInt(item, "SkillMode", 0, 2, out var sk) ? sk : null;
                                    var paths = item.TryGetProperty("SkillPaths", out var selected) && selected.ValueKind == JsonValueKind.Array
                                        ? ReadStrings(selected) : null;
                                    parsed.Add(new SavedVersusSlot(sp, smId, eff ?? "default", slotSkill, paths));
                                }
                            }
                            state.Benchmarks.VersusSlots = parsed.ToArray();
                        }
                        if (TryString(bm, "LeaderboardTask", out var lbTask)) state.Benchmarks.LeaderboardTask = lbTask;
                        if (TryInt(bm, "LeaderboardSkillIndex", 0, 2, out var lbSkill)) state.Benchmarks.LeaderboardSkillIndex = lbSkill;
                        if (TryInt(bm, "LeaderboardMinRunsIndex", 0, 1, out var lbMin)) state.Benchmarks.LeaderboardMinRunsIndex = lbMin;
                        if (TryString(bm, "LastLabCopiesDir", out var copiesDir)) state.Benchmarks.LastLabCopiesDir = copiesDir;
                        if (TryString(bm, "LeaderboardAxis", out var lbAxis)) state.Benchmarks.LeaderboardAxis = lbAxis;
                        if (TryBool(bm, "LeaderboardPareto", out var lbPareto)) state.Benchmarks.LeaderboardPareto = lbPareto;
                    }
                }
            }

            cachedState = state;
            cachedFileExisted = exists;
            cachedWriteUtc = writeUtc;
            cachedLength = length;
            return state;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return cachedState ?? new State();
        }
    }

    internal static void Update(Action<State> mutate)
    {
        lock (Sync)
        {
            var current = LoadLocked().Clone();
            mutate(current);
            WriteLocked(current);
        }
    }

    internal static void SaveTheme(bool dark, string? themeId = null) => Update(s =>
    {
        s.DarkTheme = dark;
        if (!string.IsNullOrWhiteSpace(themeId)) s.ThemeId = themeId.Trim();
    });

    internal static void SaveCodexExecutablePath(string? path) =>
        Update(s => s.CodexExecutablePath = CleanPath(path));

    internal static void SaveAgyExecutablePath(string? path) =>
        Update(s => s.AgyExecutablePath = CleanPath(path));

    internal static void SaveClaudeExecutablePath(string? path) =>
        Update(s => s.ClaudeExecutablePath = CleanPath(path));

    internal static void SavePythonExecutablePath(string? path) =>
        Update(s => s.PythonExecutablePath = CleanPath(path));

    internal static void SaveNodeExecutablePath(string? path) =>
        Update(s => s.NodeExecutablePath = CleanPath(path));

    internal static void SaveUvxExecutablePath(string? path) =>
        Update(s => s.UvxExecutablePath = CleanPath(path));

    internal static void SaveDockerExecutablePath(string? path) =>
        Update(s => s.DockerExecutablePath = CleanPath(path));

    internal static void SaveMonthlyPlanPrices(IReadOnlyDictionary<string, double> prices) =>
        Update(s =>
        {
            s.MonthlyPlanPrices.Clear();
            foreach (var kv in prices)
                if (double.IsFinite(kv.Value) && kv.Value >= 0)
                    s.MonthlyPlanPrices[kv.Key] = kv.Value;
        });

    private static string? CleanPath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : path.Trim();

    private static bool TryBool(JsonElement obj, string name, out bool value)
    {
        value = false;
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return false;
        value = prop.GetBoolean();
        return true;
    }

    private static bool TryString(JsonElement obj, string name, out string value)
    {
        value = "";
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
            return false;
        var trimmed = prop.GetString()?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return false;
        value = trimmed;
        return true;
    }

    private static bool TryInt(JsonElement obj, string name, int min, int max, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number &&
               prop.TryGetInt32(out value) && value >= min && value <= max;
    }

    private static void WriteLocked(State state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var payload = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (state.DarkTheme.HasValue) payload["DarkTheme"] = state.DarkTheme.Value;
            if (!string.IsNullOrWhiteSpace(state.ThemeId)) payload["ThemeId"] = state.ThemeId;
            if (!string.IsNullOrWhiteSpace(state.CodexExecutablePath)) payload["CodexExecutablePath"] = state.CodexExecutablePath;
            if (!string.IsNullOrWhiteSpace(state.AgyExecutablePath)) payload["AgyExecutablePath"] = state.AgyExecutablePath;
            if (!string.IsNullOrWhiteSpace(state.ClaudeExecutablePath)) payload["ClaudeExecutablePath"] = state.ClaudeExecutablePath;
            if (state.ClaudeAutoUsage) payload["ClaudeAutoUsage"] = true;
            if (!string.IsNullOrWhiteSpace(state.PythonExecutablePath)) payload["PythonExecutablePath"] = state.PythonExecutablePath;
            if (!string.IsNullOrWhiteSpace(state.NodeExecutablePath)) payload["NodeExecutablePath"] = state.NodeExecutablePath;
            if (!string.IsNullOrWhiteSpace(state.UvxExecutablePath)) payload["UvxExecutablePath"] = state.UvxExecutablePath;
            if (!string.IsNullOrWhiteSpace(state.DockerExecutablePath)) payload["DockerExecutablePath"] = state.DockerExecutablePath;
            if (!string.IsNullOrWhiteSpace(state.CodexHomePath)) payload["CodexHomePath"] = state.CodexHomePath;
            if (!string.IsNullOrWhiteSpace(state.AntigravityHomePath)) payload["AntigravityHomePath"] = state.AntigravityHomePath;
            if (!string.IsNullOrWhiteSpace(state.ClaudeHomePath)) payload["ClaudeHomePath"] = state.ClaudeHomePath;

            payload["SidebarCollapsed"] = state.SidebarCollapsed;
            if (state.MiniView != null) payload["MiniView"] = state.MiniView;
            payload["ExplorerPins"] = state.ExplorerPins;
            payload["ExplorerFolders"] = state.ExplorerFolders;
            payload["MinimizeToTray"] = state.MinimizeToTray;
            payload["StartWithWindows"] = state.StartWithWindows;
            payload["TrayCloseHintShown"] = state.TrayCloseHintShown;
            payload["NotifyLowQuota"] = state.NotifyLowQuota;
            payload["LowQuotaThresholdPct"] = Math.Clamp(state.LowQuotaThresholdPct, 5, 50);
            payload["NotifyQuotaReset"] = state.NotifyQuotaReset;
            payload["NotifyBenchmarkDone"] = state.NotifyBenchmarkDone;

            if (state.MonthlyPlanPrices.TryGetValue("Codex", out var cv)) payload["CodexMonthlyUsd"] = cv;
            if (state.MonthlyPlanPrices.TryGetValue("Antigravity", out var av)) payload["AntigravityMonthlyUsd"] = av;
            if (state.MonthlyPlanPrices.TryGetValue("ClaudeCode", out var clv)) payload["ClaudeMonthlyUsd"] = clv;
            var specific = state.MonthlyPlanPrices
                .Where(kv => kv.Key is not ("Codex" or "Antigravity" or "ClaudeCode"))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            if (specific.Count > 0) payload["PlanPrices"] = specific;

            var bmPayload = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var bm = state.Benchmarks;
            if (!string.IsNullOrWhiteSpace(bm.LastTaskId)) bmPayload["LastTaskId"] = bm.LastTaskId;
            if (bm.QueuedTaskIds is not null) bmPayload["QueuedTaskIds"] = bm.QueuedTaskIds;
            if (bm.NativeTimeoutSeconds is 0 or >= 30 and <= 21600) bmPayload["NativeTimeoutSeconds"] = bm.NativeTimeoutSeconds.Value;
            if (bm.Rounds is >= 1) bmPayload["Rounds"] = bm.Rounds.Value;
            bmPayload["Parallelism"] = bm.Parallelism < 0 ? 1 : bm.Parallelism;
            bmPayload["QuotaPauseEnabled"] = bm.QuotaPauseEnabled;
            bmPayload["QuotaPauseThresholdPct"] = Math.Clamp(bm.QuotaPauseThresholdPct, 5, 50);
            if (!string.IsNullOrWhiteSpace(bm.SkillsFolder)) bmPayload["SkillsFolder"] = bm.SkillsFolder;
            if (bm.VersusSlots is not null) bmPayload["VersusSlots"] = bm.VersusSlots;
            if (!string.IsNullOrWhiteSpace(bm.LeaderboardTask)) bmPayload["LeaderboardTask"] = bm.LeaderboardTask;
            if (bm.LeaderboardSkillIndex is >= 0) bmPayload["LeaderboardSkillIndex"] = bm.LeaderboardSkillIndex.Value;
            if (bm.LeaderboardMinRunsIndex is >= 0) bmPayload["LeaderboardMinRunsIndex"] = bm.LeaderboardMinRunsIndex.Value;
            if (!string.IsNullOrWhiteSpace(bm.LeaderboardAxis)) bmPayload["LeaderboardAxis"] = bm.LeaderboardAxis;
            if (bm.LeaderboardPareto.HasValue) bmPayload["LeaderboardPareto"] = bm.LeaderboardPareto.Value;
            if (!string.IsNullOrWhiteSpace(bm.LastLabCopiesDir)) bmPayload["LastLabCopiesDir"] = bm.LastLabCopiesDir;
            if (bmPayload.Count > 0) payload["Benchmarks"] = bmPayload;

            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(payload));
            File.Move(temp, FilePath, overwrite: true);

            var info = new FileInfo(FilePath);
            cachedState = state.Clone();
            cachedFileExisted = info.Exists;
            cachedWriteUtc = info.Exists ? info.LastWriteTimeUtc : default;
            cachedLength = info.Exists ? info.Length : -1L;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

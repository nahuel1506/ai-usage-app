namespace QuotaLab.Modules.Benchmarks.Domain;

// This is the complete public format. Never serialize BenchmarkRun or arbitrary metadata into a contribution.
internal sealed record CommunityEntry(
    string Id, string Source, CommunityContext Context, string Model, string Effort, string Variant,
    int Completed, bool Passed, long DurationMs, CommunityReading Short, CommunityReading Week);

internal sealed record CommunityContext(
    string Task, string Version, string Protocol, string Provider, string Pool, string Plan, string PlanKind,
    string Cli, string Mode, string Method, int Total, int? TimeoutSeconds, string? Skills);

internal sealed record CommunityReading(string Status, double? Drop);

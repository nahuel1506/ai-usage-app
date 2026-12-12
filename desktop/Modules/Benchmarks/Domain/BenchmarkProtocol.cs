using System.Security.Cryptography;
using System.Text.Json;
using QuotaLab.Core.Json;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal sealed record BenchmarkProtocol(string Version, string Variant, int TimeoutSeconds, string? SkillsDigest, bool AuditClean)
{
    // Update the runner policy identifiers when execution or isolation rules change.
    // JSON frames each part unambiguously. Variant and CLI version are separate comparison dimensions.
    internal static string Fingerprint(params string[] parts) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));

    internal BenchmarkProtocol CompleteNative(JsonElement result)
    {
        var verifier = result.Text("protocol_version");
        if (verifier is not { Length: 64 } || !verifier.All(Uri.IsHexDigit))
            return this with { AuditClean = false };

        bool Empty(string key) => result.Get(key) is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() == 0;
        var clean = result.Text("status") is "ok" or "timeout"
            && result.Text("method") is "Nativo · tests ocultos" or "Nativo · tiempo agotado" or "HARD-51 · Local"
            && BenchmarkRun.IsTaskDigest(result.Text("task_ref"))
            && Empty("integrity_violations") && Empty("audit_warnings") && Empty("unexpected_skills")
            && (SkillsDigest is not null || !result.Get("usage").Rows("skills_activated").Any());
        return this with { Version = Fingerprint(Version, verifier.ToLowerInvariant()), AuditClean = clean };
    }
}

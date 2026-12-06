using System.IO;
using System.Text.Json;
using QuotaLab.Core.Json;

namespace QuotaLab.Modules.Collection;

internal sealed record MonitorEvent(string Type, long Revision, JsonElement Body);

internal sealed class MonitorInbox : IDisposable
{
    private const int MaxPartSize = 96 * 1024;
    private const int MaxReportSize = 64 * 1024 * 1024;
    private readonly byte[] decoded = new byte[MaxPartSize];
    private MemoryStream? report;
    private string? reportKind;
    private long reportRevision;
    private int reportSize;

    internal MonitorEvent? Read(string line)
    {
        if (Collector.Decode(line) is not { } frame) return null;
        if (frame.Text("type") is not { } kind || frame.Count("revision") is not { } revision) return null;
        if (kind == "report-part") return ReadPart(frame, revision);
        Reset();
        var payload = frame.Get("payload");
        return new MonitorEvent(kind, revision, payload.ValueKind == JsonValueKind.Undefined ? frame : payload);
    }

    private MonitorEvent? ReadPart(JsonElement frame, long revision)
    {
        var kind = frame.Text("kind");
        if (kind is not ("analytics" or "interaction-index" or "turn-detail") ||
            frame.Count("bytes") is not { } size || size <= 0 || size > MaxReportSize ||
            frame.Count("offset") is not { } offset || offset < 0 || offset >= size ||
            frame.Text("data") is not { } data ||
            !Convert.TryFromBase64String(data, decoded, out var written) || written == 0 || offset + written > size)
        {
            Reset();
            return new MonitorEvent("report-error", revision, frame);
        }

        if (offset == 0)
        {
            Reset();
            report = new MemoryStream((int)size);
            reportKind = kind;
            reportRevision = revision;
            reportSize = (int)size;
        }
        if (report is null || report.Length != offset || reportSize != size || reportRevision != revision || reportKind != kind)
        {
            Reset();
            return new MonitorEvent("report-error", revision, frame);
        }

        report.Write(decoded, 0, written);
        if (report.Length < reportSize) return null;
        try
        {
            using var json = JsonDocument.Parse(report.GetBuffer().AsMemory(0, reportSize));
            return new MonitorEvent(kind, revision, json.RootElement.Clone());
        }
        catch (JsonException)
        {
            return new MonitorEvent("report-error", revision, frame);
        }
        finally { Reset(); }
    }

    private void Reset()
    {
        report?.Dispose();
        report = null;
    }

    public void Dispose() => Reset();
}

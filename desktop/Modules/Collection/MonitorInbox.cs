using System.IO;
using System.Text.Json;
using QuotaLab.Core.Json;

namespace QuotaLab.Modules.Collection;

internal sealed record MonitorEvent(string Type, long Revision, JsonElement Body);

internal sealed class MonitorInbox : IDisposable
{
    private const int MaxPartSize = 96 * 1024;
    private const int MaxReportSize = 64 * 1024 * 1024;
    private MemoryStream? report;
    private string? reportKind;
    private long reportRevision;
    private int reportSize;

    internal static async Task ReadAllAsync(TextReader input, Func<MonitorEvent, Task> receive)
    {
        using var inbox = new MonitorInbox();
        while (await input.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            // Wait for account changes and revision updates before delivering the next report.
            if (inbox.Read(line) is { } message)
                await receive(message).ConfigureAwait(false);
        }
    }

    internal MonitorEvent? Read(string line)
    {
        using var document = Collector.OpenFrame(line);
        if (document is null) return null;
        var frame = document.RootElement;
        if (frame.Text("type") is not { } kind || frame.Count("revision") is not { } revision) return null;
        if (kind == "report-part") return ReadPart(frame, revision);
        Reset();
        var payload = frame.Get("payload");
        var body = payload.ValueKind == JsonValueKind.Undefined ? frame : payload;
        return new MonitorEvent(kind, revision, body.Clone());
    }

    private MonitorEvent? ReadPart(JsonElement frame, long revision)
    {
        var kind = frame.Text("kind");
        var data = frame.Get("data");
        if (kind is not ("analytics" or "interaction-index" or "turn-detail") ||
            frame.Count("bytes") is not { } size || size <= 0 || size > MaxReportSize ||
            frame.Count("offset") is not { } offset || offset < 0 || offset >= size ||
            data.ValueKind != JsonValueKind.String || !data.TryGetBytesFromBase64(out var decoded) ||
            decoded.Length is 0 or > MaxPartSize || offset + decoded.Length > size)
        {
            Reset();
            return new MonitorEvent("report-error", revision, frame.Clone());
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
            return new MonitorEvent("report-error", revision, frame.Clone());
        }

        report.Write(decoded);
        if (report.Length < reportSize) return null;
        try
        {
            return new MonitorEvent(kind, revision, JsonElement.Parse(report.GetBuffer().AsSpan(0, reportSize)));
        }
        catch (JsonException)
        {
            return new MonitorEvent("report-error", revision, frame.Clone());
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

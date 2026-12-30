using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using QuotaLab.Core.Json;

namespace QuotaLab.Modules.Collection;

internal sealed record MonitorEvent(string Type, long Revision, JsonElement Body)
{
    internal JsonElement Metadata { get; init; } = Body;
}

internal sealed class MonitorInbox : IDisposable
{
    private const int MaxPartSize = 96 * 1024;
    private const int MaxReportSize = 64 * 1024 * 1024;
    private MemoryStream? report;
    private string? reportKind;
    private long reportRevision;
    private int reportSize;
    private int decodedSize;
    private string? account;
    private readonly Dictionary<string, MonitorEvent> lastComplete = new();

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
        if (frame.Get("accountScope").ValueKind != JsonValueKind.Undefined && frame.Text("accountScope") != account)
        {
            account = frame.Text("accountScope");
            lastComplete.Clear();
        }
        if (kind == "report-part") return Remember(ReadPart(frame, revision));
        Reset();
        var payload = frame.Get("payload");
        if (kind == "report-unchanged")
        {
            if (frame.Text("kind") is not { } name || !lastComplete.TryGetValue(name, out var prior) ||
                frame.Count("base") != prior.Revision || revision <= prior.Revision || payload.ValueKind != JsonValueKind.Object)
                return new MonitorEvent("report-error", revision, frame.Clone());
            return new MonitorEvent(name, revision, prior.Body) { Metadata = payload.Clone() };
        }
        var body = payload.ValueKind == JsonValueKind.Undefined ? frame : payload;
        return Remember(new MonitorEvent(kind, revision, body.Clone()));
    }

    private MonitorEvent? Remember(MonitorEvent? message)
    {
        if (message is { Type: "interaction-index" or "analytics" })
            lastComplete[message.Type] = message;
        return message;
    }

    private MonitorEvent? ReadPart(JsonElement frame, long revision)
    {
        var kind = frame.Text("kind");
        var data = frame.Get("data");
        var expanded = frame.Count("brotliBytes");
        if (kind is not ("analytics" or "interaction-index" or "turn-detail") ||
            frame.Count("bytes") is not { } size || size <= 0 || size > MaxReportSize ||
            (frame.Get("brotliBytes").ValueKind != JsonValueKind.Undefined &&
                (expanded is null or <= 0 or > MaxReportSize || expanded <= size)) ||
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
            decodedSize = (int)(expanded ?? 0);
        }
        if (report is null || report.Length != offset || reportSize != size || decodedSize != (expanded ?? 0)
            || reportRevision != revision || reportKind != kind)
        {
            Reset();
            return new MonitorEvent("report-error", revision, frame.Clone());
        }

        report.Write(decoded);
        if (report.Length < reportSize) return null;
        try
        {
            var bytes = report.GetBuffer().AsSpan(0, reportSize);
            if (decodedSize == 0) return new MonitorEvent(kind, revision, JsonElement.Parse(bytes));
            var buffer = ArrayPool<byte>.Shared.Rent(decodedSize);
            try
            {
                var target = buffer.AsSpan(0, decodedSize);
                if (!BrotliDecoder.TryDecompress(bytes, target, out var written) || written != decodedSize)
                    return new MonitorEvent("report-error", revision, frame.Clone());
                return new MonitorEvent(kind, revision, JsonElement.Parse(target));
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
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

    public void Dispose()
    {
        Reset();
        lastComplete.Clear();
    }
}

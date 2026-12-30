using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QuotaLab.Core.Config;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Overview;
using QuotaLab.Presentation.Views.Collector;

internal static class CollectorRefreshChecks
{
    private const int ChunkBytes = 96 * 1024;
    private const string Sample = """{"type":"sample","revision":1,"quota":{"windows":[]}}""";

    internal static void Run()
    {
        ProviderDiscoveryChecks.Run();
        CheckReports();
        CheckRepeatedReports();
        CheckCompressedReports();
        CheckSimpleReading();
        CheckLineLimit();
        CheckRecentArchive();
        CheckOrderedDelivery();
        CheckCharts();
        if (Environment.GetEnvironmentVariable("QUOTALAB_PROFILE_CHECKS") == "1")
        {
            ProfileReports();
            ProfileCharts();
        }
    }

    private static void CheckCompressedReports()
    {
        using var inbox = new MonitorInbox();
        var original = JsonSerializer.SerializeToUtf8Bytes(new { text = new string('á', 150_000) });
        var compressed = new byte[original.Length];
        if (!BrotliEncoder.TryCompress(original, compressed, out var size, 1, 22))
            throw new InvalidOperationException("No se pudo preparar el informe comprimido.");
        string Part(int offset, int length, int expected) => JsonSerializer.Serialize(new
        {
            type = "report-part", kind = "analytics", revision = 1, bytes = size, offset, brotliBytes = expected,
            data = Convert.ToBase64String(compressed, offset, length)
        });
        var first = Part(0, size / 2, original.Length);
        var last = Part(size / 2, size - size / 2, original.Length);
        if (inbox.Read(first) != null || inbox.Read(last) is not { Type: "analytics" } complete ||
            complete.Body.GetProperty("text").GetString() != new string('á', 150_000))
            throw new InvalidOperationException("El informe comprimido perdió datos.");
        if (inbox.Read(first) != null || inbox.Read(Part(size / 2, size - size / 2, original.Length - 1))?.Type != "report-error" ||
            inbox.Read(Part(0, size, original.Length + 1))?.Type != "report-error" ||
            inbox.Read(Part(0, size, 65 * 1024 * 1024))?.Type != "report-error")
            throw new InvalidOperationException("El colector aceptó tamaños de informe inconsistentes.");
    }

    private static void CheckRepeatedReports()
    {
        using var inbox = new MonitorInbox();
        inbox.Read("""{"type":"sample","revision":1,"accountScope":"a"}""");
        var original = inbox.Read("""{"type":"analytics","revision":1,"payload":{"analytics":{"value":12}}}""");
        var index = inbox.Read("""{"type":"interaction-index","revision":1,"payload":{"turns":[1],"through":"t1"}}""");
        inbox.Read("""{"type":"sample","revision":2,"accountScope":"a"}""");
        const string repeat = """{"type":"report-unchanged","kind":"analytics","revision":2,"base":1,"payload":{"tokenRecords":{"until":2}}}""";
        if (inbox.Read(repeat) is not { Type: "analytics", Revision: 2 } update ||
            !update.Body.Equals(original!.Body) || update.Metadata.GetProperty("tokenRecords").GetProperty("until").GetInt32() != 2)
            throw new InvalidOperationException("Se perdió la evidencia actual o se volvió a procesar el informe anterior.");
        var chats = inbox.Read("""{"type":"report-unchanged","kind":"interaction-index","revision":2,"base":1,"payload":{"through":"t2"}}""");
        if (chats is not { Type: "interaction-index", Revision: 2 } || !chats.Body.Equals(index!.Body) ||
            chats.Metadata.GetProperty("through").GetString() != "t2")
            throw new InvalidOperationException("No avanzó el límite temporal del chat.");
        if (inbox.Read(repeat.Replace("\"base\":1", "\"base\":9"))?.Type != "report-error")
            throw new InvalidOperationException("Se aceptó una referencia a una revisión desconocida.");
        inbox.Read("""{"type":"sample","revision":3,"accountScope":"b"}""");
        if (inbox.Read(repeat)?.Type != "report-error")
            throw new InvalidOperationException("Se reutilizó un informe de otra cuenta.");
    }

    private static void CheckOrderedDelivery()
    {
        const string analytics = """{"type":"analytics","revision":1,"payload":{"total":19}}""";
        const string error = """{"type":"collection-error","revision":2,"reason":"timeout"}""";
        using var stream = new StringReader(string.Join('\n', Sample, "invalid", analytics, error));
        var received = new List<MonitorEvent>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pump = MonitorInbox.ReadAllAsync(stream, message =>
        {
            received.Add(message);
            return received.Count == 1 ? ready.Task : Task.CompletedTask;
        });
        if (received.Count != 1 || pump.IsCompleted)
            throw new InvalidOperationException("El monitor adelantó un informe mientras se cambiaba de cuenta.");
        ready.SetResult();
        pump.GetAwaiter().GetResult();
        if (received is not [{ Type: "sample", Revision: 1 }, { Type: "analytics", Revision: 1 },
            { Type: "collection-error", Revision: 2 }] || received[1].Body.GetProperty("total").GetInt32() != 19)
            throw new InvalidOperationException("Se alteraron las revisiones, el orden o el contenido de los eventos.");
    }

    private static void CheckCharts()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var visible = true;
        var draws = 0;
        var charts = new CollectorChartRefresh(dispatcher, () => visible, () => draws++);
        void FinishFrame() => dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));

        foreach (var provider in Enum.GetValues<ProviderKind>()) charts.Request(provider, null);
        FinishFrame();
        if (draws != 1) throw new InvalidOperationException($"La ráfaga de tres proveedores produjo {draws} dibujos.");
        charts.Request(ProviderKind.ClaudeCode, ProviderKind.Codex);
        FinishFrame();
        if (draws != 1) throw new InvalidOperationException("Se redibujó el gráfico de otro proveedor.");

        charts.Request(ProviderKind.Codex, ProviderKind.Codex);
        visible = false;
        FinishFrame();
        charts.Request(ProviderKind.Codex, null);
        FinishFrame();
        if (draws != 1) throw new InvalidOperationException("Se dibujó mientras la ventana estaba oculta.");
        visible = true;
        charts.Resume();
        charts.Resume();
        FinishFrame();
        if (draws != 2) throw new InvalidOperationException("Al volver de la bandeja faltó o se duplicó el gráfico.");
    }

    private static void CheckLineLimit()
    {
        var settings = AppConfig.Current.Collector;
        var limit = settings.MaxJsonLineBytes;
        using var inbox = new MonitorInbox();
        try
        {
            settings.MaxJsonLineBytes = Sample.Length;
            using var complete = Collector.OpenFrame(Sample);
            if (complete is null || inbox.Read(Sample) is null)
                throw new InvalidOperationException("Se rechazó la línea que coincide con el límite de tamaño.");
            foreach (var invalid in new[] { Sample + " ", "[]", "null", "", "{" })
            {
                using var rejected = Collector.OpenFrame(invalid);
                if (rejected is not null || inbox.Read(invalid) is not null)
                    throw new InvalidOperationException("El historial o el monitor aceptó una línea inválida o demasiado larga.");
            }
        }
        finally { settings.MaxJsonLineBytes = limit; }
    }

    private static void CheckRecentArchive()
    {
        var folder = Directory.CreateTempSubdirectory("quotalab-samples-");
        try
        {
            var epoch = DateTimeOffset.UnixEpoch;
            var rows = Enumerable.Range(0, 900).Select(i => new
            {
                id = i, type = "sample", accountScope = i % 8 == 0 ? null : i % 8 == 1 ? "other" : "mine",
                quota = new { observedAt = epoch.AddMinutes((i * 37) % 30), windows = new[] { new { minutes = 300 } } },
            }).ToArray();
            foreach (var kind in Enum.GetValues<ProviderKind>())
            {
                var lines = rows.Select(row => JsonSerializer.Serialize(row)).Append("{");
                File.WriteAllLines(Path.Combine(folder.FullName, kind.Tag() + "-2026-01.jsonl"), lines);
                var expected = rows.Where(row => row.accountScope == "mine" ||
                        (row.accountScope is null && kind != ProviderKind.Codex))
                    .OrderBy(row => row.quota.observedAt).TakeLast(500).Select(row => row.id);
                var saved = QuotaArchive.LoadSavedAsync(kind, "mine", folder.FullName).GetAwaiter().GetResult();
                if (!saved.Select(row => row.Root.GetProperty("id").GetInt32()).SequenceEqual(expected)
                    || saved.Any(row => !row.Saved || row.Provider != kind))
                    throw new InvalidOperationException($"Cambió el orden, el alcance o la retención del historial de {kind}.");
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void CheckSimpleReading()
    {
        using var warmup = new MonitorInbox();
        _ = warmup.Read(Sample);
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var inbox = new MonitorInbox();
        var message = inbox.Read(Sample);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        if (message is not { Type: "sample", Revision: 1 } || message.Body.GetProperty("type").GetString() != "sample")
            throw new InvalidOperationException("Se perdió la lectura de cuota sin informe.");
        if (allocated >= ChunkBytes)
            throw new InvalidOperationException($"Una lectura simple reservó un bloque de informe ({allocated} bytes).");
    }

    private static string Part(long revision, int size, int offset, ReadOnlySpan<byte> bytes) =>
        JsonSerializer.Serialize(new { type = "report-part", kind = "interaction-index", revision, bytes = size,
            offset, data = Convert.ToBase64String(bytes) });

    private static void CheckReports()
    {
        var label = new string('x', ChunkBytes - 11) + "ñ";
        var report = Encoding.UTF8.GetBytes("{\"label\":\"" + label + "\"}");
        var first = Part(2, report.Length, 0, report.AsSpan(0, ChunkBytes));
        var last = Part(2, report.Length, ChunkBytes, report.AsSpan(ChunkBytes));
        using var inbox = new MonitorInbox();
        if (inbox.Read(first) is not null || inbox.Read(last) is not { Type: "interaction-index", Revision: 2 } complete)
            throw new InvalidOperationException("El informe dividido en medio de un carácter no llegó completo.");
        // Allow a cold JSON buffer pool, but the monitor must not clone every Base64 envelope.
        var allocated = long.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            if (inbox.Read(first) is not null) throw new InvalidOperationException("Se publicó un informe incompleto.");
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        if (allocated >= 3 * ChunkBytes)
            throw new InvalidOperationException($"El monitor volvió a copiar el sobre Base64 ({allocated} bytes).");
        if (inbox.Read(Part(3, report.Length, ChunkBytes, report.AsSpan(ChunkBytes))) is not { Type: "report-error" } error ||
            error.Body.GetProperty("kind").GetString() != "interaction-index" ||
            inbox.Read(last) is not { Type: "report-error" } ||
            inbox.Read(Part(4, report.Length, 0, report)) is not { Type: "report-error" } ||
            inbox.Read(Part(5, 1, 0, "{"u8)) is not { Type: "report-error" } ||
            inbox.Read(Part(6, 64 * 1024 * 1024 + 1, 0, "{}"u8)) is not { Type: "report-error" })
            throw new InvalidOperationException("Se aceptaron partes de otra revisión, un bloque excesivo o JSON inválido.");
        if (inbox.Read(first) is not null || inbox.Read(Sample)?.Type != "sample" ||
            inbox.Read(last)?.Type != "report-error" || complete.Body.GetProperty("label").GetString() != label)
            throw new InvalidOperationException("Una lectura intercalada mezcló informes o invalidó uno ya entregado.");
    }

    private static void ProfileReports()
    {
        var sessions = Enumerable.Range(0, 16_000).Select(id => new { id, at = "2026-12-01T10:00:00Z",
            model = "synthetic", tokens = 100, request = "synthetic", project = "synthetic", partial = false });
        var report = JsonSerializer.SerializeToUtf8Bytes(new { sessions });
        var parts = new List<string>();
        for (var offset = 0; offset < report.Length; offset += ChunkBytes)
            parts.Add(Part(1, report.Length, offset, report.AsSpan(offset, Math.Min(ChunkBytes, report.Length - offset))));
        using var inbox = new MonitorInbox();
        void ReadReport()
        {
            MonitorEvent? result = null;
            foreach (var frame in parts) result = inbox.Read(frame);
            if (result?.Body.GetProperty("sessions").GetArrayLength() != 16_000)
                throw new InvalidOperationException("El perfil de lectura perdió sesiones.");
        }
        Measure($"Índice de {report.Length} bytes en {parts.Count} tramos", ReadReport, 5);
    }

    private static void ProfileCharts()
    {
        var providers = Enum.GetValues<ProviderKind>().Select(kind => new ProviderState(kind) { Detected = true }).ToArray();
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        foreach (var state in providers)
        {
            string[] pools = state.Kind == ProviderKind.Antigravity ? ["gemini", "claude_gpt"] : [state.Kind.DefaultPool()];
            for (var i = 0; i < 500; i++)
            {
                var at = start.AddSeconds(30 * i);
                var windows = pools.Select(pool => new { pool, minutes = 300, usedPercent = i / 12m, resetsAt = start.AddHours(5) });
                var data = JsonSerializer.SerializeToElement(new { type = "sample", accountScope = "x", quota = new { observedAt = at, windows } });
                state.LatestSample = new QuotaSample(at, data, true, state.Kind);
                state.Balances.Record(BalanceFrame.From(state.LatestSample));
            }
        }
        var panel = new BalanceHistoryView();
        var history = new BalanceHistoryController(panel, 300);
        var end = start.AddSeconds(500 * 30);
        var dispatcher = Dispatcher.CurrentDispatcher;
        void Draw()
        {
            var selected = providers[0];
            history.ShowGroup(selected.Kind, "x", null, null, end,
                selected.Balances.Series(selected.LatestSample, null, 300, end), null, true);
            panel.Measure(new Size(960, 226));
            panel.Arrange(new Rect(0, 0, 960, 226));
            panel.UpdateLayout();
        }
        var charts = new CollectorChartRefresh(dispatcher, () => true, Draw);
        void Batch(bool group)
        {
            foreach (var state in providers)
            {
                if (group) charts.Request(state.Kind, null);
                else Draw();
            }
            dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
        }
        Measure("Historial seleccionado · 3 proveedores × 500 lecturas · dibujo individual", () => Batch(false), 3);
        Measure("Historial seleccionado · 3 proveedores × 500 lecturas · dibujo agrupado", () => Batch(true), 3);
    }

    private static void Measure(string scenario, Action update, int iterations)
    {
        update();
        update();
        var times = new double[5];
        var sizes = new long[5];
        for (var i = 0; i < times.Length; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var j = 0; j < iterations; j++) update();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds / iterations;
            sizes[i] = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        }
        Console.WriteLine($"{scenario} · mediana de 5 series de {iterations} actualizaciones · " +
            $"{times.Order().ElementAt(2):F2} ms y {sizes.Order().ElementAt(2)} bytes asignados por actualización");
    }
}

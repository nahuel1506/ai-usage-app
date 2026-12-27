using QuotaLab.Modules.Analytics;

internal static class ActivityBucketsChecks
{
    internal static void Run()
    {
        var start = new DateTimeOffset(2026, 12, 25, 23, 15, 0, TimeSpan.FromHours(-3));
        var hourly = ActivityBuckets.Create(start, start.AddHours(5), weekly: false);
        if (hourly.Labels.Length != 5 || hourly.Index(start) != 0 || hourly.Index(start.AddHours(1)) != 1 ||
            hourly.Index(start.AddHours(5)) != -1 || hourly.Index(null) != -1 || hourly.Index(start.AddTicks(-1)) != -1)
            throw new Exception("Los tramos de 5 h arrancan en el reinicio y excluyen el siguiente.");
        (DateTimeOffset At, double? Value)[] rows = [
            (start, 0.2), (start.AddMinutes(1), 0.3), (start.AddHours(2), null),
            (start.AddHours(3), 0), (start.AddHours(4), 2), (start.AddHours(4), null),
            (start.AddHours(-1), 7), (start.AddHours(5), 8)
        ];
        if (hourly.Sum(rows, r => r.At, r => r.Value) is not [0.5, 0, null, 0, 2])
            throw new Exception("No confundir falta de medición con inactividad ni duplicar datos en límites de ventana.");
        var daily = ActivityBuckets.Create(start, start.AddDays(2).AddHours(3), weekly: true);
        var reading = start.AddHours(1);
        var soFar = ActivityBuckets.Create(start, start.AddHours(5), weekly: false, through: reading);
        if (soFar.Labels.Length != 2 || soFar.Index(reading) != 1 || soFar.Index(reading.AddTicks(1)) != -1)
            throw new Exception("Incluir el instante de corte sin dibujar los tramos futuros como inactivos.");
        if (daily.Labels.Length != 3 || daily.Index(start.AddDays(2).AddMinutes(12)) != 2 ||
            daily.Index(start.AddDays(2).AddHours(4)) != -1 ||
            ActivityBuckets.Create(start, start, weekly: true).Index(start) != -1)
            throw new Exception("El gráfico debe respetar la duración real de la ventana, incluso si es irregular.");
    }
}

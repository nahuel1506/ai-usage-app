using System.Globalization;

namespace QuotaLab.Modules.Benchmarks.Domain;

internal static class BenchmarkRounds
{
    internal const string InvalidMessage = "Ingresá una cantidad válida de rondas mayor que cero.";

    internal static bool TryParse(string? text, out int rounds) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out rounds) && rounds > 0;

    internal static int Step(int current, int delta) =>
        (int)Math.Clamp((long)current + delta, 1, int.MaxValue);

    internal static string? ProjectError(int rounds, long copies) =>
        rounds < 1 ? InvalidMessage :
        copies > int.MaxValue ? "El total de copias es demasiado grande. Reducí las rondas o las configuraciones." : null;
}

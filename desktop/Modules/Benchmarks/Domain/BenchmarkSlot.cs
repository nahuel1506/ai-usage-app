using System.Globalization;

namespace QuotaLab.Modules.Benchmarks.Domain;

// These labels are also directory names in Mi proyecto. Keep the A–Z names of existing runs.
internal static class BenchmarkSlot
{
    internal static string Label(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return index < 26 ? ((char)('A' + index)).ToString() : ((long)index + 1).ToString(CultureInfo.InvariantCulture);
    }

    internal static bool IsValid(string? value) => Number(value) > 0;

    internal static string RoundLabel(string slot, int round, int rounds) =>
        rounds > 1 ? $"{slot} · Ronda {round}/{rounds}" : slot;

    internal static int Number(string? value)
    {
        if (value is [>= 'A' and <= 'Z']) return value[0] - 'A' + 1;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
            number > 26 && value == Label(number - 1) ? number : 0;
    }
}

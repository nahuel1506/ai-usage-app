using System.Globalization;
using System.Text.Json;

namespace QuotaLab.Core.Json;

internal static class JsonFields
{
    internal static JsonElement Get(this JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var value) ? value : default;

    internal static string? Text(this JsonElement element, string field)
    {
        var item = element.Get(field);
        return item.ValueKind == JsonValueKind.String ? item.GetString() : null;
    }

    internal static double? Number(this JsonElement element, string field)
    {
        var item = element.Get(field);
        return item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out var value) && double.IsFinite(value) ? value : null;
    }

    internal static long? Count(this JsonElement element, string field)
    {
        var item = element.Get(field);
        return item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out var value) ? value : null;
    }

    internal static IEnumerable<JsonElement> Rows(this JsonElement element, string field)
    {
        var item = element.Get(field);
        if (item.ValueKind != JsonValueKind.Array) yield break;
        foreach (var child in item.EnumerateArray())
            yield return child;
    }

    internal static DateTimeOffset? Date(this JsonElement element, string field) =>
        DateTimeOffset.TryParse(element.Text(field), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) ? date : null;
}

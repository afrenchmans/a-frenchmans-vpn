using System.Text.Json;

namespace VpnClient.Service.Connection;

/// <summary>
/// Parses the cumulative traffic counters from sing-box Clash API /connections responses.
/// </summary>
public static class ClashApiTrafficParser
{
    public static bool TryParse(string json, out long downloadBytes, out long uploadBytes)
    {
        downloadBytes = 0;
        uploadBytes = 0;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return TryReadCounter(root, "downloadTotal", out downloadBytes)
                && TryReadCounter(root, "uploadTotal", out uploadBytes);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadCounter(JsonElement root, string name, out long value)
    {
        value = 0;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetInt64(out var parsed)
                && parsed >= 0)
            {
                value = parsed;
                return true;
            }

            return false;
        }

        return false;
    }
}

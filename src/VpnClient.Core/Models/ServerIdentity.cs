using System.Security.Cryptography;
using System.Text;

namespace VpnClient.Core.Models;

public static class ServerIdentity
{
    public static string CreateId(
        ServerProtocol protocol,
        string host,
        int port,
        IEnumerable<KeyValuePair<string, string>>? parameters = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        var canonicalParameters = (parameters ?? [])
            .Where(static p => !string.IsNullOrWhiteSpace(p.Key))
            .Select(static p => new KeyValuePair<string, string>(p.Key.Trim().ToLowerInvariant(), p.Value ?? string.Empty))
            .OrderBy(static p => p.Key, StringComparer.Ordinal)
            .ThenBy(static p => p.Value, StringComparer.Ordinal);

        var canonical = string.Join(
            "\n",
            canonicalParameters.Select(static p => $"{p.Key}={p.Value}"));

        var identity = string.Join(
            "\n",
            protocol.ToString(),
            NormalizeHost(host),
            port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            canonical);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
    }

    public static string CreateSourceId(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var normalized = url.Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
    }

    public static string NormalizeHost(string host)
    {
        var normalized = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (normalized.Length >= 2 && normalized[0] == '[' && normalized[^1] == ']')
        {
            normalized = normalized[1..^1];
        }

        return normalized;
    }

    public static bool IsValidHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253)
        {
            return false;
        }

        var trimmed = host.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
        {
            trimmed = trimmed[1..^1];
        }

        if (trimmed.Contains('%', StringComparison.Ordinal) || trimmed.Any(char.IsControl))
        {
            return false;
        }

        return Uri.CheckHostName(trimmed) != UriHostNameType.Unknown;
    }

    public static bool IsValidPort(int port) => port is >= 1 and <= 65535;
}

using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VpnClient.Core.Models;

namespace VpnClient.Core.Parsing;

public static partial class ShareLinkParser
{
    private const int MaxDisplayNameLength = 256;

    private static readonly HashSet<string> WeakCiphers = new(StringComparer.OrdinalIgnoreCase)
    {
        "plain",
        "none",
        "aes-128-cfb",
        "aes-192-cfb",
        "aes-256-cfb",
        "aes-128-ctr",
        "aes-192-ctr",
        "aes-256-ctr",
        "chacha20",
        "chacha20-ietf",
        "salsa20",
        "xchacha20",
        "rc4",
        "rc4-md5",
        "bf-cfb",
        "camellia-128-cfb",
        "camellia-192-cfb",
        "camellia-256-cfb",
        "des-cfb",
        "3des-cfb",
    };

    [GeneratedRegex(@"[\[\(]([A-Za-z]{2})[\]\)]")]
    private static partial Regex BracketCountryRegex();

    [GeneratedRegex(@"(?:^|\s)([A-Za-z]{2})(?:\s*[|\-_:]|\s+)")]
    private static partial Regex PrefixCountryRegex();

    public static bool IsSupportedLink(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var scheme = GetScheme(value);
        return scheme is "vless" or "vmess" or "trojan" or "ss";
    }

    public static ShareLinkParseResult Parse(string link, string? source = null, string? sourceId = null)
    {
        try
        {
            return ParseUnsafe(link, source, sourceId);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or UriFormatException or InvalidOperationException or ArgumentException or OverflowException)
        {
            return ShareLinkParseResult.Fail("Malformed server configuration.");
        }
    }

    public static bool TryParse(
        string link,
        [NotNullWhen(true)] out ServerConfig? server,
        out string error,
        string? source = null,
        string? sourceId = null)
    {
        var result = Parse(link, source, sourceId);
        server = result.Server;
        error = result.Error ?? string.Empty;
        return result.IsSuccess;
    }

    private static ShareLinkParseResult ParseUnsafe(string link, string? source, string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(link))
        {
            return ShareLinkParseResult.Fail("Empty server link.");
        }

        var trimmed = link.Trim().TrimStart('\uFEFF');
        return GetScheme(trimmed) switch
        {
            "vless" => ParseVLess(trimmed, source, sourceId),
            "vmess" => ParseVMess(trimmed, source, sourceId),
            "trojan" => ParseTrojan(trimmed, source, sourceId),
            "ss" => ParseShadowsocks(trimmed, source, sourceId),
            _ => ShareLinkParseResult.Fail("Unsupported protocol."),
        };
    }

    private static ShareLinkParseResult ParseVLess(string link, string? source, string? sourceId)
    {
        var uri = ParseAbsoluteUri(link, "vless");
        if (uri is null)
        {
            return ShareLinkParseResult.Fail("Invalid VLESS URI.");
        }

        if (!Guid.TryParse(Uri.UnescapeDataString(uri.UserInfo), out _))
        {
            return ShareLinkParseResult.Fail("Invalid VLESS UUID.");
        }

        if (!TryGetHostPort(uri, out var host, out var port))
        {
            return ShareLinkParseResult.Fail("Invalid VLESS host or port.");
        }

        var query = ParseQuery(uri.Query);
        var network = Get(query, "type", "network") ?? "tcp";
        var security = Get(query, "security") ?? "none";
        var insecure = IsTrue(Get(query, "allowInsecure", "allow_insecure", "insecure", "skip-cert-verify", "skip_cert_verify"));

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["uuid"] = Uri.UnescapeDataString(uri.UserInfo),
            ["encryption"] = Get(query, "encryption") ?? "none",
            ["network"] = network,
            ["security"] = security,
        };

        Set(parameters, "flow", Get(query, "flow"));
        Set(parameters, "sni", Get(query, "sni", "serverName", "servername", "peer"));
        Set(parameters, "fingerprint", Get(query, "fp", "fingerprint"));
        Set(parameters, "public_key", Get(query, "pbk", "publicKey", "public_key", "realityPublicKey"));
        Set(parameters, "short_id", Get(query, "sid", "shortId", "short_id"));
        Set(parameters, "spider_x", Get(query, "spx", "spiderX", "spider_x"));
        Set(parameters, "path", Get(query, "path"));
        Set(parameters, "host_header", Get(query, "host"));
        Set(parameters, "service_name", Get(query, "serviceName", "service_name"));
        Set(parameters, "mode", Get(query, "mode"));
        Set(parameters, "header_type", Get(query, "headerType", "header_type"));
        Set(parameters, "packet_encoding", Get(query, "packetEncoding", "packet_encoding"));
        Set(parameters, "alpn", Get(query, "alpn"));
        CopyRemaining(parameters, query,
        [
            "type", "network", "security", "encryption", "flow", "sni", "servername", "peer", "fp", "fingerprint",
            "pbk", "publickey", "public_key", "realitypublickey", "sid", "shortid", "short_id", "spx", "spiderx", "spider_x",
            "path", "host", "servicename", "service_name", "mode", "headertype", "header_type", "packetencoding", "packet_encoding",
            "alpn", "allowinsecure", "allow_insecure", "insecure", "skip-cert-verify", "skip_cert_verify", "servername",
        ]);

        var risks = new List<ServerRisk>();
        if (security.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            risks.Add(ServerRisk.NoTls);
        }

        if (insecure)
        {
            risks.Add(ServerRisk.InsecureCertificate);
        }

        return ShareLinkParseResult.Ok(Build(
            ServerProtocol.VLess,
            host,
            port,
            DisplayName(uri, host),
            parameters,
            risks,
            link,
            source,
            sourceId));
    }

    private static ShareLinkParseResult ParseVMess(string link, string? source, string? sourceId)
    {
        var payloadAndFragment = SplitFragment(link[8..]);
        if (!TryDecodeBase64(payloadAndFragment.Before, out var json))
        {
            return ShareLinkParseResult.Fail("Invalid VMess Base64 payload.");
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return ShareLinkParseResult.Fail("VMess payload must be a JSON object.");
        }

        var uuid = JsonString(root, "id") ?? JsonString(root, "uuid");
        if (string.IsNullOrWhiteSpace(uuid) || !Guid.TryParse(uuid, out _))
        {
            return ShareLinkParseResult.Fail("Invalid VMess UUID.");
        }

        var host = JsonString(root, "add") ?? JsonString(root, "hostname") ?? JsonString(root, "server");
        if (string.IsNullOrWhiteSpace(host) || !ServerIdentity.IsValidHost(host.Trim()))
        {
            return ShareLinkParseResult.Fail("Invalid VMess host.");
        }

        if (!JsonInt(root, "port", out var port) || !ServerIdentity.IsValidPort(port))
        {
            return ShareLinkParseResult.Fail("Invalid VMess port.");
        }

        var tlsValue = JsonString(root, "tls") ?? JsonString(root, "security") ?? string.Empty;
        var security = NormalizeSecurity(tlsValue);
        var network = JsonString(root, "net") ?? JsonString(root, "network") ?? "tcp";
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["uuid"] = uuid,
            ["alter_id"] = JsonInt(root, "aid", out var aid) ? aid.ToString(System.Globalization.CultureInfo.InvariantCulture) : "0",
            ["security"] = JsonString(root, "scy") ?? JsonString(root, "cipher") ?? JsonString(root, "security_cipher") ?? "auto",
            ["network"] = network,
            ["tls"] = security,
        };

        Set(parameters, "sni", JsonString(root, "sni") ?? JsonString(root, "serverName") ?? JsonString(root, "servername"));
        Set(parameters, "fingerprint", JsonString(root, "fp") ?? JsonString(root, "fingerprint"));
        Set(parameters, "alpn", JsonString(root, "alpn"));
        Set(parameters, "path", JsonString(root, "path"));
        Set(parameters, "host_header", JsonString(root, "host"));
        Set(parameters, "header_type", JsonString(root, "type"));
        Set(parameters, "mode", JsonString(root, "mode"));
        Set(parameters, "service_name", JsonString(root, "serviceName") ?? JsonString(root, "service_name"));

        var rawDisplayName = JsonString(root, "ps") ?? JsonString(root, "name") ?? JsonString(root, "remarks") ?? host;
        var country = TryExtractCountry(rawDisplayName);
        var risks = new List<ServerRisk>();
        if (security.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            risks.Add(ServerRisk.NoTls);
        }

        if (IsTrue(JsonString(root, "allowInsecure") ?? JsonString(root, "insecure") ?? JsonString(root, "skip-cert-verify")))
        {
            risks.Add(ServerRisk.InsecureCertificate);
        }

        var rawLink = "vmess://" + payloadAndFragment.Before;
        var server = Build(
            ServerProtocol.VMess,
            host.Trim(),
            port,
            CleanDisplayName(rawDisplayName),
            parameters,
            risks,
            rawLink,
            source,
            sourceId,
            country);

        return ShareLinkParseResult.Ok(server);
    }

    private static ShareLinkParseResult ParseTrojan(string link, string? source, string? sourceId)
    {
        var uri = ParseAbsoluteUri(link, "trojan");
        if (uri is null)
        {
            return ShareLinkParseResult.Fail("Invalid Trojan URI.");
        }

        if (string.IsNullOrEmpty(uri.UserInfo))
        {
            return ShareLinkParseResult.Fail("Missing Trojan password.");
        }

        if (!TryGetHostPort(uri, out var host, out var port))
        {
            return ShareLinkParseResult.Fail("Invalid Trojan host or port.");
        }

        var query = ParseQuery(uri.Query);
        var security = Get(query, "security") ?? "tls";
        var insecure = IsTrue(Get(query, "allowInsecure", "allow_insecure", "insecure", "skip-cert-verify", "skip_cert_verify"));
        var network = Get(query, "type", "network") ?? "tcp";
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["password"] = Uri.UnescapeDataString(uri.UserInfo),
            ["network"] = network,
            ["security"] = security,
        };

        Set(parameters, "sni", Get(query, "sni", "serverName", "servername", "peer"));
        Set(parameters, "fingerprint", Get(query, "fp", "fingerprint"));
        Set(parameters, "alpn", Get(query, "alpn"));
        Set(parameters, "path", Get(query, "path"));
        Set(parameters, "host_header", Get(query, "host"));
        Set(parameters, "service_name", Get(query, "serviceName", "service_name"));
        Set(parameters, "mode", Get(query, "mode"));
        Set(parameters, "flow", Get(query, "flow"));
        CopyRemaining(parameters, query,
        [
            "type", "network", "security", "sni", "servername", "peer", "fp", "fingerprint", "alpn", "path", "host",
            "servicename", "service_name", "mode", "flow", "allowinsecure", "allow_insecure", "insecure", "skip-cert-verify", "skip_cert_verify",
        ]);

        var risks = new List<ServerRisk>();
        if (security.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            risks.Add(ServerRisk.NoTls);
        }

        if (insecure)
        {
            risks.Add(ServerRisk.InsecureCertificate);
        }

        return ShareLinkParseResult.Ok(Build(
            ServerProtocol.Trojan,
            host,
            port,
            DisplayName(uri, host),
            parameters,
            risks,
            link,
            source,
            sourceId));
    }

    private static ShareLinkParseResult ParseShadowsocks(string link, string? source, string? sourceId)
    {
        var withoutScheme = link[5..];
        var (beforeFragment, fragment) = SplitFragment(withoutScheme);
        var (beforeQuery, queryString) = SplitQuery(beforeFragment);
        var query = ParseQuery(queryString ?? string.Empty);
        string method;
        string password;
        string host;
        int port;

        if (beforeQuery.Contains('@', StringComparison.Ordinal))
        {
            var at = beforeQuery.LastIndexOf('@');
            var userInfo = beforeQuery[..at];
            var hostPort = beforeQuery[(at + 1)..];
            if (!TrySplitMethodPassword(userInfo, out method, out password))
            {
                return ShareLinkParseResult.Fail("Invalid Shadowsocks credentials.");
            }

            if (!TryParseHostPort(hostPort, out host, out port))
            {
                return ShareLinkParseResult.Fail("Invalid Shadowsocks host or port.");
            }
        }
        else
        {
            if (!TryDecodeBase64(beforeQuery, out var decoded) || !decoded.Contains('@', StringComparison.Ordinal))
            {
                return ShareLinkParseResult.Fail("Invalid legacy Shadowsocks Base64 payload.");
            }

            var at = decoded.LastIndexOf('@');
            if (!TrySplitMethodPassword(decoded[..at], out method, out password))
            {
                return ShareLinkParseResult.Fail("Invalid legacy Shadowsocks credentials.");
            }

            if (!TryParseHostPort(decoded[(at + 1)..], out host, out port))
            {
                return ShareLinkParseResult.Fail("Invalid legacy Shadowsocks host or port.");
            }
        }

        var pluginSpec = Get(query, "plugin");
        var pluginName = string.Empty;
        var pluginOptions = Get(query, "plugin-opts", "plugin_options", "plugin-options") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(pluginSpec))
        {
            var pieces = pluginSpec.Split(';', 2, StringSplitOptions.TrimEntries);
            pluginName = pieces[0];
            if (pieces.Length == 2 && string.IsNullOrEmpty(pluginOptions))
            {
                pluginOptions = pieces[1];
            }
        }

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["method"] = method.ToLowerInvariant(),
            ["password"] = password,
        };
        Set(parameters, "plugin", pluginName);
        Set(parameters, "plugin_options", pluginOptions);
        Set(parameters, "udp_over_tcp", Get(query, "udp-over-tcp", "udp_over_tcp", "uot"));
        CopyRemaining(parameters, query, ["plugin", "plugin-opts", "plugin_options", "plugin-options", "udp-over-tcp", "udp_over_tcp", "uot"]);

        var risks = new List<ServerRisk>();
        if (!string.IsNullOrWhiteSpace(pluginName))
        {
            risks.Add(ServerRisk.UnsupportedPlugin);
        }

        if (WeakCiphers.Contains(method))
        {
            risks.Add(ServerRisk.WeakCipher);
            if (method.Equals("none", StringComparison.OrdinalIgnoreCase) || method.Equals("plain", StringComparison.OrdinalIgnoreCase))
            {
                risks.Add(ServerRisk.Unencrypted);
            }
        }

        var displayName = CleanDisplayName(string.IsNullOrWhiteSpace(fragment) ? host : Uri.UnescapeDataString(fragment));
        return ShareLinkParseResult.Ok(Build(
            ServerProtocol.Shadowsocks,
            host,
            port,
            displayName,
            parameters,
            risks.Distinct().ToList(),
            link,
            source,
            sourceId,
            TryExtractCountry(displayName)));
    }

    private static ServerConfig Build(
        ServerProtocol protocol,
        string host,
        int port,
        string displayName,
        Dictionary<string, string> parameters,
        List<ServerRisk> risks,
        string rawLink,
        string? source,
        string? sourceId,
        string? country = null)
    {
        var normalizedHost = ServerIdentity.NormalizeHost(host.Trim());
        var now = DateTimeOffset.UtcNow;
        return new ServerConfig
        {
            Id = ServerIdentity.CreateId(protocol, normalizedHost, port, parameters),
            Protocol = protocol,
            Host = normalizedHost,
            Port = port,
            DisplayName = CleanDisplayName(string.IsNullOrWhiteSpace(displayName) ? normalizedHost : displayName),
            Country = country ?? TryExtractCountry(displayName),
            CountryName = country ?? TryExtractCountry(displayName),
            Source = source,
            SourceId = sourceId,
            RawLink = rawLink,
            Parameters = parameters,
            RiskFlags = risks.Distinct().ToList(),
            AddedAt = now,
            FirstSeenAt = now,
            LastSeenAt = now,
            Sources = source is null ? [] : [source],
        };
    }

    private static Uri? ParseAbsoluteUri(string value, string scheme)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Scheme.Equals(scheme, StringComparison.OrdinalIgnoreCase) ? uri : null;
    }

    private static bool TryGetHostPort(Uri uri, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        try
        {
            var rawHost = uri.Host.Trim();
            if (!ServerIdentity.IsValidHost(rawHost))
            {
                return false;
            }

            port = uri.Port;
            if (!ServerIdentity.IsValidPort(port))
            {
                return false;
            }

            host = ServerIdentity.NormalizeHost(rawHost);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (UriFormatException)
        {
            return false;
        }
    }

    private static bool TryParseHostPort(string value, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        value = value.Trim();
        if (value.Length == 0)
        {
            return false;
        }

        string portText;
        if (value[0] == '[')
        {
            var close = value.IndexOf(']');
            if (close <= 1)
            {
                return false;
            }

            host = value[1..close];
            if (close + 1 >= value.Length || value[close + 1] != ':')
            {
                return false;
            }

            portText = value[(close + 2)..];
        }
        else
        {
            var colon = value.LastIndexOf(':');
            if (colon <= 0 || colon == value.Length - 1)
            {
                return false;
            }

            host = value[..colon].Trim();
            portText = value[(colon + 1)..].Trim();
        }

        if (!ServerIdentity.IsValidHost(host))
        {
            return false;
        }

        if (!int.TryParse(portText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port))
        {
            return false;
        }

        if (!ServerIdentity.IsValidPort(port))
        {
            return false;
        }

        host = ServerIdentity.NormalizeHost(host);
        return true;
    }

    private static bool TrySplitMethodPassword(string value, out string method, out string password)
    {
        method = string.Empty;
        password = string.Empty;
        value = value.Trim();

        if (TryDecodeBase64(value, out var decoded))
        {
            value = decoded;
        }
        else
        {
            value = Uri.UnescapeDataString(value);
        }

        var colon = value.IndexOf(':');
        if (colon <= 0 || colon == value.Length - 1)
        {
            return false;
        }

        method = value[..colon].Trim();
        password = value[(colon + 1)..];
        return !string.IsNullOrWhiteSpace(method) && !string.IsNullOrEmpty(password);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        query = query.TrimStart('?');
        if (query.Length == 0)
        {
            return result;
        }

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var rawKey = equals >= 0 ? pair[..equals] : pair;
            var rawValue = equals >= 0 ? pair[(equals + 1)..] : string.Empty;
            var key = Uri.UnescapeDataString(rawKey.Replace('+', ' ')).Trim();
            if (key.Length == 0)
            {
                continue;
            }

            result[key] = Uri.UnescapeDataString(rawValue.Replace('+', ' '));
        }

        return result;
    }

    private static string? Get(Dictionary<string, string> query, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (query.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }

    private static void Set(Dictionary<string, string> target, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            target[key] = value;
        }
    }

    private static void CopyRemaining(Dictionary<string, string> target, Dictionary<string, string> query, IReadOnlyCollection<string> excluded)
    {
        var excludedKeys = excluded.Select(static k => k.ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in query)
        {
            if (!excludedKeys.Contains(key) && !string.IsNullOrEmpty(value))
            {
                target.TryAdd(key, value);
            }
        }
    }

    private static (string Before, string? After) SplitFragment(string value)
    {
        var hash = value.IndexOf('#');
        return hash < 0 ? (value, null) : (value[..hash], value[(hash + 1)..]);
    }

    private static (string Before, string? After) SplitQuery(string value)
    {
        var question = value.IndexOf('?');
        return question < 0 ? (value, null) : (value[..question], value[(question + 1)..]);
    }

    private static string DisplayName(Uri uri, string fallback)
    {
        var name = uri.Fragment.Length > 0
            ? Uri.UnescapeDataString(uri.Fragment.TrimStart('#'))
            : string.Empty;
        return CleanDisplayName(string.IsNullOrWhiteSpace(name) ? fallback : name);
    }

    private static string CleanDisplayName(string value)
    {
        var cleaned = new string(value.Where(static c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length <= MaxDisplayNameLength ? cleaned : cleaned[..MaxDisplayNameLength];
    }

    private static string? TryExtractCountry(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var runes = value.EnumerateRunes().ToList();
        for (var i = 0; i < runes.Count - 1; i++)
        {
            var first = runes[i].Value;
            var second = runes[i + 1].Value;
            if (first is >= 0x1F1E6 and <= 0x1F1FF && second is >= 0x1F1E6 and <= 0x1F1FF)
            {
                var a = (char)('A' + first - 0x1F1E6);
                var b = (char)('A' + second - 0x1F1E6);
                return string.Concat(a, b);
            }
        }

        var bracket = BracketCountryRegex().Match(value);
        if (bracket.Success)
        {
            return bracket.Groups[1].Value.ToUpperInvariant();
        }

        var prefix = PrefixCountryRegex().Match(value);
        return prefix.Success ? prefix.Groups[1].Value.ToUpperInvariant() : null;
    }

    private static bool IsTrue(string? value)
    {
        return value is not null && (value.Equals("1", StringComparison.OrdinalIgnoreCase)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || value.Equals("on", StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeSecurity(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "none";
        }

        if (value.Equals("1", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return "tls";
        }

        return value.Equals("none", StringComparison.OrdinalIgnoreCase) || value.Equals("0", StringComparison.OrdinalIgnoreCase)
            ? "none"
            : value.ToLowerInvariant();
    }

    private static string? JsonString(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null,
            };
        }

        return null;
    }

    private static bool JsonInt(JsonElement root, string name, out int value)
    {
        value = 0;
        var raw = JsonString(root, name);
        return raw is not null && int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    internal static bool TryDecodeBase64(string value, [NotNullWhen(true)] out string? decoded)
    {
        decoded = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            var normalized = value.Trim().Replace("\r", string.Empty).Replace("\n", string.Empty).Replace("\t", string.Empty);
            normalized = normalized.Replace('-', '+').Replace('_', '/');
            var remainder = normalized.Length % 4;
            if (remainder == 1)
            {
                return false;
            }

            if (remainder > 0)
            {
                normalized = normalized.PadRight(normalized.Length + 4 - remainder, '=');
            }

            var bytes = Convert.FromBase64String(normalized);
            if (bytes.Contains((byte)0))
            {
                return false;
            }

            decoded = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static string GetScheme(string value)
    {
        var colon = value.IndexOf(':');
        return colon <= 0 ? string.Empty : value[..colon].ToLowerInvariant();
    }
}
